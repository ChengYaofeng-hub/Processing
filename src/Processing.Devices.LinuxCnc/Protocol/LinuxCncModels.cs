using System.Text.Json;

namespace Processing.Devices.LinuxCnc.Protocol;

public interface ILinuxCncResponse
{
    int ProtocolVersion { get; }
    string ServiceId { get; }
}

public sealed record LinuxCncCapabilities(bool JogIncrement, bool FeedOverride, bool Command);

public sealed record LinuxCncHealth(int ProtocolVersion, string ServiceId, string Mode, string? LaserMode,
    LinuxCncCapabilities Capabilities) : ILinuxCncResponse;

public sealed record CncPosition(double? X, double? Y, double? Z);

public sealed record CncMachineState(bool Connected, bool? Enabled, bool? Estop, bool? Stationary,
    string? Mode, int? ActiveWorkOffset, double? FeedOverridePercent, bool? FeedOverrideEnabled,
    CncPosition? PositionMm, IReadOnlyList<bool>? HomedJoints, string? Detail);

// Value 保留布尔、数值或空值。Quality 说明是模拟、现场读值、未映射或读取失败。
public sealed record CncSignal(string Name, string Terminal, string Label, string Direction, string Kind,
    string Quality, JsonElement? Value, string? HalPin);

public sealed record CncLaserTransaction(string TransactionId, string Mode, string Status, bool PermitValid,
    DateTimeOffset? ExpiresAt, int PulseCount, bool Pin20High, string? FeedbackFor);

public sealed record LinuxCncStatus(int ProtocolVersion, string ServiceId, string Mode, string? LaserMode,
    LinuxCncCapabilities Capabilities, CncMachineState Machine, IReadOnlyList<CncSignal> Signals,
    CncLaserTransaction? Laser, DateTimeOffset SampledAt) : ILinuxCncResponse;

public sealed record CncCommandResult(string CommandId, string Name, string Status, string Code, string Message,
    bool FromSimulation, bool Duplicate, DateTimeOffset RecordedAt);

public sealed record CncCommandResponse(int ProtocolVersion, string ServiceId, CncCommandResult Result) : ILinuxCncResponse;

public sealed record CncLaserResponse(int ProtocolVersion, string ServiceId, CncLaserTransaction Transaction) : ILinuxCncResponse;

public sealed record CncSignalResponse(int ProtocolVersion, string ServiceId, CncSignal Signal) : ILinuxCncResponse;
