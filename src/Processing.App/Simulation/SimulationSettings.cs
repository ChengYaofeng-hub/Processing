using System.Globalization;
using Processing.Core.Engine;
using Processing.Core.Jobs;

namespace Processing.App.Simulation;

internal sealed class SimulationSettings
{
    private readonly EngineSettings _source;
    private readonly Dictionary<MotionValue, ParameterRow> _motion;

    private enum MotionValue { SafeZ, OriginX, OriginY, OriginZ, AvoidX, AvoidY, ParkX, ParkY, ParkZ, PressZ, ScanZ, Spindle }

    public SimulationSettings(EngineSettings source, JobPackage job)
    {
        _source = source;
        var motion = source.Motion;
        _motion = new()
        {
            [MotionValue.SafeZ] = new("安全高度 G53 Z · mm", Number(motion.SafeZMachineMm)),
            [MotionValue.OriginX] = new("G54 原点在 G53 的 X · mm", Number(motion.WorkOriginMachineMm.X)),
            [MotionValue.OriginY] = new("G54 原点在 G53 的 Y · mm", Number(motion.WorkOriginMachineMm.Y)),
            [MotionValue.OriginZ] = new("G54 原点在 G53 的 Z · mm", Number(motion.WorkOriginMachineMm.Z)),
            [MotionValue.AvoidX] = new("扫描避让 G53 X · mm", Number(motion.ScanAvoidanceMachineXYMm.X)),
            [MotionValue.AvoidY] = new("扫描避让 G53 Y · mm", Number(motion.ScanAvoidanceMachineXYMm.Y)),
            [MotionValue.ParkX] = new("停靠 G53 X · mm", Number(motion.ParkMachineMm.X)),
            [MotionValue.ParkY] = new("停靠 G53 Y · mm", Number(motion.ParkMachineMm.Y)),
            [MotionValue.ParkZ] = new("停靠 G53 Z · mm", Number(motion.ParkMachineMm.Z)),
            [MotionValue.PressZ] = new("压紧 Z 偏置 · mm", Number(motion.PressZOffsetMm)),
            [MotionValue.ScanZ] = new("扫描 Z 偏置 · mm", Number(motion.ScanZOffsetMm)),
            [MotionValue.Spindle] = new("默认主轴转速 · rpm", Number(source.DefaultSpindleRpm))
        };
        var pens = job.Layers.SelectMany(layer => layer.Steps).SelectMany(step => step switch
        {
            TackStep tack => new[] { tack.Pen },
            ScanStep scan => scan.Paths.Select(path => path.Pen).OfType<LaserPen>(),
            _ => []
        }).DistinctBy(pen => pen.Reference).ToDictionary(pen => pen.Reference, pen => pen.Number, StringComparer.Ordinal);
        Stocks = source.Stocks.Select(pair => new StockRow(pair.Key, pair.Value)).ToArray();
        Pens = source.Laser.Pens.Select(pair => new PenRow(pair.Key, pens.GetValueOrDefault(pair.Key, -1), pair.Value)).ToArray();
    }

    public IEnumerable<ParameterRow> Motion => _motion.Values;
    public IReadOnlyList<StockRow> Stocks { get; }
    public IReadOnlyList<PenRow> Pens { get; }

    public EngineSettings Build(JobPackage job, LaserStartMode startMode, bool requirePin20)
    {
        double Read(MotionValue value) => Decimal(_motion[value].Value, _motion[value].Label);
        var result = _source with
        {
            Motion = _source.Motion with
            {
                SafeZMachineMm = Read(MotionValue.SafeZ),
                WorkOriginMachineMm = new(Read(MotionValue.OriginX), Read(MotionValue.OriginY), Read(MotionValue.OriginZ)),
                ScanAvoidanceMachineXYMm = new(Read(MotionValue.AvoidX), Read(MotionValue.AvoidY)),
                ParkMachineMm = new(Read(MotionValue.ParkX), Read(MotionValue.ParkY), Read(MotionValue.ParkZ)),
                PressZOffsetMm = Read(MotionValue.PressZ),
                ScanZOffsetMm = Read(MotionValue.ScanZ)
            },
            Stocks = Stocks.ToDictionary(row => row.Id, row => row.Read(), StringComparer.Ordinal),
            Laser = new(startMode, requirePin20, Pens.ToDictionary(row => row.Reference, row => row.Read(), StringComparer.Ordinal)),
            DefaultSpindleRpm = Read(MotionValue.Spindle)
        };
        result.Validate(job);
        return result;
    }

    public static string Number(double value) => value.ToString("G", CultureInfo.InvariantCulture);

    public static double Decimal(string text, string label) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value : throw new EngineConfigurationException($"{label}须填写有限数值，小数点使用 .。");

    public static int Integer(string text, string label) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value : throw new EngineConfigurationException($"{label}须填写整数。");

    internal sealed class ParameterRow(string label, string value)
    {
        public string Label { get; } = label;
        public string Value { get; set; } = value;
    }

    internal sealed class StockRow(string id, StockSettings source)
    {
        public string Id { get; } = id;
        public string X { get; set; } = Number(source.PickMachineXYMm.X);
        public string Y { get; set; } = Number(source.PickMachineXYMm.Y);
        public string Remaining { get; set; } = Number(source.RemainingSheets);
        public string TopZ { get; set; } = Number(source.TopMachineZMm);
        public string Thickness { get; set; } = Number(source.SheetThicknessMm);
        public string Offset { get; set; } = Number(source.PickZOffsetMm);
        public string Wait { get; set; } = Number(source.PickWaitMs);

        public StockSettings Read() => new(new(Decimal(X, $"料堆 {Id} X"), Decimal(Y, $"料堆 {Id} Y")),
            Integer(Remaining, $"料堆 {Id} 余量"), Decimal(TopZ, $"料堆 {Id} 顶面 Z"),
            Decimal(Thickness, $"料堆 {Id} 片厚"), Decimal(Offset, $"料堆 {Id} 取料偏置"), Integer(Wait, $"料堆 {Id} 等待时间"));
    }

    internal sealed class PenRow(string reference, int number, PenSettings source)
    {
        public string Reference { get; } = reference;
        public string PenNumber { get; } = number >= 0 ? Number(number) : "—";
        public string Power { get; set; } = Number(source.PowerPercent);
        public string Speed { get; set; } = Number(source.SpeedMmPerSecond);
        public string Frequency { get; set; } = Number(source.FrequencyKhz);
        public string PointTime { get; set; } = Number(source.PointTimeMs);

        public PenSettings Read() => new(Decimal(Power, $"笔 {Reference} 功率"), Decimal(Speed, $"笔 {Reference} 速度"),
            Decimal(Frequency, $"笔 {Reference} 频率"), Integer(PointTime, $"笔 {Reference} 点时间"));
    }
}
