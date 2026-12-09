using Processing.Core.Jobs;

namespace Processing.Core.Engine;

public sealed partial class ProcessEngine
{
    private async Task ExecuteStepAsync(JobLayer layer, JobStep step, CancellationToken token)
    {
        await ReadStateAsync(token).ConfigureAwait(false);
        switch (step)
        {
            case WindowMotionStep motion:
                await ExecuteWindowMotionAsync(layer, motion, token).ConfigureAwait(false);
                break;
            case TackStep tack:
                var pen = _settings.Laser.Pens[tack.Pen.Reference];
                await ExecuteLaserAsync(tack, new LaserProgram([new(true, tack.Pen, pen, tack.Points)], IndividualPoints: true), true,
                    token).ConfigureAwait(false);
                // 模拟流程在点阵确认后、抬起压盘前释放取料负压。
                if ((await ReadStateAsync(token).ConfigureAwait(false)).VacuumOn)
                    await SendAsync(new SetOutput("vacuum", false), token).ConfigureAwait(false);
                return;
            case RetractPressStep:
                await RetractAsync(token).ConfigureAwait(false);
                break;
            case ScanStep scan:
                if (layer.Steps.Any(operation => operation is RetractPressStep))
                    await MoveAsync(new(CoordinateFrame.Work, null, null,
                        layer.LayerSurfaceZMm + _settings.Motion.ScanZOffsetMm), token).ConfigureAwait(false);
                var paths = scan.Paths.Select(path => new LaserPathCommand(path.LaserOn, path.Pen,
                    path.Pen is { } scanPen ? _settings.Laser.Pens[scanPen.Reference] : null, path.Points)).ToArray();
                await ExecuteLaserAsync(scan, new LaserProgram(Array.AsReadOnly(paths)), false, token).ConfigureAwait(false);
                return;
            case SlideUpStep:
                await SendAsync(new SetSlide(true), token).ConfigureAwait(false);
                break;
            case MillStep mill:
                await ExecuteMillAsync(mill, token).ConfigureAwait(false);
                break;
            case SetOutputStep output:
                await SendAsync(new SetOutput(output.Signal, output.Value), token).ConfigureAwait(false);
                break;
            case WaitStep wait:
                if (wait.DurationMs is { } duration)
                    await Task.Delay(duration, token).ConfigureAwait(false);
                break;
            case SpindleStep spindle:
                await ChangeSpindleAsync(spindle.Action, spindle.Rpm, token).ConfigureAwait(false);
                break;
            case ConfirmStep confirm:
                await SendAsync(new ConfirmOperator(confirm.Prompt), token).ConfigureAwait(false);
                break;
            case MoveStep move:
                await MoveAsync(AxisTarget.FromPoint(CoordinateFrame.Work, move.Target), token).ConfigureAwait(false);
                break;
            default:
                throw new StepFailure(RunStatus.Failed, $"不支持工序类型 {step.GetType().Name}。");
        }

        if (step.Settings.ExpectedFeedback.Count > 0)
            await WaitForStateAsync(state => FeedbackMatches(state, step.Settings), token).ConfigureAwait(false);
    }

    private async Task ExecuteWindowMotionAsync(JobLayer layer, WindowMotionStep motion, CancellationToken token)
    {
        var before = await ReadStateAsync(token).ConfigureAwait(false);
        if (before.VacuumOn || before.SpindleRunning || !before.AxesStationary)
            throw new StepFailure(RunStatus.Failed, "上料或换窗前须确认负压已释放、主轴停止和轴静止。");

        if (motion.Kind == WindowMotionKind.PickPlacePress)
            await PickStockAsync(motion.StockId, token).ConfigureAwait(false);

        await LiftToSafeZAsync(token).ConfigureAwait(false);
        await MoveAsync(new(CoordinateFrame.Work, motion.PressXY.X, motion.PressXY.Y, null), token).ConfigureAwait(false);
        if (motion.Kind == WindowMotionKind.PickPlacePress)
            await SendAsync(new SetSlide(false), token).ConfigureAwait(false);

        await MoveAsync(new(CoordinateFrame.Work, null, null,
            layer.LayerSurfaceZMm + _settings.Motion.PressZOffsetMm), token).ConfigureAwait(false);
        await SendAsync(new ConfirmPress(motion.WindowId), token).ConfigureAwait(false);
        await WaitForStateAsync(state => state.PressConfirmed && state.AxesStationary, token).ConfigureAwait(false);
    }

    private async Task PickStockAsync(string id, CancellationToken token)
    {
        var stock = _settings.Stocks[id];
        var reading = Checkpoint.Stocks[id];
        if (reading.RemainingSheets <= 0)
            throw new StepFailure(RunStatus.Failed, $"料堆 {id} 已无可取片材。");

        var pickZ = new AxisTarget(CoordinateFrame.Machine, null, null, reading.TopMachineZMm + stock.PickZOffsetMm);
        _settings.CheckPoint(pickZ, $"料堆 {id} 当前取料目标");
        await LiftToSafeZAsync(token).ConfigureAwait(false);
        await MoveAsync(new(CoordinateFrame.Machine, stock.PickMachineXYMm.X, stock.PickMachineXYMm.Y, null), token).ConfigureAwait(false);
        await MoveAsync(pickZ, token).ConfigureAwait(false);
        await SendAsync(new SetOutput("vacuum", true), token).ConfigureAwait(false);
        await Task.Delay(stock.PickWaitMs, token).ConfigureAwait(false);
        await SendAsync(new ConfirmStockPick(id), token).ConfigureAwait(false);

        // 取片反馈成功后即登记，后续搬运失败时仍可核对该料堆已扣除的一片。
        var stocks = Checkpoint.Stocks.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        stocks[id] = new(reading.RemainingSheets - 1, reading.TopMachineZMm - stock.SheetThicknessMm);
        Save(Checkpoint with { Stocks = EngineSettings.CopyMap(stocks) });
        Log("料堆更新", FormattableString.Invariant($"{id} 剩余 {stocks[id].RemainingSheets} 片，顶面 Z={stocks[id].TopMachineZMm:G} mm"));
    }

    private async Task RetractAsync(CancellationToken token)
    {
        var state = await ReadStateAsync(token).ConfigureAwait(false);
        var xy = _settings.Motion.ScanAvoidanceMachineXYMm;
        if (state.SpindleRunning || state.VacuumOn || xy.Y <= state.MachinePosition.Y)
            throw new StepFailure(RunStatus.Failed, "扫描避让前须确认主轴停止、负压释放，且避让位在当前位置的 Y 正方向。");

        await LiftToSafeZAsync(token).ConfigureAwait(false);
        await MoveAsync(new(CoordinateFrame.Machine, xy.X, xy.Y, null), token).ConfigureAwait(false);
    }

    private async Task ExecuteMillAsync(MillStep mill, CancellationToken token)
    {
        var state = await ReadStateAsync(token).ConfigureAwait(false);
        if (!state.SlideUp || !state.AxesStationary || state.PermittedLaserId is not null || state.SpindleFault)
            throw new StepFailure(RunStatus.Failed, "铣削前须确认滑台抬升、轴静止、激光许可释放和主轴无故障。");

        if (!state.SpindleRunning)
            await ChangeSpindleAsync(SpindleAction.Start, _settings.DefaultSpindleRpm, token).ConfigureAwait(false);
        else
            await WaitForSpindleAsync(running: true, token).ConfigureAwait(false);

        await SendMonitoredAsync(new ExecuteMill(mill.ToolId, mill.Program), CheckSpindleDuringMillAsync, token).ConfigureAwait(false);
        await ChangeSpindleAsync(SpindleAction.Stop, null, token).ConfigureAwait(false);
        await LiftToSafeZAsync(token).ConfigureAwait(false);
        var park = _settings.Motion.ParkMachineMm;
        await MoveAsync(new(CoordinateFrame.Machine, park.X, park.Y, null), token).ConfigureAwait(false);
        await MoveAsync(new(CoordinateFrame.Machine, null, null, park.Z), token).ConfigureAwait(false);
    }

    private async Task ChangeSpindleAsync(SpindleAction action, double? rpm, CancellationToken token)
    {
        var state = await ReadStateAsync(token).ConfigureAwait(false);
        if (action == SpindleAction.Start && (state.SpindleFault || state.PermittedLaserId is not null || !state.AxesStationary))
            throw new StepFailure(RunStatus.Failed, "主轴启动前须确认故障已复位、激光许可已释放和轴静止。");

        await SendAsync(new ChangeSpindle(action, rpm), token).ConfigureAwait(false);
        if (action != SpindleAction.Reset)
            await WaitForSpindleAsync(action == SpindleAction.Start, token).ConfigureAwait(false);
    }

    private Task<DeviceState> WaitForSpindleAsync(bool running, CancellationToken token) => WaitForStateAsync(state =>
    {
        if (running && state.SpindleFault)
            throw new StepFailure(RunStatus.Failed, "检测到主轴故障。");
        return running ? state.SpindleRunning && state.SpindleAtSpeed : !state.SpindleRunning;
    }, token);

    private async Task CheckSpindleDuringMillAsync(CancellationToken token)
    {
        var state = await ReadStateAsync(token).ConfigureAwait(false);
        if (state.SpindleFault || !state.SpindleRunning || !state.SpindleAtSpeed || !state.SlideUp)
            throw new StepFailure(RunStatus.Failed, "铣削期间主轴或滑台反馈失效。");
    }

    private async Task ExecuteLaserAsync(JobStep step, LaserProgram program, bool requirePress, CancellationToken token)
    {
        var transaction = $"{Checkpoint.RunId}/{step.OperationId}/laser";
        var mode = _settings.Laser.StartMode;
        var needPin20 = _settings.Laser.RequirePin20 || mode == LaserStartMode.ExternalTrigger ||
            step.Settings.ExpectedFeedback.Any(item => item.Signal == "laser_done" && item.EqualsValue);
        if (needPin20 && step.Settings.ExpectedFeedback.Any(item => item.Signal == "laser_done" && !item.EqualsValue))
            throw new StepFailure(RunStatus.Failed, "期望 PIN20 为低电平与本工序需要新完成反馈相冲突。");

        await CheckLaserConditionsAsync(requirePress, null, token).ConfigureAwait(false);
        await SendAsync(new PrepareLaser(transaction, program), token).ConfigureAwait(false);
        var prepared = await CheckLaserConditionsAsync(requirePress, null, token).ConfigureAwait(false);
        if (prepared.PreparedLaserId != transaction)
            throw new StepFailure(RunStatus.Failed, "激光就绪标识与当前事务不符。");
        Log("激光已准备", transaction);

        if (needPin20)
        {
            await SendAsync(new ResetLaserFeedback(transaction), token).ConfigureAwait(false);
            if ((await ReadStateAsync(token).ConfigureAwait(false)).Pin20High)
                throw new StepFailure(RunStatus.Failed, "激光完成输入未回到基线。");
        }

        await SendAsync(new GrantLaserPermit(transaction, requirePress, _stepDeadline), token).ConfigureAwait(false);
        await CheckLaserConditionsAsync(requirePress, transaction, token).ConfigureAwait(false);
        Log("激光许可有效", transaction);
        if (mode == LaserStartMode.ExternalTrigger)
            await SendAsync(new TriggerLaser(transaction), token).ConfigureAwait(false);

        Log("激光加工中", transaction);
        await SendMonitoredAsync(new RunLaser(transaction, mode, needPin20),
            async ct => { await CheckLaserConditionsAsync(requirePress, transaction, ct).ConfigureAwait(false); }, token).ConfigureAwait(false);

        while (true)
        {
            var state = await CheckLaserConditionsAsync(requirePress, transaction, token).ConfigureAwait(false);
            if (state.SdkCompletedId == transaction &&
                (!needPin20 || state.Pin20High && state.Pin20CompletedId == transaction) && FeedbackMatches(state, step.Settings))
                break;
            await Task.Delay(FeedbackInterval, token).ConfigureAwait(false);
        }

        await SendAsync(new ReleaseLaserPermit(transaction), token).ConfigureAwait(false);
        if (needPin20)
        {
            await SendAsync(new ResetLaserFeedback(transaction), token).ConfigureAwait(false);
            if ((await ReadStateAsync(token).ConfigureAwait(false)).Pin20High)
                throw new StepFailure(RunStatus.Failed, "结束后激光完成输入未复位。");
        }
        Log("激光模拟完成", transaction);
    }

    private async Task<DeviceState> CheckLaserConditionsAsync(bool requirePress, string? permitId, CancellationToken token)
    {
        var state = await ReadStateAsync(token).ConfigureAwait(false);
        if (!state.LaserConnected)
            throw new StepFailure(RunStatus.Unknown, "激光工作进程失联。");
        if (!state.AxesStationary || state.SpindleRunning || state.SpindleFault || requirePress && !state.PressConfirmed)
            throw new StepFailure(permitId is null ? RunStatus.Failed : RunStatus.Unknown, "激光加工条件失效。");
        if (permitId is not null && state.PermittedLaserId != permitId)
            throw new StepFailure(RunStatus.Unknown, DateTimeOffset.UtcNow >= _stepDeadline
                ? "工序超时，结果未知，保留当前工序。"
                : "本次激光许可已撤销。");
        return state;
    }

    private static bool FeedbackMatches(DeviceState state, OperationSettings settings) =>
        settings.ExpectedFeedback.All(item => state.ReadSignal(item.Signal) == item.EqualsValue);

    private Task LiftToSafeZAsync(CancellationToken token) =>
        MoveAsync(new(CoordinateFrame.Machine, null, null, _settings.Motion.SafeZMachineMm), token);

    private async Task MoveAsync(AxisTarget target, CancellationToken token)
    {
        _settings.CheckPoint(target, "当前运动目标");
        await SendAsync(new MoveAxes(target), token).ConfigureAwait(false);
        await WaitForStateAsync(state => state.AxesStationary, token).ConfigureAwait(false);
    }
}
