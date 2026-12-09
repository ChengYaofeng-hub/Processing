using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using Processing.Devices.Laser.Protocol;

namespace Processing.Devices.Laser;

public sealed class LaserWorkerClient : IAsyncDisposable
{
    private readonly Process _process;
    private readonly string _pipeName;

    private LaserWorkerClient(Process process, string pipeName, LaserWorkerMode mode)
    {
        _process = process;
        _pipeName = pipeName;
        Mode = mode;
    }

    public bool HasExited => _process.HasExited;
    public int ProcessId => _process.Id;
    public LaserWorkerMode Mode { get; }

    public static LaserWorkerClient Launch(string workerExe, LaserWorkerMode mode,
        bool hardwareInhibited = false, int simulatedActionMs = 30)
    {
        var path = Path.GetFullPath(workerExe);
        var pipe = "Processing.Ezcad2." + Guid.NewGuid().ToString("N");
        var info = new ProcessStartInfo(path)
        {
            WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = false, CreateNoWindow = true
        };
        info.ArgumentList.Add(pipe);
        info.ArgumentList.Add(mode.ToString());
        info.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        info.ArgumentList.Add(simulatedActionMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (hardwareInhibited)
            info.ArgumentList.Add("--confirm-hardware-inhibited");
        return new(Process.Start(info) ?? throw new IOException("无法启动 x86 激光工作进程。"), pipe, mode);
    }

    public async Task<LaserWorkerReply> SendAsync(LaserWorkerRequest request, CancellationToken cancellationToken = default)
    {
        using var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            if (_process.HasExited)
                return Unknown(request, $"激光工作进程已退出，退出码 {_process.ExitCode}。");
            using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            connect.CancelAfter(TimeSpan.FromSeconds(3));
            await pipe.ConnectAsync(connect.Token).ConfigureAwait(false);
            await LaserWire.WriteAsync(pipe, request, cancellationToken).ConfigureAwait(false);
            var reply = await LaserWire.ReadAsync<LaserWorkerReply>(pipe, cancellationToken).ConfigureAwait(false);
            if (reply.CommandId != request.CommandId || reply.TransactionId != request.TransactionId)
                return Unknown(request, "工作进程回应的命令或事务 ID 与请求不符。");
            return reply;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException or JsonException)
        {
            // 保留同一命令 ID。取消通信不能判定工作进程是否执行过动作。
            return Unknown(request, $"未能确认激光工作进程的结果。{error.Message}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_process.HasExited)
                return;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await SendAsync(new(Guid.NewGuid().ToString("N"), LaserCommandKind.Shutdown), deadline.Token).ConfigureAwait(false);
            try { await _process.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (Mode is LaserWorkerMode.Simulation or LaserWorkerMode.SdkTest)
            {
                // 测试模式和模拟进程没有实卡会话。超时后回收本客户端启动的子进程。
                try { _process.Kill(); }
                catch (InvalidOperationException) when (_process.HasExited) { }
                using var exitDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { await _process.WaitForExitAsync(exitDeadline.Token).ConfigureAwait(false); }
                catch (OperationCanceledException error) { throw new IOException("未能确认离线激光工作进程退出。", error); }
            }
            catch (OperationCanceledException)
            {
                // 现场只读调用可能正在原生代码中。工作进程在调用退出后自行释放实卡会话。
            }
        }
        finally
        {
            _process.Dispose();
        }
    }

    private LaserWorkerReply Unknown(LaserWorkerRequest request, string message) =>
        new(request.CommandId, request.TransactionId, LaserWorkerState.Unknown, Mode == LaserWorkerMode.Simulation, message);
}
