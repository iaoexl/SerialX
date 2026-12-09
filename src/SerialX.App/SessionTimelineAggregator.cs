using System.Threading.Channels;
using SerialX.Core;

namespace SerialX.App;

/// <summary>
/// 把多个 Session 的帧汇聚成单一有界显示流。只依赖 Core 的 <see cref="Session"/> / <see cref="Frame"/>，
/// 不引用任何具体 Transport。每个 Session 的订阅在 <see cref="Unregister"/> 或 <see cref="DisposeAsync"/> 时释放。
/// 汇聚通道本身是 UI 数据路径上的丢弃点，<see cref="DroppedCount"/> 精确统计被 DropOldest 丢弃的帧。
/// </summary>
public sealed class SessionTimelineAggregator : IAsyncDisposable
{
    private readonly Channel<Frame> _channel;
    private readonly Dictionary<Session, IDisposable> _subscriptions = new();
    private readonly object _gate = new();
    private readonly object _pushGate = new();
    private readonly int _capacity;
    private long _droppedCount;
    private bool _disposed;

    public SessionTimelineAggregator(int capacity = 100_000)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        _channel = Channel.CreateBounded<Frame>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
    }

    public ChannelReader<Frame> Reader => _channel.Reader;

    /// <summary>汇聚通道因满而丢弃的帧数（单调累计，线程安全）。</summary>
    public long DroppedCount => Interlocked.Read(ref _droppedCount);

    public int RegisteredCount
    {
        get
        {
            lock (_gate)
            {
                return _subscriptions.Count;
            }
        }
    }

    public void Register(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_subscriptions.ContainsKey(session))
            {
                return;
            }

            _subscriptions[session] = session.OnFrame(Push);
        }
    }

    public void Unregister(Session session)
    {
        IDisposable? subscription;
        lock (_gate)
        {
            if (!_subscriptions.Remove(session, out subscription))
            {
                return;
            }
        }

        subscription.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        IDisposable[] subscriptions;
        lock (_gate)
        {
            if (_disposed)
            {
                return ValueTask.CompletedTask;
            }

            _disposed = true;
            subscriptions = _subscriptions.Values.ToArray();
            _subscriptions.Clear();
        }

        foreach (IDisposable subscription in subscriptions)
        {
            subscription.Dispose();
        }

        _channel.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }

    private void Push(Frame frame)
    {
        // 多 Session 并发写入；丢弃判定与实际写入必须在同一锁内，否则统计会漏计或重复。
        lock (_pushGate)
        {
            if (_channel.Reader.Count >= _capacity)
            {
                _channel.Reader.TryRead(out _);
                Interlocked.Increment(ref _droppedCount);
            }

            _channel.Writer.TryWrite(frame);
        }
    }
}
