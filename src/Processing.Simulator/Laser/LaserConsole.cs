using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Processing.Core.Engine;
using Processing.Devices.Laser;
using Processing.Devices.Laser.Protocol;

namespace Processing.Simulator.Laser;

internal static class LaserConsole
{
    private static readonly JsonSerializerOptions Output = new(LaserWire.Json) { WriteIndented = true };

    public static async Task<int> DiagnoseAsync(string[] args)
    {
        try
        {
            if (args.Length < 2 || args[0] is not ("sdk-test" or "sdk-read-only"))
                throw new ArgumentException("用法：laser-diagnose <sdk-test|sdk-read-only> <工作进程.exe> [--template <模板.ezd>] [--pen <笔号>] [--confirm-hardware-inhibited]");
            var mode = args[0] == "sdk-test" ? LaserWorkerMode.SdkTest : LaserWorkerMode.SdkReadOnly;
            var hardwareInhibited = false;
            string? template = null;
            var pen = 0;
            for (var index = 2; index < args.Length; index++)
            {
                switch (args[index])
                {
                    case "--confirm-hardware-inhibited":
                        hardwareInhibited = true;
                        break;
                    case "--template" when index + 1 < args.Length:
                        template = Path.GetFullPath(args[++index]);
                        break;
                    case "--pen" when index + 1 < args.Length &&
                        int.TryParse(args[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out pen) && pen is >= 0 and <= 255:
                        index++;
                        break;
                    default:
                        throw new ArgumentException($"无效的诊断选项 {args[index]}。");
                }
            }
            if (mode == LaserWorkerMode.SdkReadOnly && (!hardwareInhibited || template is not null))
                throw new ArgumentException("现场只读诊断需要 --confirm-hardware-inhibited，且无需传入模板。");

            await using var worker = LaserWorkerClient.Launch(args[1], mode, hardwareInhibited);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var reply = await worker.SendAsync(new(Guid.NewGuid().ToString("N"), LaserCommandKind.Diagnose,
                TemplatePath: template, PenNumber: pen), deadline.Token);
            Console.WriteLine(JsonSerializer.Serialize(reply, Output));
            return reply.State == LaserWorkerState.Completed ? 0 : 1;
        }
        catch (Exception error) when (error is IOException or ArgumentException or Win32Exception or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
    }

    public static async Task<int> CheckWorkerAsync(string[] args)
    {
        try
        {
            if (args is not [var path])
                throw new ArgumentException("用法：laser-worker-check <工作进程.exe>");
            await using var worker = LaserWorkerClient.Launch(path, LaserWorkerMode.Simulation, simulatedActionMs: 200);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = deadline.Token;
            var tack = new LaserProgram([new(true, new("tack", 1), null, [new(-1, 0), new(2, 0), new(0, 1)])],
                IndividualPoints: true);
            var scan = new LaserProgram(
            [
                new(true, new("scan", 2), null, [new(0, 0), new(1, 1), new(2, 1)]),
                new(false, null, null, [new(2, 1), new(5, 2)]),
                new(true, new("scan", 3), null, [new(5, 2), new(5, 3)])
            ]);

            var prepare = new LaserWorkerRequest("prepare-tack", LaserCommandKind.Prepare, "tack", tack);
            Verify(await worker.SendAsync(prepare, token), LaserWorkerState.Prepared);
            if (!Verify(await worker.SendAsync(prepare, token), LaserWorkerState.Prepared).Duplicate)
                throw new InvalidOperationException("重复请求未返回已登记结果。");
            Verify(await worker.SendAsync(prepare with { Program = scan }, token), LaserWorkerState.Failed);
            var tackRun = new LaserWorkerRequest("run-tack", LaserCommandKind.Run, "tack",
                PermitExpiresAt: DateTimeOffset.UtcNow.AddSeconds(5));
            var tackResult = Verify(await worker.SendAsync(tackRun, token), LaserWorkerState.Completed);
            var duplicate = Verify(await worker.SendAsync(tackRun, token), LaserWorkerState.Completed);
            if (!duplicate.Duplicate || tackResult.CompletedActions != 3 || duplicate.CompletedActions != 3)
                throw new InvalidOperationException("点阵完成数或同命令重放结果不一致。");

            Verify(await worker.SendAsync(new("prepare-scan", LaserCommandKind.Prepare, "scan", scan), token), LaserWorkerState.Prepared);
            Verify(await worker.SendAsync(new("run-scan", LaserCommandKind.Run, "scan",
                PermitExpiresAt: DateTimeOffset.UtcNow.AddSeconds(5)), token), LaserWorkerState.Completed, 2);

            Verify(await worker.SendAsync(new("prepare-stop", LaserCommandKind.Prepare, "stop", tack), token), LaserWorkerState.Prepared);
            var inFlight = worker.SendAsync(new("run-stop", LaserCommandKind.Run, "stop",
                PermitExpiresAt: DateTimeOffset.UtcNow.AddSeconds(5)), token);
            await WaitForRunningAsync(worker, token);
            Verify(await worker.SendAsync(new("stop", LaserCommandKind.Stop, "stop"), token), LaserWorkerState.Stopped);
            if (Verify(await inFlight, LaserWorkerState.Stopped).CompletedActions >= 3)
                throw new InvalidOperationException("停止后仍完成了剩余点。");

            Verify(await worker.SendAsync(new("prepare-expire", LaserCommandKind.Prepare, "expire", tack), token), LaserWorkerState.Prepared);
            Verify(await worker.SendAsync(new("run-expire", LaserCommandKind.Run, "expire",
                PermitExpiresAt: DateTimeOffset.UtcNow.AddMilliseconds(350)), token), LaserWorkerState.Unknown);

            Verify(await worker.SendAsync(new("prepare-disconnect", LaserCommandKind.Prepare, "disconnect", tack), token),
                LaserWorkerState.Prepared);
            var interrupted = worker.SendAsync(new("run-disconnect", LaserCommandKind.Run, "disconnect",
                PermitExpiresAt: DateTimeOffset.UtcNow.AddSeconds(5)), token);
            await WaitForRunningAsync(worker, token);
            // 只结束本次命令所启动的模拟子进程，复现激光工作进程意外退出。
            using var child = Process.GetProcessById(worker.ProcessId);
            child.Kill();
            await child.WaitForExitAsync(token);
            Verify(await interrupted, LaserWorkerState.Unknown);
            return 0;
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException or Win32Exception
                                     or UnauthorizedAccessException or OperationCanceledException)
        {
            Console.Error.WriteLine($"模拟工作进程自检失败。{error.Message}");
            return 1;
        }
    }

    private static LaserWorkerReply Verify(LaserWorkerReply reply, LaserWorkerState expected, int? actions = null)
    {
        Console.WriteLine(JsonSerializer.Serialize(reply, LaserWire.Json));
        if (reply.State != expected || actions is { } count && reply.CompletedActions != count)
            throw new InvalidOperationException($"命令 {reply.CommandId} 状态或完成数与预期不一致。");
        return reply;
    }

    private static async Task WaitForRunningAsync(LaserWorkerClient worker, CancellationToken token)
    {
        while (true)
        {
            var reply = await worker.SendAsync(new(Guid.NewGuid().ToString("N"), LaserCommandKind.Status), token);
            if (reply.State == LaserWorkerState.Running)
                return;
            if (reply.State != LaserWorkerState.Prepared)
                throw new InvalidOperationException($"等待阻塞调用时收到状态 {reply.State}。");
            await Task.Delay(10, token);
        }
    }
}
