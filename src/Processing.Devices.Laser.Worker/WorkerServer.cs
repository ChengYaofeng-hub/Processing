using System.IO.Pipes;
using System.Text.Json;
using Processing.Devices.Laser.Protocol;

namespace Processing.Devices.Laser.Worker;

internal sealed class WorkerServer(string pipeName, LaserWorkerMode mode, int simulatedActionMs) : IDisposable
{
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SimulatedLaser _simulation = new(simulatedActionMs);
    private readonly SemaphoreSlim _nativeSession = new(1, 1);
    private readonly object _gate = new();
    private readonly Dictionary<string, (string Payload, Task<LaserWorkerReply> Result)> _commands = new(StringComparer.Ordinal);

    public async Task ListenAsync()
    {
        var handlers = new List<Task>();
        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { await pipe.WaitForConnectionAsync(_shutdown.Token).ConfigureAwait(false); }
                catch { pipe.Dispose(); throw; }

                handlers.RemoveAll(task => task.IsCompletedSuccessfully);
                handlers.Add(HandleAsync(pipe));
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        finally
        {
            RequestShutdown();
            await Task.WhenAll(handlers).ConfigureAwait(false);
        }
    }

    public void RequestShutdown()
    {
        _simulation.RequestStop();
        _shutdown.Cancel();
    }

    private async Task HandleAsync(NamedPipeServerStream pipe)
    {
        await using (pipe)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(5));
                var request = await LaserWire.ReadAsync<LaserWorkerRequest>(pipe, deadline.Token).ConfigureAwait(false);
                var result = await ExecuteAsync(request).ConfigureAwait(false);
                using var outputDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await LaserWire.WriteAsync(pipe, result, outputDeadline.Token).ConfigureAwait(false);
                if (request.Command == LaserCommandKind.Shutdown)
                    RequestShutdown();
            }
            catch (Exception error) when (error is IOException or InvalidDataException or JsonException or OperationCanceledException)
            {
                // 客户端离线时保留已登记的执行结果，原 ID 可在同一进程内查询。
            }
        }
    }

    private async Task<LaserWorkerReply> ExecuteAsync(LaserWorkerRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.CommandId) || request.CommandId.Length > 256 || !Enum.IsDefined(request.Command))
            return Reply(request, LaserWorkerState.Failed, "命令 ID 或类型无效。");
        if (request.Command is LaserCommandKind.Status or LaserCommandKind.Shutdown)
            return request.Command == LaserCommandKind.Status
                ? Reply(request, mode == LaserWorkerMode.Simulation ? _simulation.State : LaserWorkerState.Idle,
                    $"{mode}，Windows x86 工作进程。")
                : Reply(request, LaserWorkerState.Stopped, "退出请求已接收。");
        if (_shutdown.IsCancellationRequested)
            return Reply(request, LaserWorkerState.Stopped, "工作进程正在关闭。");

        var payload = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(request, LaserWire.Json)));
        Task<LaserWorkerReply> result;
        bool duplicate;
        lock (_gate)
        {
            duplicate = _commands.TryGetValue(request.CommandId, out var original);
            if (duplicate)
            {
                if (original.Payload != payload)
                    return Reply(request, LaserWorkerState.Failed, "同一命令 ID 已用于不同载荷。");
                result = original.Result;
            }
            else
            {
                // 工作线程处理可能阻塞的调用，新的管道连接仍可处理停止。
                result = Task.Run(() => DispatchAsync(request));
                _commands.Add(request.CommandId, (payload, result));
            }
        }
        var response = await result.ConfigureAwait(false);
        return duplicate ? response with { Duplicate = true } : response;
    }

    private async Task<LaserWorkerReply> DispatchAsync(LaserWorkerRequest request)
    {
        try
        {
            if (mode == LaserWorkerMode.Simulation)
                return await _simulation.ExecuteAsync(request).ConfigureAwait(false);
            if (request.Command != LaserCommandKind.Diagnose)
                return Reply(request, LaserWorkerState.Failed, "当前工作进程提供 SDK 诊断。");

            await _nativeSession.WaitAsync(_shutdown.Token).ConfigureAwait(false);
            try
            {
                var report = Native.SdkDiagnostic.Execute(mode, request);
                return Reply(request, report.Complete ? LaserWorkerState.Completed : LaserWorkerState.Failed,
                    report.Problem ?? "SDK 诊断完成。") with { Report = report };
            }
            finally { _nativeSession.Release(); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
                                     or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            return Reply(request, LaserWorkerState.Failed, error.Message);
        }
    }

    private LaserWorkerReply Reply(LaserWorkerRequest request, LaserWorkerState state, string message) =>
        new(request.CommandId, request.TransactionId, state, mode == LaserWorkerMode.Simulation, message);

    public void Dispose()
    {
        _nativeSession.Dispose();
        _shutdown.Dispose();
    }
}
