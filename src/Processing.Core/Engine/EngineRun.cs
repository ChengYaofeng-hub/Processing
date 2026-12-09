using System.Security.Cryptography;
using System.Text.Json;
using Processing.Core.Jobs;

namespace Processing.Core.Engine;

public enum RunStatus { Ready, Running, Completed, Paused, Failed, Stopped, Unknown }

public sealed record EngineLog(DateTimeOffset Time, string RunId, string? OperationId, string? CommandId,
    string Event, string Message);

// 活动工序在发送指令前入盘。重启读到活动工序时，须先核对现场或模拟状态。
public sealed record RunCheckpoint(string RunId, string Fingerprint, int NextStepIndex, RunStatus Status,
    string? ActiveOperationId, IReadOnlyDictionary<string, StockReading> Stocks, DeviceState DeviceState)
{
    public bool RequiresReview => ActiveOperationId is not null || Status == RunStatus.Unknown;
}

public sealed class CheckpointStore : IDisposable
{
    private readonly string _path;
    private readonly FileStream _lease;

    public CheckpointStore(string path)
    {
        _path = Path.GetFullPath(path);
        // 独占同一记录的写入权，防止两个进程推进同一运行。
        _lease = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public RunCheckpoint? Load() => File.Exists(_path) ? EngineJson.Read<RunCheckpoint>(_path) : null;

    public void Save(RunCheckpoint checkpoint) => EngineJson.Write(_path, checkpoint);

    public void Dispose() => _lease.Dispose();
}

internal static class RunIdentity
{
    public static string CreateFingerprint(JobPackage job, EngineSettings settings)
    {
        var content = new
        {
            job.FormatVersion, job.MachineProfileId, job.JobId,
            Layers = job.Layers.Select(layer => new
            {
                layer.Index,
                layer.LayerSurfaceZMm,
                Steps = layer.Steps.Select(step => new { Type = step.GetType().Name, Value = (object)step })
            }),
            settings.Motion,
            Stocks = settings.Stocks.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            settings.Laser.StartMode,
            settings.Laser.RequirePin20,
            Pens = settings.Laser.Pens.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            settings.DefaultSpindleRpm
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(content, EngineJson.Options)));
    }
}
