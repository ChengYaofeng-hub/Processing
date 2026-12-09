using System.Text;
using Processing.Core.Jobs;
using Processing.Simulator.Engine;
using Processing.Simulator.Laser;
using Processing.Simulator.LinuxCnc;

Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

if (args.Length == 0)
{
    Console.WriteLine("Processing 第一阶段控制台。");
    Console.WriteLine("可用命令：validate-job、simulate-job、laser-diagnose、laser-worker-check、cnc-snapshot。");
    return 0;
}

if (args[0] == "simulate-job")
    return await SimulationConsole.RunAsync(args[1..]);
if (args[0] == "laser-diagnose")
    return await LaserConsole.DiagnoseAsync(args[1..]);
if (args[0] == "laser-worker-check")
    return await LaserConsole.CheckWorkerAsync(args[1..]);
if (args[0] == "cnc-snapshot")
    return await ReadOnlyConsole.RunAsync(args[1..]);

if (args is not ["validate-job", var packageDirectory, var profileFile] ||
    string.IsNullOrWhiteSpace(packageDirectory) || string.IsNullOrWhiteSpace(profileFile))
{
    Console.Error.WriteLine("可用命令：validate-job、simulate-job、laser-diagnose、laser-worker-check、cnc-snapshot。");
    return 2;
}

// 任务 02 的校验入口读取包并显示展开后的顺序。
try
{
    var job = JobPackageReader.Load(packageDirectory, profileFile);
    Console.WriteLine($"加工包校验通过，共 {job.Layers.Count} 层，格式 {job.FormatVersion}。");
    foreach (var layer in job.Layers)
    {
        Console.WriteLine($"第 {layer.Index} 层（{layer.Steps.Count} 个步骤）");
        foreach (var step in layer.Steps)
            Console.WriteLine($"  {step.OperationId}");
    }
    return 0;
}
catch (JobPackageException error)
{
    Console.Error.WriteLine($"加工包校验失败。{error.Message}");
    return 1;
}
