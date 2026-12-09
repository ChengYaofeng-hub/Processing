using System.Diagnostics;
using Processing.Devices.Laser.Protocol;
using Processing.Devices.Laser.Worker;

if (!OperatingSystem.IsWindows() || Environment.Is64BitProcess)
{
    Console.Error.WriteLine("激光工作进程需要 Windows x86 运行时。");
    return 2;
}
if (args.Length is < 4 or > 5 || !args[0].StartsWith("Processing.Ezcad2.", StringComparison.Ordinal) ||
    !Enum.TryParse<LaserWorkerMode>(args[1], out var mode) || !Enum.IsDefined(mode) ||
    !int.TryParse(args[2], out var parentId) || !int.TryParse(args[3], out var duration) || duration is < 1 or > 10000)
{
    Console.Error.WriteLine("请从 x64 客户端启动激光工作进程。");
    return 2;
}
if (mode == LaserWorkerMode.SdkReadOnly && (args.Length != 5 || args[4] != "--confirm-hardware-inhibited"))
{
    Console.Error.WriteLine("现场诊断需由现场人员确认硬件禁止出光。");
    return 2;
}

try
{
    using var parent = Process.GetProcessById(parentId);
    using var server = new WorkerServer(args[0], mode, duration);
    using var parentWatch = new CancellationTokenSource();
    var watch = WatchParentAsync(parent, server, parentWatch.Token);
    try { await server.ListenAsync(); }
    finally
    {
        await parentWatch.CancelAsync();
        await watch;
    }
    return 0;
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

static async Task WatchParentAsync(Process parent, WorkerServer server, CancellationToken token)
{
    try
    {
        await parent.WaitForExitAsync(token).ConfigureAwait(false);
        server.RequestShutdown();
    }
    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
}
