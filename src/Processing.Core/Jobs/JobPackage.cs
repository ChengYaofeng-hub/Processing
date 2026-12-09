namespace Processing.Core.Jobs;

public sealed record JobPackage(string FormatVersion, string Units, string PartFrame, string MachineProfileId, string? JobId,
    IReadOnlyList<JobLayer> Layers)
{
    public double MaxSpindleRpm { get; init; } = double.MaxValue;
    // 当前契约生成预览与模拟所需的数据。真实设备的放行由后续适配和联锁处理。
    public bool HardwareExecutionEnabled => false;
}

// Operations 保留包中的分组，Steps 按每个窗口的运动、点阵顺序展开。
public sealed record JobLayer(int Index, double LayerSurfaceZMm, IReadOnlyList<JobOperation> Operations,
    IReadOnlyList<JobStep> Steps);

public abstract record JobOperation(string OperationId);

public abstract record JobStep(string OperationId, OperationSettings Settings) : JobOperation(OperationId);

public sealed record OperationSettings(int TimeoutMs, IReadOnlyList<FeedbackCondition> ExpectedFeedback);

public sealed record FeedbackCondition(string Signal, bool EqualsValue);

public readonly record struct Point2(double X, double Y);

public readonly record struct Point3(double X, double Y, double Z);

public sealed record ProcessSheetOperation(string OperationId, string Resource, string SheetId, string StockId,
    IReadOnlyList<SheetWindow> Windows) : JobOperation(OperationId);

public sealed record SheetWindow(string WindowId, Point2 PressXY, WindowMotionStep Motion, TackStep Tack);

public enum WindowMotionKind
{
    PickPlacePress,
    RepositionPress
}

// 运动段记录首次压紧或后续换窗。后续工序引擎结合机床配置拆解为具体动作。
public sealed record WindowMotionStep(string OperationId, OperationSettings Settings, string SheetId, string StockId,
    string WindowId, Point2 PressXY, WindowMotionKind Kind)
    : JobStep(OperationId, Settings);

public sealed record LaserPen(string Reference, int Number);

// 点阵和扫描都保留加工包提供的激光设备坐标和点序。
public sealed record TackStep(string OperationId, OperationSettings Settings, string SheetId, string WindowId,
    LaserPen Pen, IReadOnlyList<Point2> Points) : JobStep(OperationId, Settings);

public sealed record RetractPressStep(string OperationId, OperationSettings Settings, string Direction)
    : JobStep(OperationId, Settings);

public sealed record ScanStep(string OperationId, OperationSettings Settings, string Resource,
    IReadOnlyList<ScanPath> Paths) : JobStep(OperationId, Settings);

public sealed record ScanPath(bool LaserOn, LaserPen? Pen, IReadOnlyList<Point2> Points);

public sealed record SlideUpStep(string OperationId, OperationSettings Settings) : JobStep(OperationId, Settings);

public sealed record MillStep(string OperationId, OperationSettings Settings, string ToolId, MillProgram Program)
    : JobStep(OperationId, Settings);

public sealed record MillProgram(string Resource, IReadOnlyList<MillMove> Moves);

public sealed record MillMove(int LineNumber, bool Rapid, double? X, double? Y, double? Z, double? FeedMmPerMinute);

public sealed record SetOutputStep(string OperationId, OperationSettings Settings, string Signal, bool Value)
    : JobStep(OperationId, Settings);

public sealed record WaitStep(string OperationId, OperationSettings Settings, int? DurationMs)
    : JobStep(OperationId, Settings);

public enum SpindleAction
{
    Start,
    Stop,
    Reset
}

public sealed record SpindleStep(string OperationId, OperationSettings Settings, SpindleAction Action, double? Rpm)
    : JobStep(OperationId, Settings);

public sealed record ConfirmStep(string OperationId, OperationSettings Settings, string Prompt)
    : JobStep(OperationId, Settings);

public sealed record MoveStep(string OperationId, OperationSettings Settings, Point3 Target) : JobStep(OperationId, Settings);
