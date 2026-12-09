using Processing.Core.Engine;

namespace Processing.App.Simulation;

// 在现有设备接口观察模拟反馈，并把操作员确认交给界面。
internal sealed class ObservedSimulationDevices(IEngineDevices inner, Action<DeviceState> stateChanged,
    Action<string, LaserAction, DeviceReply?> laserCommand, Func<string, CancellationToken, Task<bool>> confirm) : IEngineDevices
{
    private DeviceState? _lastState;
    public bool IsSimulation => inner.IsSimulation;

    public async Task<DeviceState> ReadStateAsync(CancellationToken cancellationToken)
    {
        var state = await inner.ReadStateAsync(cancellationToken).ConfigureAwait(false);
        if (Interlocked.Exchange(ref _lastState, state) != state)
            stateChanged(state);
        return state;
    }

    public async Task<DeviceReply> SendAsync(DeviceRequest request, CancellationToken cancellationToken)
    {
        if (request.Action is ConfirmOperator prompt && !await confirm(prompt.Prompt, cancellationToken).ConfigureAwait(false))
            return new(request.CommandId, DeviceOutcome.Failed, "操作员拒绝确认。", FromSimulation: true);

        var laser = request.Action as LaserAction;
        if (laser is not null)
            laserCommand(request.OperationId, laser, null);
        var result = await inner.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (laser is not null)
            laserCommand(request.OperationId, laser, result);
        return result;
    }

    public Task StopAsync(CancellationToken cancellationToken) => inner.StopAsync(cancellationToken);
}
