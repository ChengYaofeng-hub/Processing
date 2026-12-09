using Processing.Core.Engine;
using Processing.Core.Jobs;
using Processing.Devices.Laser.Protocol;

namespace Processing.Devices.Laser.Worker;

internal sealed class SimulatedLaser(int actionMs)
{
    private readonly object _gate = new();
    private readonly HashSet<string> _usedTransactions = new(StringComparer.Ordinal);
    private string? _transaction;
    private LaserWorkerState _state;
    private MarkAction[] _actions = [];
    private int _completed;
    private bool _stopRequested;
    private CancellationTokenSource? _marking;

    public LaserWorkerState State { get { lock (_gate) return _state; } }

    public Task<LaserWorkerReply> ExecuteAsync(LaserWorkerRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.TransactionId) || request.TransactionId.Length > 256)
            return Task.FromResult(Reply(request, LaserWorkerState.Failed, "需要激光事务 ID。"));
        return request.Command switch
        {
            LaserCommandKind.Prepare => Task.FromResult(Prepare(request)),
            LaserCommandKind.Run => RunAsync(request),
            LaserCommandKind.Stop => Task.FromResult(Stop(request)),
            _ => Task.FromResult(Reply(request, LaserWorkerState.Failed, "模拟工作进程不支持此命令。"))
        };
    }

    private LaserWorkerReply Prepare(LaserWorkerRequest request)
    {
        var program = request.Program ?? throw new ArgumentException("准备工序需要激光点或曲线。");
        var actions = LaserGeometry.Plan(program);
        lock (_gate)
        {
            if (_marking is not null || _state == LaserWorkerState.Prepared || !_usedTransactions.Add(request.TransactionId!))
                return Reply(request, LaserWorkerState.Failed, "当前事务已使用或上一个事务仍在进行。");
            _transaction = request.TransactionId;
            _actions = actions;
            _completed = 0;
            _state = LaserWorkerState.Prepared;
            return Reply(request, _state, $"已准备 {_actions.Length} 个模拟标刻动作。");
        }
    }

    private async Task<LaserWorkerReply> RunAsync(LaserWorkerRequest request)
    {
        using var timer = new CancellationTokenSource();
        lock (_gate)
        {
            if (_transaction != request.TransactionId || _state != LaserWorkerState.Prepared)
                return Reply(request, LaserWorkerState.Failed, "事务未就绪或已经启动。");
            var remaining = request.PermitExpiresAt - DateTimeOffset.UtcNow;
            if (remaining is not { } duration || duration <= TimeSpan.Zero || duration > TimeSpan.FromMilliseconds(uint.MaxValue - 1))
                return Reply(request, LaserWorkerState.Failed, "事务缺少当前有效的加工许可。");
            timer.CancelAfter(duration);
            _marking = timer;
            _stopRequested = false;
            _state = LaserWorkerState.Running;
        }

        try
        {
            for (var index = 0; index < _actions.Length; index++)
            {
                // 每次等待代表阻塞的单点或单对象调用，可从另一条管道请求停止。
                timer.Token.ThrowIfCancellationRequested();
                await Task.Delay(actionMs, timer.Token).ConfigureAwait(false);
                lock (_gate)
                {
                    timer.Token.ThrowIfCancellationRequested();
                    _completed++;
                }
            }
            lock (_gate)
            {
                timer.Token.ThrowIfCancellationRequested();
                _state = LaserWorkerState.Completed;
                return Reply(request, _state, "全部模拟标刻动作完成。", _completed);
            }
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                _state = _stopRequested ? LaserWorkerState.Stopped : LaserWorkerState.Unknown;
                return Reply(request, _state, _stopRequested ? "模拟 lmc1_StopMark 已停止后续动作。" : "许可到期，事务结果未知。", _completed);
            }
        }
        finally { lock (_gate) _marking = null; }
    }

    private LaserWorkerReply Stop(LaserWorkerRequest request)
    {
        lock (_gate)
        {
            if (request.TransactionId != _transaction)
            {
                // 防止与停止同时发出的准备请求在停止之后才被接收。
                _usedTransactions.Add(request.TransactionId!);
                return Reply(request, LaserWorkerState.Stopped, "该事务已禁止启动。");
            }
            if (_state == LaserWorkerState.Completed)
                return Reply(request, _state, "收到停止时该事务已完成。", _completed);
            RequestStop();
            return Reply(request, LaserWorkerState.Stopped, "模拟 lmc1_StopMark 路径已接收停止。", _completed);
        }
    }

    public void RequestStop()
    {
        lock (_gate)
        {
            _stopRequested = true;
            _marking?.Cancel();
            if (_state == LaserWorkerState.Prepared)
                _state = LaserWorkerState.Stopped;
        }
    }

    private static LaserWorkerReply Reply(LaserWorkerRequest request, LaserWorkerState state, string detail, int count = 0) =>
        new(request.CommandId, request.TransactionId, state, true, detail, CompletedActions: count);
}

// Name 为空时对应 MarkPoint，带名称时对应无填充曲线和 MarkEntity。
internal sealed record MarkAction(string? Name, IReadOnlyList<Point2> Points, int Pen, PenSettings? Parameters);

internal static class LaserGeometry
{
    public static MarkAction[] Plan(LaserProgram program)
    {
        var paths = program.Paths.Where(path => path.LaserOn).ToArray();
        if (paths.Length == 0 || paths.Any(path => path.Pen is null or { Number: < 0 or > 255 } ||
            path.Points.Count < (program.IndividualPoints ? 1 : 2) ||
            path.Points.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y))))
            throw new ArgumentException("激光工序缺少可用笔号、点或折线。");

        return program.IndividualPoints
            ? paths.SelectMany(path => path.Points.Select(point => new MarkAction(null, [point], path.Pen!.Number, path.Parameters))).ToArray()
            : paths.Select((path, index) => new MarkAction($"scan_{index + 1:D4}", path.Points, path.Pen!.Number, path.Parameters)).ToArray();
    }
}
