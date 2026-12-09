using System.Collections.Concurrent;
using Processing.Core.Jobs;

namespace Processing.Core.Engine.Simulation;

public enum SimulationFault
{
    None,
    PressUnconfirmed,
    ZAxisFault,
    SpindleFault,
    SpindleNotAtSpeed,
    MachineDisconnected,
    LaserDisconnected,
    LaserMissingSdkFeedback,
    LaserMissingPin20,
    LaserStalePin20,
    LaserPermitRevoked,
    DuplicateRequest
}

public sealed class SimulatedCell : IEngineDevices
{
    private readonly object _gate = new();
    private readonly Point3 _workOrigin;
    private readonly SimulationFault _fault;
    private readonly ConcurrentDictionary<string, Lazy<Task<DeviceReply>>> _commands = new(StringComparer.Ordinal);
    private DeviceState _state;
    private string? _triggeredLaserId;
    private string? _startedLaserId;
    private DateTimeOffset _permitExpiresAt;
    private int _stopGeneration;

    public SimulatedCell(MotionSettings motion, SimulationFault fault = SimulationFault.None, DeviceState? initialState = null)
    {
        _workOrigin = motion.WorkOriginMachineMm;
        _fault = fault;
        _state = initialState ?? new DeviceState(motion.ParkMachineMm);
    }

    public bool IsSimulation => true;

    public Task<DeviceState> ReadStateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_state.PermittedLaserId is not null && DateTimeOffset.UtcNow >= _permitExpiresAt)
                _state = _state with { PermittedLaserId = null };
            return Task.FromResult(_state);
        }
    }

    public async Task<DeviceReply> SendAsync(DeviceRequest request, CancellationToken cancellationToken)
    {
        var result = await SubmitAsync(request, cancellationToken).ConfigureAwait(false);
        if (_fault == SimulationFault.DuplicateRequest && !result.Duplicate &&
            request.Action is RunLaser or TriggerLaser or ChangeSpindle { Action: SpindleAction.Start })
            return await SubmitAsync(request, cancellationToken).ConfigureAwait(false);
        return result;
    }

    private async Task<DeviceReply> SubmitAsync(DeviceRequest request, CancellationToken cancellationToken)
    {
        var candidate = new Lazy<Task<DeviceReply>>(() => ExecuteAsync(request, cancellationToken));
        var command = _commands.GetOrAdd(request.CommandId, candidate);
        var result = await command.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        return ReferenceEquals(candidate, command) ? result : result with { Duplicate = true };
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _stopGeneration++;
            _triggeredLaserId = null;
            _state = _state with
            {
                AxesStationary = true, VacuumOn = false, SpindleRunning = false, SpindleAtSpeed = false,
                PreparedLaserId = null, PermittedLaserId = null, Pin20High = false, Pin20CompletedId = null
            };
            if (!_state.MachineConnected || !_state.LaserConnected)
                throw new IOException("模拟设备失联，无法确认停止反馈。");
        }
        return Task.CompletedTask;
    }

    private async Task<DeviceReply> ExecuteAsync(DeviceRequest request, CancellationToken cancellationToken)
    {
        int generation;
        lock (_gate)
            generation = _stopGeneration;

        try
        {
            if (request.Action is RunLaser laser)
                return await ProcessLaserAsync(request, laser, generation, cancellationToken).ConfigureAwait(false);

            await Task.Delay(request.Action is ExecuteMill ? 25 : 1, cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_stopGeneration != generation)
                    return Reply(request, DeviceOutcome.Stopped, "设备已停止，动作未继续。");
                return Apply(request);
            }
        }
        catch (OperationCanceledException)
        {
            return Reply(request, DeviceOutcome.Unknown, "收到取消，保留此命令的未知结果。");
        }
    }

    // 同一锁内修改模拟状态，查询反馈时可获得一致快照。
    private DeviceReply Apply(DeviceRequest request)
    {
        if (!_state.MachineConnected)
            return Reply(request, DeviceOutcome.Unknown, "模拟 LinuxCNC 服务失联。");

        switch (request.Action)
        {
            case MoveAxes move:
                if (_fault == SimulationFault.MachineDisconnected)
                {
                    _state = _state with { MachineConnected = false };
                    return Reply(request, DeviceOutcome.Unknown, "运动期间模拟 LinuxCNC 服务失联。");
                }
                if (_fault == SimulationFault.ZAxisFault)
                {
                    _state = _state with { ZAxisFault = true };
                    return Reply(request, DeviceOutcome.Failed, "模拟 Z 轴故障。");
                }
                _state = _state with { MachinePosition = DevicePosition(move.Target), AxesStationary = true, PressConfirmed = false };
                break;
            case SetSlide slide:
                _state = _state with { SlideUp = slide.Up, PressConfirmed = false };
                break;
            case SetOutput output when output.Signal == "vacuum":
                _state = _state with { VacuumOn = output.Value };
                break;
            case SetOutput:
                // 其它语义输出用命令和独立反馈表示，流程无需读取输出回路。
                break;
            case ConfirmStockPick when !_state.VacuumOn:
                return Reply(request, DeviceOutcome.Failed, "取料未建立负压。");
            case ConfirmStockPick:
                break;
            case ConfirmPress:
                if (_state.SlideUp || !_state.AxesStationary || _fault == SimulationFault.PressUnconfirmed)
                    return Reply(request, DeviceOutcome.Failed, "模拟压紧条件未确认。");
                _state = _state with { PressConfirmed = true };
                break;
            case ChangeSpindle spindle:
                ChangeSimulatedSpindle(spindle.Action);
                break;
            case ExecuteMill when !_state.SlideUp || !_state.SpindleAtSpeed || _state.SpindleFault:
                return Reply(request, DeviceOutcome.Failed, "模拟铣削条件未成立。");
            case ExecuteMill mill:
                foreach (var move in mill.Program.Moves)
                    _state = _state with { MachinePosition = DevicePosition(new(CoordinateFrame.Work, move.X, move.Y, move.Z)) };
                break;
            case ConfirmOperator:
                break;
            case PrepareLaser prepare:
                if (_state.PermittedLaserId is not null)
                    return Reply(request, DeviceOutcome.Failed, "已有激光事务获得许可。");
                _state = _state with { PreparedLaserId = prepare.TransactionId, SdkCompletedId = null };
                _triggeredLaserId = null;
                break;
            case ResetLaserFeedback:
                _state = _state with { Pin20High = false, Pin20CompletedId = null };
                break;
            case GrantLaserPermit permit:
                if (_state.PreparedLaserId != permit.TransactionId || !_state.AxesStationary || _state.SpindleRunning ||
                    _state.ZAxisFault || _state.SpindleFault || permit.RequirePress && !_state.PressConfirmed)
                    return Reply(request, DeviceOutcome.Failed, "模拟联锁未发放激光许可。");
                _permitExpiresAt = permit.ExpiresAt;
                _state = _state with { PermittedLaserId = permit.TransactionId };
                break;
            case TriggerLaser trigger:
                if (_triggeredLaserId is not null || _state.Pin20High || !HasPermit(trigger.TransactionId))
                    return Reply(request, DeviceOutcome.Failed, "模拟触发条件不满足，未产生脉冲。");
                _triggeredLaserId = trigger.TransactionId;
                break;
            case ReleaseLaserPermit release:
                if (!HasPermit(release.TransactionId))
                    return Reply(request, DeviceOutcome.Unknown, "释放时本次激光许可已失效。");
                _state = _state with { PermittedLaserId = null, PreparedLaserId = null };
                _triggeredLaserId = null;
                break;
            default:
                return Reply(request, DeviceOutcome.Failed, "模拟设备不支持该动作。");
        }
        return Reply(request, DeviceOutcome.Confirmed, "模拟设备确认动作。");
    }

    private void ChangeSimulatedSpindle(SpindleAction action)
    {
        _state = action switch
        {
            SpindleAction.Start when _fault == SimulationFault.SpindleFault => _state with { SpindleFault = true },
            SpindleAction.Start => _state with { SpindleRunning = true, SpindleAtSpeed = _fault != SimulationFault.SpindleNotAtSpeed },
            SpindleAction.Stop => _state with { SpindleRunning = false, SpindleAtSpeed = false },
            SpindleAction.Reset => _state with { SpindleFault = false },
            _ => _state
        };
    }

    private async Task<DeviceReply> ProcessLaserAsync(DeviceRequest request, RunLaser laser, int generation, CancellationToken token)
    {
        lock (_gate)
        {
            if (_startedLaserId == laser.TransactionId || !HasPermit(laser.TransactionId) || (laser.Mode == LaserStartMode.ExternalTrigger ?
                _triggeredLaserId != laser.TransactionId : _triggeredLaserId is not null))
                return Reply(request, DeviceOutcome.Failed, "模拟激光启动方式或事务状态不符。");
            _startedLaserId = laser.TransactionId;
        }

        await Task.Delay(5, token).ConfigureAwait(false);
        lock (_gate)
        {
            if (_stopGeneration != generation)
                return Reply(request, DeviceOutcome.Stopped, "模拟激光已停止。");
            if (_fault == SimulationFault.LaserPermitRevoked)
                _state = _state with { PermittedLaserId = null };
            if (_fault == SimulationFault.LaserDisconnected)
                _state = _state with { LaserConnected = false };
        }

        await Task.Delay(25, token).ConfigureAwait(false);
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (_stopGeneration != generation)
                return Reply(request, DeviceOutcome.Stopped, "模拟激光已停止。");
            if (!HasPermit(laser.TransactionId) || !_state.LaserConnected)
                return Reply(request, DeviceOutcome.Unknown, "模拟激光加工期间许可撤销或连接丢失。");

            _state = _state with
            {
                SdkCompletedId = _fault == SimulationFault.LaserMissingSdkFeedback ? null : laser.TransactionId,
                Pin20High = laser.RequirePin20 && _fault != SimulationFault.LaserMissingPin20,
                Pin20CompletedId = !laser.RequirePin20 ? null : _fault switch
                {
                    SimulationFault.LaserMissingPin20 => null,
                    SimulationFault.LaserStalePin20 => "earlier-transaction",
                    _ => laser.TransactionId
                }
            };
            return Reply(request, DeviceOutcome.Confirmed, "模拟加工调用返回，等待工序所需反馈。");
        }
    }

    private bool HasPermit(string id) => _state.PermittedLaserId == id && DateTimeOffset.UtcNow < _permitExpiresAt;

    private Point3 DevicePosition(AxisTarget target)
    {
        var source = _state.MachinePosition;
        var offset = target.Frame == CoordinateFrame.Work ? _workOrigin : default;
        return new(target.X is { } x ? x + offset.X : source.X,
            target.Y is { } y ? y + offset.Y : source.Y,
            target.Z is { } z ? z + offset.Z : source.Z);
    }

    private static DeviceReply Reply(DeviceRequest request, DeviceOutcome outcome, string detail) =>
        new(request.CommandId, outcome, detail, FromSimulation: true);
}
