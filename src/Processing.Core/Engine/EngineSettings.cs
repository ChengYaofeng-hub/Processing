using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Processing.Core.Jobs;

namespace Processing.Core.Engine;

public enum LaserStartMode { Software, ExternalTrigger }

public sealed record MachineRange(double Min, double Max)
{
    internal bool Contains(double value) => double.IsFinite(value) && Min <= value && value <= Max;
}

// G53 定义留给机床配置，G54 原点用于校验工作坐标对应的机床行程。
public sealed record MotionSettings(MachineRange MachineX, MachineRange MachineY, MachineRange MachineZ,
    Point3 WorkOriginMachineMm, double SafeZMachineMm, Point2 ScanAvoidanceMachineXYMm, Point3 ParkMachineMm,
    double PressZOffsetMm, double ScanZOffsetMm);

public sealed record StockSettings(Point2 PickMachineXYMm, int RemainingSheets, double TopMachineZMm,
    double SheetThicknessMm, double PickZOffsetMm, int PickWaitMs);

public sealed record StockReading(int RemainingSheets, double TopMachineZMm);

public sealed record PenSettings(double PowerPercent, double SpeedMmPerSecond, double FrequencyKhz, int PointTimeMs);

public sealed record LaserSettings(LaserStartMode StartMode, bool RequirePin20, IReadOnlyDictionary<string, PenSettings> Pens);

public sealed record EngineSettings(string MachineProfileId, MotionSettings Motion,
    IReadOnlyDictionary<string, StockSettings> Stocks, LaserSettings Laser, double DefaultSpindleRpm)
{
    public static EngineSettings Load(string path) => EngineJson.Read<EngineSettings>(path);

    public void Save(string path) => EngineJson.Write(path, this);

    public void Validate(JobPackage job) => _ = Snapshot(job);

    internal EngineSettings Snapshot(JobPackage job)
    {
        if (MachineProfileId != job.MachineProfileId)
            throw new EngineConfigurationException("执行配置的 machine_profile_id 与加工包不一致。");
        if (Motion is null || Laser is null || Stocks is null || Laser.Pens is null)
            throw new EngineConfigurationException("执行配置须提供运动、料堆、激光及其笔参数。");

        CheckRange(Motion.MachineX, "motion.machine_x");
        CheckRange(Motion.MachineY, "motion.machine_y");
        CheckRange(Motion.MachineZ, "motion.machine_z");
        CheckPoint(AxisTarget.FromPoint(CoordinateFrame.Machine, Motion.WorkOriginMachineMm), "motion.work_origin_machine_mm");
        CheckPoint(new(CoordinateFrame.Machine, null, null, Motion.SafeZMachineMm), "motion.safe_z_machine_mm");
        CheckPoint(new(CoordinateFrame.Machine, Motion.ScanAvoidanceMachineXYMm.X, Motion.ScanAvoidanceMachineXYMm.Y, null),
            "motion.scan_avoidance_machine_xy_mm");
        CheckPoint(AxisTarget.FromPoint(CoordinateFrame.Machine, Motion.ParkMachineMm), "motion.park_machine_mm");
        if (!double.IsFinite(Motion.PressZOffsetMm) || !double.IsFinite(Motion.ScanZOffsetMm))
            throw new EngineConfigurationException("压紧和扫描的 Z 偏置须为有限数值。");
        if (!Positive(DefaultSpindleRpm) || DefaultSpindleRpm > job.MaxSpindleRpm)
            throw new EngineConfigurationException("默认主轴转速须大于零且在加工包校验使用的机器上限内。");
        if (!Enum.IsDefined(Laser.StartMode))
            throw new EngineConfigurationException("激光启动模式无效。");

        foreach (var (id, stock) in Stocks)
        {
            if (stock is null || stock.RemainingSheets < 0 || !Positive(stock.SheetThicknessMm) || stock.PickWaitMs < 0)
                throw new EngineConfigurationException($"料堆 {id} 的余量、厚度或吸附等待时间无效。");
            CheckPoint(new(CoordinateFrame.Machine, stock.PickMachineXYMm.X, stock.PickMachineXYMm.Y, stock.TopMachineZMm),
                $"料堆 {id} 的当前顶面");
            CheckPoint(new(CoordinateFrame.Machine, null, null, stock.TopMachineZMm + stock.PickZOffsetMm), $"料堆 {id} 的取料 Z");
        }

        foreach (var (name, pen) in Laser.Pens)
        {
            if (pen is null || !double.IsFinite(pen.PowerPercent) || pen.PowerPercent is < 0 or > 100 ||
                !Positive(pen.SpeedMmPerSecond) || !Positive(pen.FrequencyKhz) || pen.PointTimeMs <= 0)
                throw new EngineConfigurationException($"笔 {name} 的功率、速度、频率或点时间无效。");
        }

        var snapshot = this with
        {
            Stocks = CopyMap(Stocks),
            Laser = Laser with { Pens = CopyMap(Laser.Pens) }
        };
        snapshot.CheckJobTargets(job);
        return snapshot;
    }

    private void CheckJobTargets(JobPackage job)
    {
        foreach (var layer in job.Layers)
        foreach (var step in layer.Steps)
        {
            switch (step)
            {
                case WindowMotionStep motion:
                    if (!Stocks.ContainsKey(motion.StockId))
                        throw new EngineConfigurationException($"{motion.OperationId} 缺少料堆配置 {motion.StockId}。");
                    CheckPoint(new(CoordinateFrame.Work, motion.PressXY.X, motion.PressXY.Y,
                        layer.LayerSurfaceZMm + Motion.PressZOffsetMm), motion.OperationId);
                    break;
                case TackStep tack:
                    CheckPen(tack.Pen, tack.OperationId);
                    break;
                case ScanStep scan:
                    CheckPoint(new(CoordinateFrame.Work, null, null, layer.LayerSurfaceZMm + Motion.ScanZOffsetMm), scan.OperationId);
                    foreach (var path in scan.Paths)
                        if (path.Pen is { } pen)
                            CheckPen(pen, scan.OperationId);
                    break;
                case MoveStep move:
                    CheckPoint(AxisTarget.FromPoint(CoordinateFrame.Work, move.Target), move.OperationId);
                    break;
                case MillStep mill:
                    foreach (var target in mill.Program.Moves)
                        CheckPoint(new(CoordinateFrame.Work, target.X, target.Y, target.Z),
                            $"{mill.Program.Resource} 第 {target.LineNumber} 行");
                    break;
            }
        }
    }

    private void CheckPen(LaserPen pen, string operationId)
    {
        if (!Laser.Pens.ContainsKey(pen.Reference))
            throw new EngineConfigurationException($"{operationId} 缺少笔参数 {pen.Reference}。");
    }

    internal void CheckPoint(AxisTarget target, string description)
    {
        var origin = target.Frame == CoordinateFrame.Work ? Motion.WorkOriginMachineMm : default;
        if (target.X is { } x && !Motion.MachineX.Contains(x + origin.X) ||
            target.Y is { } y && !Motion.MachineY.Contains(y + origin.Y) ||
            target.Z is { } z && !Motion.MachineZ.Contains(z + origin.Z))
            throw new EngineConfigurationException($"{description} 超出配置的 G53 行程。");
    }

    private static void CheckRange(MachineRange range, string name)
    {
        if (range is null || !double.IsFinite(range.Min) || !double.IsFinite(range.Max) || range.Min >= range.Max)
            throw new EngineConfigurationException($"{name} 的下限必须小于上限，且均为有限值。");
    }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0;

    internal static IReadOnlyDictionary<string, T> CopyMap<T>(IReadOnlyDictionary<string, T> values) =>
        new ReadOnlyDictionary<string, T>(values.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal));
}

public sealed class EngineConfigurationException(string message) : Exception(message);

internal static class EngineJson
{
    internal static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) },
        WriteIndented = true
    };

    internal static T Read<T>(string path) where T : class =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ??
        throw new EngineConfigurationException($"文件 {path} 缺少配置对象。");

    internal static void Write<T>(string path, T value)
    {
        var destination = Path.GetFullPath(path);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, Options);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
