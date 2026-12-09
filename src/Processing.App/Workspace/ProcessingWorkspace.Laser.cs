using System.IO;
using System.Text.Json;
using System.Windows;
using Processing.Core.Engine;
using Processing.Devices.Laser.Protocol;

namespace Processing.App.Workspace;

public partial class ProcessingWorkspace
{
    private string? _laserTransaction;
    private string? _laserOperation;
    private bool _permitHeld;
    private bool _pin20Required;
    private bool _pin20Observed;

    private void ResetLaserStatus()
    {
        _laserTransaction = null;
        _laserOperation = null;
        _permitHeld = false;
        _pin20Required = false;
        _pin20Observed = false;
        LaserRunText.Text = "运行状态  待机";
        LaserRunText.ToolTip = null;
        PermitText.Text = "工序许可  未申请";
        PermitText.ToolTip = null;
        SdkText.Text = "模拟 SDK 返回  —";
        SdkText.ToolTip = null;
        Pin20Text.Text = "PIN20  —";
        StopResultText.Text = "停止反馈  —";
        DeviceStateText.Text = "模拟设备  —";
    }

    private void ApplySimulationSource(EngineSettings settings, string? workerPath)
    {
        SimulationSourceText.Text = workerPath is null ? "设备源  进程内模拟" : "设备源  x86 模拟工作进程";
        var mode = settings.Laser.StartMode == LaserStartMode.Software ? "软件启动" : "外部触发";
        var required = settings.Laser.RequirePin20 || settings.Laser.StartMode == LaserStartMode.ExternalTrigger;
        LaserModeText.Text = $"启动方式  {mode} · {(required ? "要求 PIN20" : "按工序配置等待 PIN20")}";
    }

    private void ShowLaserCommand(string operation, LaserAction command, DeviceReply? reply)
    {
        var outcome = reply?.Outcome;
        switch (command)
        {
            case PrepareLaser when reply is null:
                _laserTransaction = command.TransactionId;
                _laserOperation = operation;
                _permitHeld = false;
                _pin20Required = false;
                _pin20Observed = false;
                LaserRunText.Text = "运行状态  正在准备工序";
                LaserRunText.ToolTip = null;
                PermitText.Text = "工序许可  未申请";
                PermitText.ToolTip = command.TransactionId;
                SdkText.Text = "模拟 SDK 返回  —";
                SdkText.ToolTip = null;
                Pin20Text.Text = "PIN20  —";
                break;
            case PrepareLaser when outcome == DeviceOutcome.Confirmed:
                LaserRunText.Text = "运行状态  工序已准备";
                break;
            case GrantLaserPermit:
                _permitHeld = outcome == DeviceOutcome.Confirmed;
                PermitText.Text = $"工序许可  {ResultText(outcome, "申请中", "已授权")}";
                break;
            case TriggerLaser when outcome == DeviceOutcome.Confirmed:
                LaserRunText.Text = "运行状态  已发出一次模拟触发";
                break;
            case RunLaser run when reply is null:
                _pin20Required = run.RequirePin20;
                LaserRunText.Text = "运行状态  模拟标刻中";
                SdkText.Text = "模拟 SDK 返回  等待返回";
                Pin20Text.Text = run.RequirePin20 ? "PIN20  等待本工序上升反馈" : "PIN20  本工序无需反馈";
                break;
            case RunLaser when reply is not null:
                var status = ResultText(outcome, "等待返回", "调用完成");
                SdkText.Text = $"模拟 SDK 返回  {status}";
                SdkText.ToolTip = reply.Detail;
                LaserRunText.Text = outcome == DeviceOutcome.Confirmed
                    ? "运行状态  调用完成，等待工序反馈" : $"运行状态  {status}";
                break;
            case ReleaseLaserPermit:
                _permitHeld = false;
                PermitText.Text = $"工序许可  {ResultText(outcome, "释放中", "已释放")}";
                break;
        }
    }

    private void ShowDeviceState(DeviceState state)
    {
        var machine = !state.MachineConnected ? "LinuxCNC 失联"
            : state.ZAxisFault ? "Z 轴故障"
            : !state.AxesStationary ? "轴在移动" : "轴静止";
        var spindle = state.SpindleFault ? "主轴故障" : !state.SpindleRunning ? "主轴停止"
            : state.SpindleAtSpeed ? "主轴已到速" : "主轴未到速";
        DeviceStateText.Text = $"模拟设备  {machine} · {spindle}{(state.LaserConnected ? string.Empty : " · 激光失联")}";
        if (_permitHeld && state.PermittedLaserId != _laserTransaction)
        {
            _permitHeld = false;
            PermitText.Text = "工序许可  已失效";
        }
        if (!_pin20Required || _laserTransaction is null)
            return;
        if (state.Pin20High)
        {
            _pin20Observed |= state.Pin20CompletedId == _laserTransaction;
            Pin20Text.Text = state.Pin20CompletedId == _laserTransaction
                ? "PIN20  已确认本工序反馈" : "PIN20  高电平，事务不匹配";
        }
        else
        {
            Pin20Text.Text = _pin20Observed ? "PIN20  本工序已确认，输入已复位" : "PIN20  等待本工序上升反馈";
        }
    }

    private void ApplyLaserFailure(EngineLog entry)
    {
        if (_laserOperation is null || _laserOperation != entry.OperationId)
            return;
        var status = entry.Event == "工序失败" ? "模拟失败" : "结果未知";
        LaserRunText.Text = $"运行状态  {status}";
        LaserRunText.ToolTip = entry.Message;
        if (SdkText.Text == "模拟 SDK 返回  等待返回")
            SdkText.Text = "模拟 SDK 返回  结果未知";
    }

    private async void FieldReport_Click(object sender, RoutedEventArgs e)
    {
        if (ChooseFile("选择已有的现场只读报告", "SDK 诊断报告|*.json") is not { } path)
            return;
        try
        {
            // 现场栏只读取任务 05 留存的报告，不启动 SDK 工作进程。
            var report = await Task.Run(() =>
            {
                using var stream = File.OpenRead(path);
                return JsonSerializer.Deserialize<LaserWorkerReply>(stream, LaserWire.Json);
            });
            if (report is not { Simulated: false, State: LaserWorkerState.Completed, Report:
                { Mode: LaserWorkerMode.SdkReadOnly, Complete: true, Pen: { Number: >= 0 and <= 255 } pen, InputWord: >= 0 and <= 65535 and { } input } })
                throw new InvalidDataException("需要完成的现场只读报告。");
            FieldReadbackText.Text = FormattableString.Invariant($"""
                报告只读 · 笔 {pen.Number} · {pen.Repeat} 次
                功率 {pen.PowerPercent:G}% · 速度 {pen.SpeedMmPerSecond:G} mm/s
                频率 {pen.FrequencyHz} Hz · 点时间 {pen.PointTimeMs:G} ms
                输入字 0x{input:X4}
                """);
            FieldReadbackText.ToolTip = $"{path}\n命令 {report.CommandId}";
            NoticeText.Text = "已显示已有现场报告。";
        }
        catch (Exception error) when (error is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            NoticeText.Text = $"读取现场报告失败。{error.Message}";
        }
    }

    private static string ResultText(DeviceOutcome? outcome, string pending, string confirmed) => outcome switch
    {
        DeviceOutcome.Confirmed => confirmed,
        DeviceOutcome.Stopped => "已停止",
        DeviceOutcome.Failed => "失败",
        DeviceOutcome.Unknown => "结果未知",
        _ => pending
    };
}
