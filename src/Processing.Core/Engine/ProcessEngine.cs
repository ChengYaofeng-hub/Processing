using Processing.Core.Jobs;

namespace Processing.Core.Engine;

public sealed partial class ProcessEngine
{
    private static readonly TimeSpan FeedbackInterval = TimeSpan.FromMilliseconds(20);
    private readonly EngineSettings _settings;
    private readonly IEngineDevices _devices;
    private readonly (JobLayer Layer, JobStep Step)[] _plan;
    private readonly Action<RunCheckpoint>? _save;
    private readonly Action<EngineLog>? _log;
    private RunCheckpoint _checkpoint;
    private int _running;
    private int _pause;
    private int _commandNumber;
    private DateTimeOffset _stepDeadline;

    public ProcessEngine(JobPackage job, EngineSettings settings, IEngineDevices devices,
        RunCheckpoint? resume = null, Action<RunCheckpoint>? save = null, Action<EngineLog>? log = null)
    {
        if (!devices.IsSimulation)
            throw new EngineConfigurationException("任务 03 只接受模拟设备。");

        _settings = settings.Snapshot(job);
        _devices = devices;
        _save = save;
        _log = log;
        _plan = job.Layers.SelectMany(layer => layer.Steps.Select(step => (layer, step))).ToArray();
        var fingerprint = RunIdentity.CreateFingerprint(job, _settings);
        _checkpoint = resume is null ? CreateCheckpoint(fingerprint) : CheckResume(resume, fingerprint);
    }

    public RunCheckpoint Checkpoint => Volatile.Read(ref _checkpoint);

    public void RequestPause() => Interlocked.Exchange(ref _pause, 1);

    public void UpdateStockReading(string stockId, StockReading reading)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            throw new InvalidOperationException("请在工序边界暂停后更新料堆实测余量。");
        try
        {
            var checkpoint = Checkpoint;
            if (checkpoint.RequiresReview || checkpoint.Status is not (RunStatus.Ready or RunStatus.Paused or RunStatus.Stopped))
                throw new InvalidOperationException("料堆余量只能在启动前或已确认的工序边界更新。");
            CheckStockReading(stockId, reading);
            var stocks = checkpoint.Stocks.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            stocks[stockId] = reading;
            Save(checkpoint with { Stocks = EngineSettings.CopyMap(stocks) });
            Log("料堆人工调整", FormattableString.Invariant($"{stockId} 剩余 {reading.RemainingSheets} 片，顶面 Z={reading.TopMachineZMm:G} mm"));
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    public async Task<RunCheckpoint> RunAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0)
            throw new InvalidOperationException("同一工序引擎已有运行在进行。");

        try
        {
            return await RunStepsAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task<RunCheckpoint> RunStepsAsync(CancellationToken cancellationToken)
    {
        if (Checkpoint.RequiresReview)
        {
            Log("待核对", "上次运行在工序内结束，须核实结果和料堆余量。此记录保留在原工序。");
            if (Checkpoint.Status == RunStatus.Running)
                Save(Checkpoint with { Status = RunStatus.Unknown });
            return Checkpoint;
        }

        if (Checkpoint.Status == RunStatus.Completed)
            return Checkpoint;

        Save(Checkpoint with { Status = RunStatus.Running });
        while (Checkpoint.NextStepIndex < _plan.Length)
        {
            if (cancellationToken.IsCancellationRequested)
                return await EndAsync(RunStatus.Stopped, "在已确认的工序边界停止。").ConfigureAwait(false);
            if (Interlocked.Exchange(ref _pause, 0) != 0)
            {
                Save(Checkpoint with { Status = RunStatus.Paused });
                Log("已暂停", "已到达工序边界。");
                return Checkpoint;
            }

            var (layer, step) = _plan[Checkpoint.NextStepIndex];
            _commandNumber = 0;
            _stepDeadline = DateTimeOffset.UtcNow.AddMilliseconds(step.Settings.TimeoutMs);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(step.Settings.TimeoutMs);

            try
            {
                Save(Checkpoint with { ActiveOperationId = step.OperationId });
                Log("工序开始", $"第 {layer.Index} 层，期限 {step.Settings.TimeoutMs} ms。");
                await ExecuteStepAsync(layer, step, deadline.Token).ConfigureAwait(false);
                var state = await ReadStateAsync(deadline.Token).ConfigureAwait(false);
                Save(Checkpoint with { NextStepIndex = Checkpoint.NextStepIndex + 1, ActiveOperationId = null, DeviceState = state });
                Log("模拟工序完成", "所需反馈已确认。", operationId: step.OperationId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return await EndAsync(RunStatus.Stopped, "收到停止请求，当前工序结果待核对。").ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                return await EndAsync(RunStatus.Unknown, "工序超时，结果未知，保留当前工序。").ConfigureAwait(false);
            }
            catch (StepFailure failure)
            {
                return await EndAsync(failure.Status, failure.Message).ConfigureAwait(false);
            }
            catch (EngineConfigurationException failure)
            {
                return await EndAsync(RunStatus.Failed, failure.Message).ConfigureAwait(false);
            }
            catch (IOException failure)
            {
                return await EndAsync(RunStatus.Unknown, $"工序读写失败，结果待核对。{failure.Message}").ConfigureAwait(false);
            }
        }

        Save(Checkpoint with { Status = RunStatus.Completed });
        Log("模拟运行完成", $"确认完成 {Checkpoint.NextStepIndex} 个工序。");
        return Checkpoint;
    }

    private RunCheckpoint CreateCheckpoint(string fingerprint)
    {
        var stocks = _settings.Stocks.ToDictionary(pair => pair.Key,
            pair => new StockReading(pair.Value.RemainingSheets, pair.Value.TopMachineZMm), StringComparer.Ordinal);
        return new(Guid.NewGuid().ToString("N"), fingerprint, 0, RunStatus.Ready, null,
            EngineSettings.CopyMap(stocks), new DeviceState(_settings.Motion.ParkMachineMm));
    }

    private RunCheckpoint CheckResume(RunCheckpoint resume, string fingerprint)
    {
        if (resume.Fingerprint != fingerprint)
            throw new EngineConfigurationException("加工包或执行配置已变更，请为当前包和配置建立新的运行记录。");
        if (!Guid.TryParseExact(resume.RunId, "N", out _) || !Enum.IsDefined(resume.Status) ||
            resume.NextStepIndex < 0 || resume.NextStepIndex > _plan.Length || resume.Stocks is null || resume.DeviceState is null ||
            resume.Status == RunStatus.Completed && resume.NextStepIndex != _plan.Length ||
            resume.ActiveOperationId is { } active &&
            (resume.NextStepIndex == _plan.Length || _plan[resume.NextStepIndex].Step.OperationId != active))
            throw new EngineConfigurationException("运行记录的工序位置无效。");

        if (resume.Stocks.Count != _settings.Stocks.Count)
            throw new EngineConfigurationException("运行记录中的料堆与执行配置不一致。");
        foreach (var (id, stock) in resume.Stocks)
            CheckStockReading(id, stock);
        return resume with { Stocks = EngineSettings.CopyMap(resume.Stocks) };
    }

    private void CheckStockReading(string id, StockReading stock)
    {
        if (!_settings.Stocks.TryGetValue(id, out var config) || stock is null ||
            stock.RemainingSheets < 0 || !double.IsFinite(stock.TopMachineZMm))
            throw new EngineConfigurationException($"料堆 {id} 的实测余量无效。");
        if (stock.RemainingSheets > 0)
            _settings.CheckPoint(new(CoordinateFrame.Machine, null, null, stock.TopMachineZMm + config.PickZOffsetMm), $"料堆 {id} 实测取料 Z");
    }

    private void Save(RunCheckpoint checkpoint)
    {
        _save?.Invoke(checkpoint);
        Volatile.Write(ref _checkpoint, checkpoint);
    }

    private void Log(string type, string message, string? commandId = null, string? operationId = null) =>
        _log?.Invoke(new(DateTimeOffset.UtcNow, Checkpoint.RunId, operationId ?? Checkpoint.ActiveOperationId, commandId, type, message));

    private async Task<RunCheckpoint> EndAsync(RunStatus status, string detail)
    {
        Log(status == RunStatus.Unknown ? "结果未知" : status == RunStatus.Stopped ? "请求停止" : "工序失败", detail);
        using var stopDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        DeviceState? stoppedState = null;
        try
        {
            await _devices.StopAsync(stopDeadline.Token).WaitAsync(stopDeadline.Token).ConfigureAwait(false);
            stoppedState = await _devices.ReadStateAsync(stopDeadline.Token).WaitAsync(stopDeadline.Token).ConfigureAwait(false);
            Log("模拟停止反馈", "停止请求已处理。");
        }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            Log("停止结果未知", error.Message);
            status = RunStatus.Unknown;
        }

        Save(Checkpoint with { Status = status, DeviceState = stoppedState ?? Checkpoint.DeviceState });
        return Checkpoint;
    }

    private async Task<DeviceState> ReadStateAsync(CancellationToken cancellationToken)
    {
        var state = await _devices.ReadStateAsync(cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
        if (!state.MachineConnected)
            throw new StepFailure(RunStatus.Unknown, "LinuxCNC 服务失联。");
        if (state.ZAxisFault)
            throw new StepFailure(RunStatus.Failed, "检测到 Z 轴故障。");
        return state;
    }

    private async Task<DeviceState> WaitForStateAsync(Func<DeviceState, bool> condition, CancellationToken cancellationToken)
    {
        while (true)
        {
            var state = await ReadStateAsync(cancellationToken).ConfigureAwait(false);
            if (condition(state))
                return state;
            await Task.Delay(FeedbackInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SendAsync(DeviceAction action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var operationId = Checkpoint.ActiveOperationId!;
        var commandId = $"{Checkpoint.RunId}/{operationId}/{++_commandNumber}";
        Log("模拟命令提交", Describe(action), commandId);
        var result = await _devices.SendAsync(new(commandId, operationId, action), cancellationToken)
            .WaitAsync(cancellationToken).ConfigureAwait(false);
        if (result.CommandId != commandId || !result.FromSimulation)
            throw new StepFailure(RunStatus.Unknown, "设备反馈的命令标识或来源不匹配。");

        Log(result.Outcome == DeviceOutcome.Confirmed ? "模拟反馈已确认" : "模拟反馈异常", result.Detail, commandId);
        if (result.Duplicate)
            Log("重复请求", "已查询原命令结果。", commandId);
        cancellationToken.ThrowIfCancellationRequested();
        if (result.Outcome != DeviceOutcome.Confirmed)
            throw new StepFailure(result.Outcome switch
            {
                DeviceOutcome.Failed => RunStatus.Failed,
                DeviceOutcome.Stopped => RunStatus.Stopped,
                _ => RunStatus.Unknown
            }, result.Detail);
    }

    private async Task SendMonitoredAsync(DeviceAction action, Func<CancellationToken, Task> check, CancellationToken cancellationToken)
    {
        using var commandCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var command = SendAsync(action, commandCancellation.Token);
        try
        {
            while (await Task.WhenAny(command, Task.Delay(FeedbackInterval, cancellationToken)).ConfigureAwait(false) != command)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await check(cancellationToken).ConfigureAwait(false);
            }
            await command.ConfigureAwait(false);
            await check(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            commandCancellation.Cancel();
            // 收束正在等待的命令，保留触发停止的首个错误。
            try { await command.ConfigureAwait(false); }
            catch (Exception) { }
            throw;
        }
    }

    private static string Describe(DeviceAction action) => action switch
    {
        MoveAxes move => FormattableString.Invariant($"移动 {move.Target.Frame} X={move.Target.X} Y={move.Target.Y} Z={move.Target.Z}"),
        SetOutput output => $"设置 {output.Signal}={output.Value}",
        ChangeSpindle spindle => FormattableString.Invariant($"主轴 {spindle.Action} {spindle.Rpm} rpm"),
        SetSlide slide => slide.Up ? "抬升滑台" : "滑台到压紧工作位",
        ConfirmStockPick stock => $"确认从料堆 {stock.StockId} 取片",
        ConfirmPress press => $"确认窗口 {press.WindowId} 已压紧",
        ConfirmOperator confirm => confirm.Prompt,
        ExecuteMill mill => $"铣削 {mill.Program.Resource}",
        PrepareLaser laser => DescribeLaserProgram(laser),
        GrantLaserPermit laser => $"请求激光许可，事务 {laser.TransactionId}",
        TriggerLaser laser => $"外触发一次，事务 {laser.TransactionId}",
        RunLaser laser => $"激光加工 {laser.Mode}，事务 {laser.TransactionId}",
        ResetLaserFeedback laser => $"复位激光完成反馈，事务 {laser.TransactionId}",
        ReleaseLaserPermit laser => $"释放激光许可，事务 {laser.TransactionId}",
        _ => throw new InvalidOperationException("缺少设备动作说明。")
    };

    private static string DescribeLaserProgram(PrepareLaser laser)
    {
        var pens = laser.Program.Paths.Where(path => path.LaserOn && path.Pen is not null && path.Parameters is not null)
            .DistinctBy(path => path.Pen!.Reference)
            .Select(path => FormattableString.Invariant($"笔 {path.Pen!.Reference}#{path.Pen.Number} 功率 {path.Parameters!.PowerPercent}%、速度 {path.Parameters.SpeedMmPerSecond} mm/s、频率 {path.Parameters.FrequencyKhz} kHz、点时间 {path.Parameters.PointTimeMs} ms"));
        return $"准备 {laser.Program.Paths.Count} 段激光数据，事务 {laser.TransactionId}。{string.Join("。", pens)}";
    }

    private sealed class StepFailure(RunStatus status, string message) : Exception(message)
    {
        public RunStatus Status { get; } = status;
    }
}
