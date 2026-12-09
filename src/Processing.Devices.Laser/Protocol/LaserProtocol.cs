using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using Processing.Core.Engine;
using Processing.Core.Jobs;

namespace Processing.Devices.Laser.Protocol;

public enum LaserWorkerMode { Simulation, SdkTest, SdkReadOnly }
public enum LaserCommandKind { Status, Prepare, Run, Stop, Diagnose, Shutdown }
public enum LaserWorkerState { Idle, Prepared, Running, Completed, Stopped, Failed, Unknown }

public sealed record LaserWorkerRequest(string CommandId, LaserCommandKind Command, string? TransactionId = null,
    LaserProgram? Program = null, DateTimeOffset? PermitExpiresAt = null, string? TemplatePath = null, int PenNumber = 0);

public sealed record LaserWorkerReply(string CommandId, string? TransactionId, LaserWorkerState State, bool Simulated,
    string Message, bool Duplicate = false, int CompletedActions = 0, SdkDiagnosticReport? Report = null);

public sealed record SdkFile(string Name, string? Version, string? Machine, string Sha256);
public sealed record SdkCall(string Name, int? ReturnCode, string Detail);
public sealed record SdkEntity(string Name, Point2? Min, Point2? Max, int Index = 0, string? Library = null, int? Pen = null);
public sealed record SdkPen(int Number, int Repeat, double SpeedMmPerSecond, double PowerPercent, int FrequencyHz, double PointTimeMs);
public sealed record SdkPreview(int Width, int Height, bool Released);
public sealed record SdkDiagnosticReport(LaserWorkerMode Mode, string Directory, IReadOnlyList<SdkFile> Files,
    IReadOnlyList<SdkCall> Calls, IReadOnlyList<SdkEntity> Entities, SdkPen? Pen, int? InputWord, SdkPreview? Preview,
    bool Complete, string? Problem);

public static class LaserWire
{
    public const int Version = 1;
    private const int MaxBytes = 64 * 1024 * 1024;
    public static JsonSerializerOptions Json { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) }
    };

    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Frame<T>(Version, value), Json);
        if (bytes.Length > MaxBytes)
            throw new InvalidDataException("激光工作进程的报文超过大小限制。");
        var prefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, bytes.Length);
        await stream.WriteAsync(prefix, token).ConfigureAwait(false);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token) where T : class
    {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, token).ConfigureAwait(false);
        var size = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (size <= 0 || size > MaxBytes)
            throw new InvalidDataException("激光工作进程的报文长度无效。");
        var bytes = new byte[size];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        var frame = JsonSerializer.Deserialize<Frame<T>>(bytes, Json);
        if (frame?.Version != Version || frame.Body is null)
            throw new InvalidDataException("激光工作进程的协议版本或报文内容无效。");
        return frame.Body;
    }

    private sealed record Frame<T>(int Version, T Body);
}
