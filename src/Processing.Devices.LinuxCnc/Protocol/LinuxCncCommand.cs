using System.Text.Json;

namespace Processing.Devices.LinuxCnc.Protocol;

public sealed record LinuxCncCommand(string CommandId, string Name, JsonElement Parameters)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    // ID 在发送前创建。超时后用原 ID 查询结果，重新提交同一对象也保持同一 ID。
    public static LinuxCncCommand Create<T>(string name, T parameters) =>
        new(Guid.NewGuid().ToString("N"), name, JsonSerializer.SerializeToElement(parameters, Json));

    public static LinuxCncCommand JogIncrement(string axis, double distanceMm, double velocityMmPerMin) =>
        Create("jog_increment", new { Axis = axis, DistanceMm = distanceMm, VelocityMmPerMin = velocityMmPerMin });

    public static LinuxCncCommand SetFeedOverride(double percent) => Create("set_feed_override", new { Percent = percent });

    public static LinuxCncCommand SetOutput(string signal, bool value) => Create("set_output", new { Signal = signal, Value = value });

    public static LinuxCncCommand Stop() => Create("stop", new { });

    public static LinuxCncCommand ResetOutputs() => Create("reset_outputs", new { });

    public static LinuxCncCommand PrepareLaser(string transactionId) => Create("prepare_laser", new { TransactionId = transactionId });

    public static LinuxCncCommand ResetLaserFeedback(string transactionId) =>
        Create("reset_laser_feedback", new { TransactionId = transactionId });

    public static LinuxCncCommand GrantLaserPermit(string transactionId, int ttlMs, bool requirePress) =>
        Create("grant_laser_permit", new { TransactionId = transactionId, TtlMs = ttlMs, RequirePress = requirePress });

    public static LinuxCncCommand TriggerLaser(string transactionId) => Create("trigger_laser", new { TransactionId = transactionId });

    public static LinuxCncCommand ReleaseLaserPermit(string transactionId) =>
        Create("release_laser_permit", new { TransactionId = transactionId });
}
