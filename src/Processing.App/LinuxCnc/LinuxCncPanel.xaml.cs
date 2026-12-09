using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Processing.Devices.LinuxCnc;
using Processing.Devices.LinuxCnc.Protocol;

namespace Processing.App.LinuxCnc;

public partial class LinuxCncPanel : UserControl
{
    private readonly ObservableCollection<SignalRow> _rows = [];
    private readonly DispatcherTimer _poll = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private LinuxCncClient? _client;
    private LinuxCncStatus? _status;
    private (string ServiceId, string CommandId)? _lastCommand;
    private bool _busy;

    public LinuxCncPanel()
    {
        InitializeComponent();
        SignalsTable.ItemsSource = _rows;
        _poll.Tick += async (_, _) => await RefreshAsync();
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (_client is not null)
        {
            Disconnect();
            return;
        }

        try
        {
            _client = new LinuxCncClient(new Uri(AddressBox.Text.Trim(), UriKind.Absolute));
        }
        catch (Exception error) when (error is UriFormatException or ArgumentException)
        {
            CommandText.Text = "请输入回环服务地址，例如 http://127.0.0.1:8765/。";
            return;
        }
        _lastCommand = null;
        _rows.Clear();
        CommandText.Text = "正在读取状态。";
        _poll.Start();
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_client is not { } client || _busy)
            return;
        await WhileBusyAsync(async () =>
        {
            var snapshot = await client.GetStatusAsync();
            if (_client == client)
                ApplySnapshot(snapshot);
        });
    }

    private async void Jog_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string direction } || _status?.Capabilities.JogIncrement != true)
            return;
        if (!TryNumber(JogDistance.Text, out var distance) || distance <= 0 ||
            !TryNumber(JogVelocity.Text, out var speed) || speed <= 0)
        {
            CommandText.Text = "请为步距和速度填写正数。";
            return;
        }
        await ExecuteAsync(LinuxCncCommand.JogIncrement(direction[..1], direction[1] == '-' ? -distance : distance, speed));
    }

    private async void Feed_Click(object sender, RoutedEventArgs e)
    {
        if (_status?.Capabilities.FeedOverride != true)
            return;
        if (!TryNumber(FeedOverride.Text, out var percent) || percent < 0)
        {
            CommandText.Text = "请填写有效的进给倍率百分比。";
            return;
        }
        await ExecuteAsync(LinuxCncCommand.SetFeedOverride(percent));
    }

    private async void Stop_Click(object sender, RoutedEventArgs e) => await ExecuteAsync(LinuxCncCommand.Stop());

    private async void Query_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _client is not { } client || _lastCommand is not { } previous)
            return;
        await WhileBusyAsync(async () =>
        {
            var result = await client.GetCommandAsync(previous.ServiceId, previous.CommandId);
            CommandText.Text = FormatCommand(result);
        }, "查询未完成");
    }

    private async Task ExecuteAsync(LinuxCncCommand command)
    {
        if (_busy || _client is not { } client || _status is not { Mode: "mock" } snapshot ||
            !snapshot.Machine.Connected || !snapshot.Capabilities.Command)
            return;

        _lastCommand = (snapshot.ServiceId, command.CommandId);
        await WhileBusyAsync(async () =>
        {
            var result = await client.SendAsync(snapshot.ServiceId, command);
            CommandText.Text = FormatCommand(result);
        }, "命令结果待核对");
        await RefreshAsync();
    }

    private async Task WhileBusyAsync(Func<Task> work, string? errorPrefix = null)
    {
        _busy = true;
        UpdateControls();
        try
        {
            await work();
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or
                                     LinuxCncProtocolException or JsonException or ObjectDisposedException)
        {
            if (_client is not null)
            {
                // 连接异常时将坐标和信号设为未知，界面停止接受新动作。
                if (error is not LinuxCncProtocolException { Code: "not_found" })
                    MarkDisconnected("服务状态暂不可用");
                if (errorPrefix is not null)
                    CommandText.Text = $"{errorPrefix}。{error.Message}";
                else
                    ConnectionText.Text = $"服务状态暂不可用。{error.Message}";
            }
        }
        finally
        {
            _busy = false;
            UpdateControls();
        }
    }

    private void ApplySnapshot(LinuxCncStatus snapshot)
    {
        _status = snapshot;
        var machine = snapshot.Machine;
        var profile = snapshot.Mode == "mock" ? "模拟" : "现场只读";
        ConnectionText.Text = machine.Connected ? $"{profile}已连接" : $"{profile}服务在线，控制器未连接";
        var position = machine.PositionMm;
        PositionText.Text = $"X {FormatNumber(position?.X)}   Y {FormatNumber(position?.Y)}   Z {FormatNumber(position?.Z)}";
        if (machine.Connected)
        {
            var mode = machine.Mode switch { "manual" => "手动", "auto" => "自动", "mdi" => "MDI", _ => "未知" };
            var joints = machine.HomedJoints;
            var homed = joints is null ? "—" : $"{joints.Count(value => value)}/{joints.Count}";
            MachineText.Text = $"{mode}  ·  使能 {Flag(machine.Enabled)}  ·  急停 {Flag(machine.Estop)}  ·  回零关节 {homed}";
        }
        else
        {
            MachineText.Text = machine.Detail ?? "控制器状态未知。";
        }
        FeedText.Text = machine.FeedOverridePercent is { } percent ? $"当前进给倍率 {FormatNumber(percent)}%" : "当前进给倍率 —";
        UpdateRows(snapshot.Signals);
    }

    private void UpdateRows(IReadOnlyList<CncSignal> signals)
    {
        for (var index = 0; index < signals.Count; index++)
        {
            var row = SignalRow.FromSignal(signals[index]);
            if (index == _rows.Count)
                _rows.Add(row);
            else if (_rows[index] != row)
                _rows[index] = row;
        }
        while (_rows.Count > signals.Count)
            _rows.RemoveAt(_rows.Count - 1);
    }

    private void UpdateControls()
    {
        var ready = !_busy && _status is { Mode: "mock", Machine.Connected: true };
        var manual = ready && _status is { Laser: null };
        JogControls.IsEnabled = manual && _status?.Capabilities.JogIncrement == true;
        FeedControls.IsEnabled = manual && _status?.Capabilities.FeedOverride == true;
        StopButton.IsEnabled = ready && _status?.Capabilities.Command == true;
        QueryButton.IsEnabled = !_busy && _client is not null && _lastCommand is not null;
        ConnectButton.IsEnabled = !_busy;
        ConnectButton.Content = _client is null ? "连接" : "断开";
        AddressBox.IsEnabled = _client is null;
    }

    private void MarkDisconnected(string message)
    {
        _status = null;
        ConnectionText.Text = message;
        PositionText.Text = "X —   Y —   Z —";
        FeedText.Text = "当前进给倍率 —";
        MachineText.Text = "控制器状态 —";
        for (var index = 0; index < _rows.Count; index++)
            if (_rows[index].Value != "—" || _rows[index].Quality != "未连接")
                _rows[index] = _rows[index] with { Value = "—", Quality = "未连接" };
    }

    internal void Disconnect()
    {
        _poll.Stop();
        _client?.Dispose();
        _client = null;
        MarkDisconnected("未连接");
        UpdateControls();
    }

    private static string FormatCommand(CncCommandResult result) =>
        $"{result.Message} 命令 {result.CommandId}{(result.Duplicate ? "（原结果）" : "")}";

    private static string Flag(bool? value) => value is true ? "是" : value is false ? "否" : "—";

    private static string FormatNumber(double? value) => value?.ToString("0.###", CultureInfo.InvariantCulture) ?? "—";

    private static bool TryNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private sealed record SignalRow(string Terminal, string Direction, string Label, string Value, string Quality, string Pin)
    {
        public static SignalRow FromSignal(CncSignal signal)
        {
            var value = signal.Value?.ValueKind switch
            {
                JsonValueKind.True => "有效",
                JsonValueKind.False => "无效",
                JsonValueKind.Number when signal.Value.Value.TryGetDouble(out var number) => FormatNumber(number),
                _ => "—"
            };
            var source = signal.Quality switch
            {
                "simulated" => "模拟", "observed" => "现场读取", "unavailable" => "读取失败", _ => "未映射"
            };
            return new(signal.Terminal, signal.Direction == "input" ? "输入" : "输出", signal.Label, value, source, signal.HalPin ?? "—");
        }
    }
}
