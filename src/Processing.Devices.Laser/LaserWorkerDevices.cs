using Processing.Core.Engine;
using Processing.Devices.Laser.Protocol;

namespace Processing.Devices.Laser;

// 第一阶段把激光调用接到 x86 模拟工作进程，LinuxCNC 的许可和物理反馈仍由工序模拟器提供。
public sealed class LaserWorkerDevices : IEngineDevices
{
    private readonly IEngineDevices _cell;
    private readonly LaserWorkerClient _worker;
    private string? _transaction;
    private GrantLaserPermit? _permit;

    public LaserWorkerDevices(IEngineDevices cell, LaserWorkerClient worker)
    {
        if (!cell.IsSimulation || worker.Mode != LaserWorkerMode.Simulation)
            throw new ArgumentException("工序适配器需要模拟设备和模拟激光进程。");
        _cell = cell;
        _worker = worker;
    }

    public bool IsSimulation => true;

    public async Task<DeviceState> ReadStateAsync(CancellationToken cancellationToken)
    {
        var state = await _cell.ReadStateAsync(cancellationToken).ConfigureAwait(false);
        return _worker.HasExited ? state with { LaserConnected = false } : state;
    }

    public async Task<DeviceReply> SendAsync(DeviceRequest request, CancellationToken cancellationToken)
    {
        var workerReply = await SendLaserAsync(request, cancellationToken).ConfigureAwait(false);
        if (workerReply is { State: not (LaserWorkerState.Prepared or LaserWorkerState.Completed) })
        {
            var outcome = workerReply.State switch
            {
                LaserWorkerState.Unknown => DeviceOutcome.Unknown,
                LaserWorkerState.Stopped => DeviceOutcome.Stopped,
                _ => DeviceOutcome.Failed
            };
            return new(request.CommandId, outcome, workerReply.Message, FromSimulation: true, workerReply.Duplicate);
        }

        var result = await _cell.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (result.Outcome == DeviceOutcome.Confirmed)
        {
            if (request.Action is GrantLaserPermit permit)
                Volatile.Write(ref _permit, permit);
            if (request.Action is ReleaseLaserPermit release && Volatile.Read(ref _transaction) == release.TransactionId)
            {
                Volatile.Write(ref _permit, null);
                Volatile.Write(ref _transaction, null);
            }
        }
        return workerReply is null ? result : result with
        {
            Detail = $"x86 工作进程：{workerReply.Message} {result.Detail}",
            Duplicate = workerReply.Duplicate || result.Duplicate
        };
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Volatile.Write(ref _permit, null);
        var transaction = Volatile.Read(ref _transaction);
        var stopWorker = transaction is null ? Task.CompletedTask : StopWorkerAsync(transaction, cancellationToken);
        try { await _cell.StopAsync(cancellationToken).ConfigureAwait(false); }
        finally { await stopWorker.ConfigureAwait(false); }
        Volatile.Write(ref _transaction, null);
    }

    private async Task StopWorkerAsync(string transaction, CancellationToken token)
    {
        var stop = await _worker.SendAsync(new(Guid.NewGuid().ToString("N"), LaserCommandKind.Stop, transaction), token)
            .ConfigureAwait(false);
        if (stop.State is not (LaserWorkerState.Stopped or LaserWorkerState.Completed))
            throw new IOException($"无法确认事务 {transaction} 的停止结果。{stop.Message}");
    }

    private Task<LaserWorkerReply?> SendLaserAsync(DeviceRequest request, CancellationToken token)
    {
        if (request.Action is not (PrepareLaser or RunLaser))
            return Task.FromResult<LaserWorkerReply?>(null);
        return SendWorkerCommandAsync(request, token);
    }

    private async Task<LaserWorkerReply?> SendWorkerCommandAsync(DeviceRequest request, CancellationToken token)
    {
        if (request.Action is PrepareLaser prepare)
        {
            Volatile.Write(ref _transaction, prepare.TransactionId);
            return await _worker.SendAsync(new(request.CommandId, LaserCommandKind.Prepare, prepare.TransactionId, prepare.Program), token)
                .ConfigureAwait(false);
        }

        var run = (RunLaser)request.Action;
        var permit = Volatile.Read(ref _permit);
        var state = await ReadStateAsync(token).ConfigureAwait(false);
        if (!state.LaserConnected)
            return new(request.CommandId, run.TransactionId, LaserWorkerState.Unknown, true, "x86 激光工作进程失联。");
        if (permit is null || permit.TransactionId != run.TransactionId || state.PermittedLaserId != run.TransactionId ||
            permit.ExpiresAt <= DateTimeOffset.UtcNow)
            return new(request.CommandId, run.TransactionId, LaserWorkerState.Failed, true, "当前事务的激光许可无效。");

        return await _worker.SendAsync(new(request.CommandId, LaserCommandKind.Run, run.TransactionId, PermitExpiresAt: permit.ExpiresAt), token)
            .ConfigureAwait(false);
    }
}
