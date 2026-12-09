using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Processing.Core.Engine;
using Processing.Core.Engine.Simulation;
using Processing.Core.Jobs;

namespace Processing.App.Simulation;

public partial class SimulationSettingsWindow : Window
{
    private readonly JobPackage _job;
    private readonly SimulationSettings _editor;
    private bool _softwarePin20;

    internal SimulationSettingsWindow(JobPackage job, EngineSettings settings, string? workerPath, SimulationFault fault)
    {
        _job = job;
        _editor = new(settings, job);
        _softwarePin20 = settings.Laser.RequirePin20;
        InitializeComponent();
        MotionGrid.ItemsSource = _editor.Motion;
        StockGrid.ItemsSource = _editor.Stocks;
        PenGrid.ItemsSource = _editor.Pens;
        WorkerPathBox.Text = workerPath ?? string.Empty;
        StartModeChoice.SelectedIndex = settings.Laser.StartMode == LaserStartMode.ExternalTrigger ? 1 : 0;
        UpdatePin20();
        FaultChoice.ItemsSource = Options;
        FaultChoice.SelectedValue = fault;
    }

    internal EngineSettings? Settings { get; private set; }
    internal string? WorkerPath { get; private set; }
    internal SimulationFault Fault { get; private set; }

    private void Mode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Pin20Check is null)
            return;
        if (StartModeChoice.SelectedIndex == 1 && e.RemovedItems.Count > 0)
            _softwarePin20 = Pin20Check.IsChecked == true;
        UpdatePin20();
    }

    private void UpdatePin20()
    {
        Pin20Check.IsEnabled = StartModeChoice.SelectedIndex != 1;
        Pin20Check.IsChecked = !Pin20Check.IsEnabled || _softwarePin20;
    }

    private void Worker_Click(object sender, RoutedEventArgs e)
    {
        var input = new OpenFileDialog
        {
            Title = "选择模拟激光工作进程",
            Filter = "激光工作进程|Processing.Devices.Laser.Worker.exe|Windows 程序|*.exe"
        };
        if (input.ShowDialog(this) == true)
            WorkerPathBox.Text = input.FileName;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = ReadSettings();
            var path = WorkerPathBox.Text.Trim();
            WorkerPath = path.Length == 0 ? null : Path.GetFullPath(path);
            if (WorkerPath is { } worker && !File.Exists(worker))
                throw new IOException($"找不到模拟工作进程 {worker}。");
            Settings = settings;
            Fault = (SimulationFault)FaultChoice.SelectedValue;
            DialogResult = true;
        }
        catch (Exception error) when (error is EngineConfigurationException or IOException or ArgumentException or UnauthorizedAccessException)
        {
            SettingsNotice.Text = error.Message;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = ReadSettings();
            var destination = new SaveFileDialog { Title = "另存模拟执行配置", Filter = "执行配置|*.json", FileName = "simulation.json" };
            if (destination.ShowDialog(this) == true)
            {
                settings.Save(destination.FileName);
                SettingsNotice.Text = $"已保存 {destination.FileName}。";
            }
        }
        catch (Exception error) when (error is EngineConfigurationException or IOException or UnauthorizedAccessException)
        {
            SettingsNotice.Text = error.Message;
        }
    }

    private EngineSettings ReadSettings()
    {
        foreach (var table in new[] { MotionGrid, StockGrid, PenGrid })
        {
            table.CommitEdit(DataGridEditingUnit.Cell, exitEditingMode: true);
            table.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);
        }
        var mode = StartModeChoice.SelectedIndex == 1 ? LaserStartMode.ExternalTrigger : LaserStartMode.Software;
        return _editor.Build(_job, mode, Pin20Check.IsChecked == true);
    }

    private sealed record FaultOption(SimulationFault Value, string Label);

    private static readonly FaultOption[] Options =
    [
        new(SimulationFault.None, "无故障"),
        new(SimulationFault.PressUnconfirmed, "压紧未确认"),
        new(SimulationFault.ZAxisFault, "Z 轴故障"),
        new(SimulationFault.SpindleFault, "主轴故障"),
        new(SimulationFault.SpindleNotAtSpeed, "主轴未到速"),
        new(SimulationFault.MachineDisconnected, "LinuxCNC 失联"),
        new(SimulationFault.LaserDisconnected, "激光失联"),
        new(SimulationFault.LaserMissingSdkFeedback, "缺少模拟 SDK 完成反馈"),
        new(SimulationFault.LaserMissingPin20, "缺少 PIN20 完成反馈"),
        new(SimulationFault.LaserStalePin20, "PIN20 来自旧工序"),
        new(SimulationFault.LaserPermitRevoked, "撤销激光许可"),
        new(SimulationFault.DuplicateRequest, "重复请求")
    ];
}
