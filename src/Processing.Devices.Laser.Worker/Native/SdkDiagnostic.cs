using System.ComponentModel;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using Processing.Core.Engine;
using Processing.Core.Jobs;
using Processing.Devices.Laser.Protocol;

namespace Processing.Devices.Laser.Worker.Native;

internal sealed class SdkDiagnostic(LaserWorkerMode mode)
{
    private const string VerifiedDll = "2e75c9686d70cd53becb2ca1697c979acfeb193047ca123ef2b12073d6b9010a";
    private readonly string _directory = AppContext.BaseDirectory;
    private readonly List<SdkFile> _files = [];
    private readonly List<SdkCall> _calls = [];
    private readonly List<SdkEntity> _entities = [];
    private SdkPen? _pen;
    private ushort? _input;
    private SdkPreview? _preview;
    private string? _problem;

    public static SdkDiagnosticReport Execute(LaserWorkerMode mode, LaserWorkerRequest request) =>
        new SdkDiagnostic(mode).Run(request);

    private SdkDiagnosticReport Run(LaserWorkerRequest request)
    {
        try
        {
            if (request.PenNumber is < 0 or > 255)
                throw new ArgumentException("笔号必须在 0 至 255 之间。");
            if (mode == LaserWorkerMode.SdkReadOnly && request.TemplatePath is not null)
                throw new ArgumentException("现场诊断只读取输入和笔参数。");
            if (!string.Equals(Path.TrimEndingDirectorySeparator(_directory), Path.GetDirectoryName(Environment.ProcessPath),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请直接启动与 EzCad2.exe 同目录的 x86 工作进程。");
            using var session = new Mutex(false, @"Global\Processing.Ezcad2.Sdk");
            if (!Acquire(session))
                throw new InvalidOperationException("已有激光 SDK 诊断在运行。");
            try { RunSession(request); }
            finally { session.ReleaseMutex(); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
                                     or Win32Exception or EntryPointNotFoundException or BadImageFormatException)
        {
            _problem = _problem is null ? error.Message : $"{error.Message} {_problem}";
        }
        return new(mode, _directory, _files, _calls, _entities, _pen, _input, _preview, _problem is null, _problem);
    }

    private void RunSession(LaserWorkerRequest request)
    {
        var guiProcesses = Process.GetProcessesByName("EzCad2");
        foreach (var process in guiProcesses)
            process.Dispose();
        if (guiProcesses.Length != 0)
            throw new InvalidOperationException("检测到运行中的 EZCAD2 图形程序，请先退出。");

        var template = request.TemplatePath;
        if (template is not null && (!Path.IsPathFullyQualified(template) ||
            !string.Equals(Path.GetExtension(template), ".ezd", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("诊断模板需要 .ezd 文件的绝对路径。");

        Fingerprint("EzCad2.exe", pe: true);
        var dll = Fingerprint("MarkEzd.dll", pe: true);
        Fingerprint("EZCAD.CFG");
        foreach (var dependency in new[] { "Lmc1.dll", "DataMgr.dll", "mathlib.dll", "QDib.dll", "LMCMIO.dll" })
            Fingerprint(dependency, pe: true);
        Fingerprint(Path.Combine("plug", "markcfg7"), optional: true);
        var driverDirectory = Path.Combine(_directory, "64位板卡驱动");
        if (Directory.Exists(driverDirectory))
        {
            foreach (var driver in Directory.EnumerateFiles(driverDirectory, "*", SearchOption.AllDirectories)
                .Where(path => Path.GetExtension(path).ToLowerInvariant() is ".inf" or ".sys" or ".cat"))
                Fingerprint(Path.GetRelativePath(_directory, driver), pe: Path.GetExtension(driver).Equals(".sys", StringComparison.OrdinalIgnoreCase));
        }
        if (template is not null)
            Fingerprint(template);
        if (dll is not { Machine: "I386" } || !string.Equals(dll.Sha256, VerifiedDll, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("MarkEzd.dll 的位数或指纹与本次核对的 ABI 不一致。");

        Console.Error.WriteLine("SDK 诊断装载 MarkEzd.dll。");
        using var sdk = new MarkEzd(Path.Combine(_directory, "MarkEzd.dll"));
        foreach (var export in new[]
        {
            "Initial2", "Close", "ReadPort", "GetPenParam", "LoadEzdFile", "GetEntityCount", "GetEntityName",
            "GetEntSize", "GetPrevBitmap2", "ClearEntLib", "AddPointToLib", "AddCurveToLib", "GetPenNumberFromEntIndex"
        })
            sdk.CheckExport(export);
        // 核对第二阶段入口的委托签名，第一阶段的诊断流程只执行下面的无出光调用。
        _ = sdk.Bind<MarkEzd.MarkPointFn>("MarkPoint");
        _ = sdk.Bind<MarkEzd.TextFn>("MarkEntity");
        _ = sdk.Bind<MarkEzd.NoArgsFn>("StopMark");
        _calls.Add(new("LoadLibraryExW / GetProcAddress", null, "已装载已核对版本，所需导出齐全。"));

        var close = sdk.Bind<MarkEzd.NoArgsFn>("Close");
        var test = mode == LaserWorkerMode.SdkTest;
        Console.Error.WriteLine($"SDK 诊断调用 lmc1_Initial2（bTestMode={(test ? 1 : 0)}）。");
        Check("Initial2", sdk.Bind<MarkEzd.Initial2Fn>("Initial2")(_directory, test ? 1 : 0), $"bTestMode={(test ? 1 : 0)}");
        try
        {
            if (test)
                RunOffline(sdk, template, request.PenNumber);
            else
            {
                Check("ReadPort", sdk.Bind<MarkEzd.ReadPortFn>("ReadPort")(out var input), $"输入字 0x{input:X4}");
                _input = input;
                ReadPen(sdk, request.PenNumber);
            }
        }
        finally
        {
            Console.Error.WriteLine("SDK 诊断调用 lmc1_Close。");
            var code = close();
            _calls.Add(new("lmc1_Close", code, "释放 SDK 会话。"));
            if (code != 0)
                _problem = $"lmc1_Close 返回 {code}。";
        }
    }

    private void RunOffline(MarkEzd sdk, string? template, int pen)
    {
        if (template is not null)
        {
            Console.Error.WriteLine("SDK 诊断读取离线模板。");
            Check("LoadEzdFile", sdk.Bind<MarkEzd.TextFn>("LoadEzdFile")(template), Path.GetFileName(template));
            _entities.AddRange(ReadEntities(sdk, "模板"));
        }
        ReadPen(sdk, pen);

        var points = new[] { new Point2(-2, 1), new Point2(2, -1), new Point2(0, 0) };
        var paths = new[]
        {
            new LaserPathCommand(true, new("diagnostic-scan-1", (pen + 1) % 256), null, [new(1, 3), new(2, 4), new(5, 4)]),
            new LaserPathCommand(false, null, null, [new(5, 4), new(6, 2)]),
            new LaserPathCommand(true, new("diagnostic-scan-2", (pen + 2) % 256), null, [new(6, 2), new(8, 2)])
        };
        var tack = LaserGeometry.Plan(new([new(true, new("diagnostic", pen), null, points)], IndividualPoints: true));
        var scan = LaserGeometry.Plan(new(paths));
        if (!tack.SelectMany(action => action.Points).SequenceEqual(points))
            throw new InvalidOperationException("式样点序与输入不一致。");

        Check("ClearEntLib", sdk.Bind<MarkEzd.NoArgsFn>("ClearEntLib")(), "清理内存中的诊断对象库。");
        if (ReadEntities(sdk, "清理后").Count != 0)
            throw new InvalidOperationException("清理后对象库仍包含对象。");
        Check("AddPointToLib", sdk.Bind<MarkEzd.AddPointsFn>("AddPointToLib")(Flatten(points), points.Length, "diag_points", pen),
            $"diag_points，{points.Length} 个 XY，笔号 {pen}。");
        foreach (var action in scan)
            Check("AddCurveToLib", sdk.Bind<MarkEzd.AddCurveFn>("AddCurveToLib")(Flatten(action.Points),
                action.Points.Count, action.Name!, action.Pen, 0), $"{action.Name}，{action.Points.Count} 个 XY，笔号 {action.Pen}，禁用填充。");

        var observed = ReadEntities(sdk, "准备后");
        _entities.AddRange(observed);
        var expected = new[] { Bounds("diag_points", points, pen) }
            .Concat(scan.Select(action => Bounds(action.Name!, action.Points, action.Pen))).ToArray();
        Console.Error.WriteLine("SDK 诊断读取预览位图。");
        var handle = sdk.Bind<MarkEzd.PreviewFn>("GetPrevBitmap2")(320, 240);
        _calls.Add(new("lmc1_GetPrevBitmap2", null, handle == 0 ? "返回空句柄。" : "返回非空预览句柄。"));
        _preview = MarkEzd.ReadAndReleasePreview(handle);
        _calls.Add(new("GetObjectType / GetObjectW / DeleteObject", null, $"HBITMAP {_preview.Width} × {_preview.Height}，释放 {_preview.Released}。"));
        if (!_preview.Released || _preview.Width != 320 || _preview.Height != 240)
            throw new InvalidOperationException("预览尺寸或释放结果异常。");
        if (observed.Count != expected.Length || expected.Where((entity, index) => !Matches(observed[index], entity)).Any())
            throw new InvalidOperationException("准备后的对象名称、顺序、笔号或边界与输入不一致。");
    }

    private void ReadPen(MarkEzd sdk, int number)
    {
        var (code, settings) = sdk.ReadPen(number);
        Check("GetPenParam", code, $"笔号 {number}。");
        if (!double.IsFinite(settings.SpeedMmPerSecond) || !double.IsFinite(settings.PowerPercent) ||
            !double.IsFinite(settings.PointTimeMs))
            throw new InvalidOperationException("笔参数包含无效数值。");
        _pen = settings;
    }

    private List<SdkEntity> ReadEntities(MarkEzd sdk, string section)
    {
        var count = sdk.Bind<MarkEzd.NoArgsFn>("GetEntityCount")();
        _calls.Add(new("lmc1_GetEntityCount", null, $"{section}对象数 {count}。"));
        if (count is < 0 or > 10000)
            throw new InvalidOperationException("诊断对象数超出范围。");
        var names = new string[count];
        var getName = sdk.Bind<MarkEzd.EntityNameFn>("GetEntityName");
        for (var index = 0; index < count; index++)
        {
            var buffer = new StringBuilder(256);
            Check("GetEntityName", getName(index, buffer), $"{section}索引 {index}。");
            names[index] = buffer.ToString();
        }

        var unique = names.GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Key.Length > 0 && group.Count() == 1)
            .Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<SdkEntity>(count);
        var getPen = sdk.Bind<MarkEzd.IndexFn>("GetPenNumberFromEntIndex");
        for (var index = 0; index < count; index++)
        {
            var name = names[index];
            var pen = getPen(index);
            _calls.Add(new("lmc1_GetPenNumberFromEntIndex", null, $"{section}索引 {index}，笔号 {pen}。"));
            if (pen is < 0 or > 255)
                throw new InvalidOperationException($"SDK 对象索引 {index} 的笔号 {pen} 无效。");
            if (!unique.Contains(name))
            {
                result.Add(new(name, null, null, index, section, pen));
                continue;
            }
            var (code, entity) = sdk.ReadBounds(name);
            Check("GetEntSize", code, name);
            if (entity.Min is not { } min || entity.Max is not { } max ||
                !double.IsFinite(min.X) || !double.IsFinite(min.Y) || !double.IsFinite(max.X) || !double.IsFinite(max.Y))
                throw new InvalidOperationException("SDK 对象边界包含无效数值。");
            result.Add(entity with { Index = index, Library = section, Pen = pen });
        }
        return result;
    }

    private SdkFile? Fingerprint(string name, bool pe = false, bool optional = false)
    {
        var path = Path.Combine(_directory, name);
        if (optional && !File.Exists(path))
            return null;
        using var stream = File.OpenRead(path);
        var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        string? machine = null;
        string? version = null;
        if (pe)
        {
            stream.Position = 0;
            using var reader = new PEReader(stream, PEStreamOptions.LeaveOpen);
            machine = reader.PEHeaders.CoffHeader.Machine.ToString();
            version = FileVersionInfo.GetVersionInfo(path).FileVersion;
        }
        var result = new SdkFile(name, version, machine, hash);
        _files.Add(result);
        return result;
    }

    private void Check(string name, int code, string detail)
    {
        _calls.Add(new("lmc1_" + name, code, detail));
        if (code != 0)
            throw new InvalidOperationException($"lmc1_{name} 返回 {code}。");
    }

    private static bool Acquire(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    private static double[] Flatten(IEnumerable<Point2> points) => points.SelectMany(point => new[] { point.X, point.Y }).ToArray();

    private static SdkEntity Bounds(string name, IReadOnlyList<Point2> points, int pen) => new(name,
        new(points.Min(point => point.X), points.Min(point => point.Y)),
        new(points.Max(point => point.X), points.Max(point => point.Y)), Pen: pen);

    private static bool Matches(SdkEntity actual, SdkEntity expected)
    {
        // 这版 DLL 给点对象的正向边界增加约 0.000001 mm，只对诊断回读应用容差。
        var tolerance = expected.Name == "diag_points" ? 0.000002 : 0.000000001;
        return actual.Name == expected.Name && actual.Pen == expected.Pen &&
            Near(actual.Min, expected.Min, tolerance) && Near(actual.Max, expected.Max, tolerance);
    }

    private static bool Near(Point2? actual, Point2? expected, double tolerance) =>
        actual is { } a && expected is { } e && Math.Abs(a.X - e.X) <= tolerance && Math.Abs(a.Y - e.Y) <= tolerance;
}
