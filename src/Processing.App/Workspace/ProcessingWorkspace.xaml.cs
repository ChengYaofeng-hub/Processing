using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Processing.App.Jobs;
using Processing.App.Simulation;
using Processing.Core.Engine;
using Processing.Core.Engine.Simulation;
using Processing.Core.Jobs;

namespace Processing.App.Workspace;

public partial class ProcessingWorkspace : UserControl
{
    private readonly ObservableCollection<LogRow> _logs = [];
    private readonly Dictionary<string, string> _stepNames = new(StringComparer.Ordinal);
    private string? _packagePath;
    private string? _profilePath;
    private string? _settingsPath;
    private JobPackage? _job;
    private EngineSettings? _settings;
    private JobNode? _firstLayer;
    private string? _workerPath;
    private SimulationFault _fault;
    private bool _loading;
    private bool _importsChanged = true;
    private int _stepCount;

    public ProcessingWorkspace()
    {
        InitializeComponent();
        LogGrid.ItemsSource = _logs;
        UpdateControls();
    }

    private void Package_Click(object sender, RoutedEventArgs e)
    {
        if (ChooseFile("选择加工包的 manifest.json", "加工包清单|manifest.json") is { } file)
        {
            _packagePath = Path.GetDirectoryName(file)!;
            SetInputLabel(PackageButton, "加工包", _packagePath);
            MarkInputsChanged();
        }
    }

    private void Profile_Click(object sender, RoutedEventArgs e)
    {
        if (ChooseFile("选择校验配置", "校验配置|*.json") is { } file)
        {
            _profilePath = file;
            SetInputLabel(ProfileButton, "校验", file);
            MarkInputsChanged();
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (ChooseFile("选择执行配置", "执行配置|*.json") is { } file)
        {
            _settingsPath = file;
            SetInputLabel(SettingsButton, "执行", file);
            MarkInputsChanged();
        }
    }

    private string? ChooseFile(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }

    private static void SetInputLabel(Button button, string label, string path)
    {
        var name = Path.GetFileName(path);
        button.Content = $"{label} {(name.Length > 24 ? name[..21] + "…" : name)}";
        button.ToolTip = path;
    }

    private void MarkInputsChanged()
    {
        _importsChanged = true;
        NoticeText.Text = "所选文件已更改，校验并加载后可开始新模拟。";
        UpdateControls();
    }

    private async void Example_Click(object sender, RoutedEventArgs e)
    {
        for (var candidate = new DirectoryInfo(AppContext.BaseDirectory); candidate is not null; candidate = candidate.Parent)
        {
            var folder = Path.Combine(candidate.FullName, "examples", "jobs", "valid-multi-window");
            var profile = Path.Combine(candidate.FullName, "examples", "jobs", "machine-01.json");
            var settings = Path.Combine(candidate.FullName, "examples", "engine", "machine-01.simulation.json");
            if (!File.Exists(Path.Combine(folder, "manifest.json")) || !File.Exists(profile) || !File.Exists(settings))
                continue;
            _packagePath = folder;
            _profilePath = profile;
            _settingsPath = settings;
            SetInputLabel(PackageButton, "加工包", folder);
            SetInputLabel(ProfileButton, "校验", profile);
            SetInputLabel(SettingsButton, "执行", settings);
            await LoadPathsAsync();
            return;
        }
        NoticeText.Text = "找不到随仓库提供的样包。请从文件选择加工包和两份配置。";
    }

    private async void Load_Click(object sender, RoutedEventArgs e) => await LoadPathsAsync();

    private async Task LoadPathsAsync()
    {
        if (_loading || _cancellation is not null || _packagePath is not { } package ||
            _profilePath is not { } profile || _settingsPath is not { } settings)
            return;
        _loading = true;
        _importsChanged = true;
        NoticeText.Text = "正在校验加工包和执行配置。";
        UpdateControls();
        try
        {
            var loaded = await Task.Run(() =>
            {
                var job = JobPackageReader.Load(package, profile);
                var execution = EngineSettings.Load(settings);
                execution.Validate(job);
                return (Job: job, Settings: execution, Nodes: JobNode.FromPackage(job));
            });
            _firstLayer = loaded.Nodes.FirstOrDefault();
            _job = loaded.Job;
            _settings = loaded.Settings;
            _stepNames.Clear();
            foreach (var node in AllNodes(loaded.Nodes))
                if (node.Step is { } step)
                    _stepNames.Add(step.OperationId, node.Title);
            _stepCount = _stepNames.Count;
            _importsChanged = false;
            ResetRun();
            JobTree.ItemsSource = loaded.Nodes;
            DisplayNode(_firstLayer);
            JobTitle.Text = loaded.Job.JobId ?? Path.GetFileName(package);
            NoticeText.Text = $"已校验 {loaded.Job.Layers.Count} 层、{_stepCount} 个工序。机器配置 {loaded.Job.MachineProfileId}。";
            ShowConfiguredSettings();
        }
        catch (Exception error) when (error is JobPackageException or EngineConfigurationException or JsonException
                                     or IOException or UnauthorizedAccessException)
        {
            NoticeText.Text = $"加载失败。{error.Message}";
        }
        finally
        {
            _loading = false;
            UpdateControls();
        }
    }

    private static IEnumerable<JobNode> AllNodes(IEnumerable<JobNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in AllNodes(node.Children))
                yield return child;
        }
    }

    private void EditSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_job is null || _settings is null)
            return;
        var editor = new SimulationSettingsWindow(_job, _settings, _workerPath, _fault) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true)
            return;
        _settings = editor.Settings;
        _workerPath = editor.WorkerPath;
        _fault = editor.Fault;
        NoticeText.Text = "已应用参数，将用于下一次新模拟。";
        if (_checkpoint is null)
            ShowConfiguredSettings();
    }

    private void ShowConfiguredSettings()
    {
        if (_settings is not { } settings)
            return;
        ApplySimulationSource(settings, _workerPath);
        ShowStock(settings.Stocks.Select(pair => KeyValuePair.Create(pair.Key,
            new StockReading(pair.Value.RemainingSheets, pair.Value.TopMachineZMm))));
    }

    private void JobTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (Preview is not null)
            DisplayNode(e.NewValue as JobNode ?? _firstLayer);
    }

    private void DisplayNode(JobNode? node)
    {
        Preview.Display(node);
        PreviewTitle.Text = node is null ? "加工预览" : $"第 {node.Layer.Index} 层预览";
        SelectionDetails.Text = node?.Detail ?? string.Empty;
        SelectionDetails.ToolTip = node?.Detail;
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var destination = new SaveFileDialog
        {
            Title = "导出模拟运行日志", Filter = "运行日志|*.log", AddExtension = true,
            FileName = $"simulation-{_checkpoint?.RunId ?? DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.log"
        };
        if (destination.ShowDialog(Window.GetWindow(this)) != true)
            return;
        try
        {
            File.WriteAllLines(destination.FileName, _logs.Select(row => row.ExportLine), new UTF8Encoding(true));
            NoticeText.Text = $"已导出 {destination.FileName}。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            NoticeText.Text = $"导出失败。{error.Message}";
        }
    }

    private void UpdateControls()
    {
        var running = _cancellation is not null;
        var ready = !_loading && !running && !_importsChanged && _settings is not null;
        var pausedAtBoundary = _checkpoint is { Status: RunStatus.Paused, RequiresReview: false };
        ImportControls.IsEnabled = !_loading && !running;
        LoadButton.IsEnabled = _packagePath is not null && _profilePath is not null && _settingsPath is not null;
        EditSettingsButton.IsEnabled = ready;
        StartButton.IsEnabled = ready;
        PauseButton.IsEnabled = running && !_pauseRequested && !_stopRequested;
        ResumeButton.IsEnabled = ready && pausedAtBoundary;
        StopButton.IsEnabled = running && !_stopRequested;
        AdjustStockButton.Visibility = ready && pausedAtBoundary && _checkpoint!.Stocks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExportButton.IsEnabled = _logs.Count > 0;
    }

    private sealed record LogRow(EngineLog Log)
    {
        public string Time => Log.Time.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        public string Event => Log.Event;
        public string Operation => Log.OperationId ?? "—";
        public string Command => Log.CommandId ?? "—";
        public string Message => Log.Message;
        public string ExportLine => $"{Log.Time:O} [{Event}] {Log.RunId} {Operation} {Command} {Message.ReplaceLineEndings(" ")}";
    }
}
