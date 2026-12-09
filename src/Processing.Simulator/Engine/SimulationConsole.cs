using System.Globalization;
using System.ComponentModel;
using Processing.Devices.Laser;
using Processing.Devices.Laser.Protocol;
using System.Text.Json;
using Processing.Core.Engine;
using Processing.Core.Engine.Simulation;
using Processing.Core.Jobs;

namespace Processing.Simulator.Engine;

internal static class SimulationConsole
{
    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            var options = ReadOptions(args);
            var job = JobPackageReader.Load(args[0], args[1]);
            var settings = EngineSettings.Load(args[2]);
            using var store = options.Checkpoint is { } path ? new CheckpointStore(path) : null;
            var previous = store?.Load();
            if (options.Resume && previous is null)
                throw new EngineConfigurationException("恢复需要现有运行记录。");
            if (!options.Resume && previous is not null)
                throw new EngineConfigurationException("运行记录已存在。恢复时请指定 --resume，新运行请选择新路径。");
            if (settings.Motion is null)
                throw new EngineConfigurationException("执行配置缺少运动参数。");

            using var logFile = options.Log is { } logPath
                ? new StreamWriter(new FileStream(logPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true }
                : null;
            using var stop = new CancellationTokenSource();
            var cell = new SimulatedCell(settings.Motion, options.Fault, previous?.DeviceState);
            await using var laser = options.LaserWorker is { } workerPath
                ? LaserWorkerClient.Launch(workerPath, LaserWorkerMode.Simulation)
                : null;
            IEngineDevices devices = laser is null ? cell : new LaserWorkerDevices(cell, laser);
            ProcessEngine? engine = null;
            engine = new ProcessEngine(job, settings, devices, previous, store is null ? null : store.Save, entry =>
            {
                var time = entry.Time.ToString("O", CultureInfo.InvariantCulture);
                var line = $"{time} [{entry.Event}] {entry.RunId} {entry.OperationId} {entry.CommandId} {entry.Message}";
                Console.WriteLine(line);
                logFile?.WriteLine(line);
                if (options.PauseAfter is not null && entry.Event == "模拟工序完成" && options.PauseAfter == entry.OperationId)
                    engine!.RequestPause();
                if (options.StopAt is not null && entry.Event == "模拟命令提交" && options.StopAt == entry.OperationId)
                    stop.Cancel();
            });

            ConsoleCancelEventHandler handler = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                stop.Cancel();
            };
            Console.CancelKeyPress += handler;
            RunCheckpoint result;
            try
            {
                result = await engine.RunAsync(stop.Token);
            }
            finally
            {
                Console.CancelKeyPress -= handler;
            }

            Console.WriteLine($"运行状态 {StatusText(result.Status)}，已确认 {result.NextStepIndex} 个工序。");
            foreach (var (id, stock) in result.Stocks)
                Console.WriteLine(FormattableString.Invariant($"料堆 {id} 剩余 {stock.RemainingSheets} 片，顶面 Z={stock.TopMachineZMm:G} mm。"));
            return result.Status is RunStatus.Completed or RunStatus.Paused ? 0 : 1;
        }
        catch (JobPackageException error)
        {
            Console.Error.WriteLine($"加工包校验失败。{error.Message}");
            return 1;
        }
        catch (Exception error) when (error is EngineConfigurationException or JsonException or IOException or UnauthorizedAccessException or Win32Exception)
        {
            Console.Error.WriteLine($"模拟入口失败。{error.Message}");
            return 2;
        }
    }

    private static SimulationOptions ReadOptions(string[] args)
    {
        if (args.Length < 3 || args.Take(3).Any(string.IsNullOrWhiteSpace))
            throw new EngineConfigurationException("用法：simulate-job <加工包目录> <校验配置文件> <执行配置文件> [选项]");

        var options = new SimulationOptions();
        for (var index = 3; index < args.Length; index++)
        {
            var option = args[index];
            if (option == "--resume")
            {
                options = options with { Resume = true };
                continue;
            }
            if (++index == args.Length || args[index].StartsWith("--", StringComparison.Ordinal))
                throw new EngineConfigurationException($"选项 {option} 缺少值。");

            var value = args[index];
            options = option switch
            {
                "--checkpoint" => options with { Checkpoint = value },
                "--log" => options with { Log = value },
                "--fault" when Enum.TryParse<SimulationFault>(value, ignoreCase: true, out var fault) && Enum.IsDefined(fault) =>
                    options with { Fault = fault },
                "--fault" => throw new EngineConfigurationException($"未知模拟故障 {value}。"),
                "--pause-after" => options with { PauseAfter = value },
                "--stop-at" => options with { StopAt = value },
                "--laser-worker" => options with { LaserWorker = value },
                _ => throw new EngineConfigurationException($"未知选项 {option}。")
            };
        }
        return options;
    }

    private static string StatusText(RunStatus status) => status switch
    {
        RunStatus.Completed => "模拟完成",
        RunStatus.Paused => "已暂停",
        RunStatus.Stopped => "已停止",
        RunStatus.Failed => "失败",
        RunStatus.Unknown => "结果未知",
        _ => "待核对"
    };

    private sealed record SimulationOptions(string? Checkpoint = null, string? Log = null, bool Resume = false,
        SimulationFault Fault = SimulationFault.None, string? PauseAfter = null, string? StopAt = null, string? LaserWorker = null);
}
