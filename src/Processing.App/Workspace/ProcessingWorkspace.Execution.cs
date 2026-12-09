using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Processing.App.Simulation;
using Processing.Core.Engine;
using Processing.Core.Engine.Simulation;
using Processing.Core.Jobs;
using Processing.Devices.Laser;
using Processing.Devices.Laser.Protocol;

namespace Processing.App.Workspace;

public partial class ProcessingWorkspace
{
    private CancellationTokenSource? _cancellation;
    private ProcessEngine? _engine;
    private SimulationRun? _run;
    private RunCheckpoint? _checkpoint;
    private TaskCompletionSource<bool>? _confirmation;
    private bool _pauseRequested;
    private bool _stopRequested;
    private bool _closeAfterRun;
    private bool _logScrollQueued;

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_job is not { } job || _settings is not { } settings || _importsChanged || _cancellation is not null)
            return;
        ResetRun();
        await ExecuteAsync(new(job, settings, _workerPath, _fault), null);
    }

    private async void Resume_Click(object sender, RoutedEventArgs e)
    {
        if (_run is { } run && _checkpoint is { Status: RunStatus.Paused, RequiresReview: false } paused &&
            _cancellation is null && !_importsChanged)
            await ExecuteAsync(run, paused);
    }

    private async Task ExecuteAsync(SimulationRun run, RunCheckpoint? resume)
    {
        _run = run;
        _stopRequested = false;
        _pauseRequested = false;
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        StopResultText.Text = "停止反馈  —";
        NoticeText.Text = "正在启动模拟设备。";
        RunStatusText.Text = "启动模拟";
        ApplySimulationSource(run.Settings, run.WorkerPath);
        UpdateControls();
        var engineStarted = false;
        var workerConnected = false;
        try
        {
            await using var worker = run.WorkerPath is { } path ? LaserWorkerClient.Launch(path, LaserWorkerMode.Simulation) : null;
            if (worker is not null)
            {
                using var check = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                check.CancelAfter(TimeSpan.FromSeconds(5));
                var status = await worker.SendAsync(new(Guid.NewGuid().ToString("N"), LaserCommandKind.Status), check.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                if (!status.Simulated || status.State != LaserWorkerState.Idle)
                {
                    LaserRunText.Text = "运行状态  结果未知";
                    DeviceStateText.Text = "模拟设备  x86 工作进程未就绪";
                    throw new IOException(status.Message);
                }
                workerConnected = true;
                SimulationSourceText.Text = "设备源  x86 模拟工作进程已连接";
            }

            var cell = new SimulatedCell(run.Settings.Motion, run.Fault, resume?.DeviceState);
            IEngineDevices adapter = worker is null ? cell : new LaserWorkerDevices(cell, worker);
            void PostDevice(Action show) => Post(() =>
            {
                if (_cancellation == cancellation)
                    show();
            });
            var devices = new ObservedSimulationDevices(adapter, state => PostDevice(() => ShowDeviceState(state)),
                (operation, action, reply) => PostDevice(() => ShowLaserCommand(operation, action, reply)), RequestConfirmationAsync);
            ProcessEngine? engine = null;
            engine = new ProcessEngine(run.Job, run.Settings, devices, resume, snapshot => Post(() =>
            {
                if (_engine == engine)
                    ShowCheckpoint(snapshot);
            }), entry => Post(() =>
            {
                if (ReferenceEquals(_run, run))
                    AddLog(entry);
            }));
            _engine = engine;
            if (_pauseRequested)
                engine.RequestPause();
            engineStarted = true;
            NoticeText.Text = "模拟执行中。";
            var result = await Task.Run(() => engine.RunAsync(cancellation.Token));
            // 先显示该次运行最后排入队列的命令和停止反馈，再解锁操作按钮。
            await Dispatcher.InvokeAsync(() => ShowCheckpoint(result), DispatcherPriority.Normal);
            if (result.Status == RunStatus.Completed)
                NoticeText.Text = $"模拟完成，已确认 {result.NextStepIndex} 个工序。";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested && !engineStarted)
        {
            RunStatusText.Text = "启动已取消";
            NoticeText.Text = "模拟工序尚未启动。";
            StopResultText.Text = "停止反馈  启动已取消";
        }
        catch (Exception error) when (error is IOException or EngineConfigurationException or UnauthorizedAccessException or Win32Exception
                                     or ArgumentException or InvalidOperationException)
        {
            RunStatusText.Text = engineStarted ? "结果未知" : "模拟未启动";
            NoticeText.Text = engineStarted ? $"模拟中断，结果待核对。{error.Message}" : $"启动失败。{error.Message}";
            AddLog(new EngineLog(DateTimeOffset.UtcNow, _checkpoint?.RunId ?? "—", _checkpoint?.ActiveOperationId, null,
                engineStarted ? "结果未知" : "启动失败", error.Message));
            if (engineStarted)
                _checkpoint = _checkpoint is { } snapshot ? snapshot with { Status = RunStatus.Unknown } : null;
        }
        finally
        {
            if (workerConnected)
                SimulationSourceText.Text = "设备源  x86 模拟会话已结束";
            _cancellation = null;
            ClearConfirmation();
            UpdateControls();
            if (_closeAfterRun)
                Window.GetWindow(this)?.Close();
        }
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        _pauseRequested = true;
        _engine?.RequestPause();
        RunStatusText.Text = "等待工序边界暂停";
        NoticeText.Text = "已请求暂停，当前工序确认后到达暂停边界。";
        UpdateControls();
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => RequestStop();

    internal bool RequestStopForClose()
    {
        if (_cancellation is null)
            return false;
        _closeAfterRun = true;
        RequestStop();
        return true;
    }

    private void RequestStop()
    {
        if (_cancellation is not { } cancellation || _stopRequested)
            return;
        _stopRequested = true;
        StopResultText.Text = "停止反馈  请求已提交";
        NoticeText.Text = "已请求停止，等待模拟设备反馈。";
        cancellation.Cancel();
        UpdateControls();
    }

    private void ResetRun()
    {
        _engine = null;
        _checkpoint = null;
        _run = null;
        _logs.Clear();
        RunStatusText.Text = "模拟就绪";
        CurrentOperationText.Text = "当前工序 —";
        RunProgress.Maximum = Math.Max(1, _stepCount);
        RunProgress.Value = 0;
        ResetLaserStatus();
    }

    private void ShowCheckpoint(RunCheckpoint checkpoint)
    {
        _checkpoint = checkpoint;
        RunProgress.Value = checkpoint.NextStepIndex;
        RunStatusText.Text = checkpoint.Status switch
        {
            RunStatus.Running when _stopRequested => "等待模拟停止反馈",
            RunStatus.Running when _pauseRequested => "等待工序边界暂停",
            RunStatus.Running => $"模拟运行中  {checkpoint.NextStepIndex}/{_stepCount}",
            RunStatus.Completed => $"模拟完成  {checkpoint.NextStepIndex}/{_stepCount}",
            RunStatus.Paused => $"模拟已暂停  {checkpoint.NextStepIndex}/{_stepCount}",
            RunStatus.Stopped when checkpoint.RequiresReview => "模拟已停止 · 当前工序待核对",
            RunStatus.Stopped => "模拟已停止",
            RunStatus.Unknown => "结果未知 · 待核对",
            RunStatus.Failed => "模拟失败",
            _ => "模拟就绪"
        };
        CurrentOperationText.Text = checkpoint.ActiveOperationId is { } operation
            ? $"当前工序  {_stepNames.GetValueOrDefault(operation)}  {operation} · 已确认 {checkpoint.NextStepIndex}/{_stepCount}"
            : $"已确认工序  {checkpoint.NextStepIndex}/{_stepCount}";
        if (checkpoint.Status is RunStatus.Completed or RunStatus.Paused)
            ShowDeviceState(checkpoint.DeviceState);
        ShowStock(checkpoint.Stocks);
    }

    private void ShowStock(IEnumerable<KeyValuePair<string, StockReading>> stocks) =>
        StockReadings.ItemsSource = stocks.Select(pair =>
            FormattableString.Invariant($"{pair.Key}  {pair.Value.RemainingSheets} 片 · 顶面 Z {pair.Value.TopMachineZMm:G} mm")).ToArray();

    private void AdjustStock_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is not { } engine || _checkpoint is not { Status: RunStatus.Paused, RequiresReview: false } checkpoint)
            return;
        var dialog = new StockReadingWindow(checkpoint.Stocks, engine.UpdateStockReading) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true)
        {
            ShowCheckpoint(engine.Checkpoint);
            NoticeText.Text = "已校正暂停运行的模拟料堆余量。";
        }
    }

    private async Task<bool> RequestConfirmationAsync(string prompt, CancellationToken token)
    {
        var response = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.InvokeAsync(() =>
        {
            _confirmation = response;
            ConfirmPromptText.Text = prompt;
            ConfirmPanel.Visibility = Visibility.Visible;
            ConfirmPanel.BringIntoView();
        });
        try { return await response.Task.WaitAsync(token).ConfigureAwait(false); }
        finally
        {
            Post(() =>
            {
                if (_confirmation == response)
                    ClearConfirmation();
            });
        }
    }

    private void ClearConfirmation()
    {
        _confirmation = null;
        ConfirmPanel.Visibility = Visibility.Collapsed;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => _confirmation?.TrySetResult(true);
    private void Reject_Click(object sender, RoutedEventArgs e) => _confirmation?.TrySetResult(false);

    private void AddLog(EngineLog entry)
    {
        switch (entry.Event)
        {
            case "已暂停":
                NoticeText.Text = "已到达工序边界。可继续模拟或校正料堆余量。";
                break;
            case "请求停止":
            case "工序失败":
            case "结果未知":
                NoticeText.Text = entry.Message;
                ApplyLaserFailure(entry);
                break;
            case "模拟停止反馈":
                StopResultText.Text = "停止反馈  模拟设备已确认";
                break;
            case "激光模拟完成":
                LaserRunText.Text = "运行状态  本工序激光反馈已确认";
                break;
            case "停止结果未知":
                StopResultText.Text = $"停止反馈  结果未知。{entry.Message}";
                break;
        }
        _logs.Add(new LogRow(entry));
        ExportButton.IsEnabled = true;
        if (LogGrid.SelectedItem is null && !_logScrollQueued)
        {
            _logScrollQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                _logScrollQueued = false;
                if (LogGrid.SelectedItem is null && _logs.Count > 0)
                    LogGrid.ScrollIntoView(_logs[^1]);
            });
        }
    }

    private void Post(Action update) => Dispatcher.BeginInvoke(DispatcherPriority.Normal, update);

    private sealed record SimulationRun(JobPackage Job, EngineSettings Settings, string? WorkerPath, SimulationFault Fault);
}
