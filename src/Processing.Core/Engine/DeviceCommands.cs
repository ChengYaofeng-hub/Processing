using Processing.Core.Jobs;

namespace Processing.Core.Engine;

public enum CoordinateFrame { Machine, Work }

// 空轴保持当前位置。Work 目标仍以包中的 G54 数值传给设备接口。
public sealed record AxisTarget(CoordinateFrame Frame, double? X, double? Y, double? Z)
{
    public static AxisTarget FromPoint(CoordinateFrame frame, Point3 point) => new(frame, point.X, point.Y, point.Z);
}

public abstract record DeviceAction;
public sealed record MoveAxes(AxisTarget Target) : DeviceAction;
public sealed record SetSlide(bool Up) : DeviceAction;
public sealed record SetOutput(string Signal, bool Value) : DeviceAction;
public sealed record ConfirmStockPick(string StockId) : DeviceAction;
public sealed record ConfirmPress(string WindowId) : DeviceAction;
public sealed record ConfirmOperator(string Prompt) : DeviceAction;
public sealed record ChangeSpindle(SpindleAction Action, double? Rpm) : DeviceAction;
public sealed record ExecuteMill(string ToolId, MillProgram Program) : DeviceAction;

public sealed record LaserPathCommand(bool LaserOn, LaserPen? Pen, PenSettings? Parameters, IReadOnlyList<Point2> Points);
public sealed record LaserProgram(IReadOnlyList<LaserPathCommand> Paths, bool IndividualPoints = false);

public abstract record LaserAction(string TransactionId) : DeviceAction;
public sealed record PrepareLaser(string TransactionId, LaserProgram Program) : LaserAction(TransactionId);
public sealed record ResetLaserFeedback(string TransactionId) : LaserAction(TransactionId);
public sealed record GrantLaserPermit(string TransactionId, bool RequirePress, DateTimeOffset ExpiresAt) : LaserAction(TransactionId);
public sealed record TriggerLaser(string TransactionId) : LaserAction(TransactionId);
public sealed record RunLaser(string TransactionId, LaserStartMode Mode, bool RequirePin20) : LaserAction(TransactionId);
public sealed record ReleaseLaserPermit(string TransactionId) : LaserAction(TransactionId);

public sealed record DeviceRequest(string CommandId, string OperationId, DeviceAction Action);

public enum DeviceOutcome { Confirmed, Failed, Unknown, Stopped }

public sealed record DeviceReply(string CommandId, DeviceOutcome Outcome, string Detail, bool FromSimulation,
    bool Duplicate = false);

public sealed record DeviceState(Point3 MachinePosition, bool MachineConnected = true, bool LaserConnected = true,
    bool AxesStationary = true, bool ZAxisFault = false, bool SlideUp = true, bool PressConfirmed = false,
    bool SpindleFault = false, bool SpindleRunning = false, bool SpindleAtSpeed = false, bool VacuumOn = false,
    string? PreparedLaserId = null, string? PermittedLaserId = null, string? SdkCompletedId = null,
    bool Pin20High = false, string? Pin20CompletedId = null)
{
    internal bool? ReadSignal(string name) => name switch
    {
        "laser_done" => Pin20High,
        "spindle_fault" => SpindleFault,
        "spindle_running" => SpindleRunning,
        "spindle_at_speed" => SpindleAtSpeed,
        "z_axis_fault" => ZAxisFault,
        "axes_stationary" => AxesStationary,
        "press_confirmed" => PressConfirmed,
        "laser_sdk_completed" => SdkCompletedId is not null,
        _ => null
    };
}

public interface IEngineDevices
{
    bool IsSimulation { get; }
    Task<DeviceState> ReadStateAsync(CancellationToken cancellationToken);
    Task<DeviceReply> SendAsync(DeviceRequest request, CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken);
}
