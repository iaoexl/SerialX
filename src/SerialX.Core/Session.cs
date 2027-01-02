using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using SerialX.Core.Framing;
using SerialX.Core.Transport;

namespace SerialX.Core;

/// <summary>
/// 单会话运行时：把一条 <see cref="ITransport"/> 的字节流交给 <see cref="IFramer"/> 切帧，
/// 再把 <see cref="Frame"/> 投递给显示通道、Expect 等待者与 OnFrame 订阅者。
/// </summary>
/// <remarks>
/// 一帧只有三个去处：有界显示通道（满了丢最旧）、Expect 等待者、订阅回调。
/// 三处拿到的 <see cref="Frame.Payload"/> 都是复制后的独立数组，
/// 因此分帧器缓冲被下一次 Append 复用时不会改变已经投递出去的帧。
/// </remarks>
public sealed class Session : ISession
{
    private const int ReadBufferSize = 4096;
    private const int MaxBufferedFrames = 256;
    private static readonly TimeSpan FramerPollInterval = TimeSpan.FromMilliseconds(5);

    private readonly ITransport _transport;
    private readonly IFramer _framer;
    private readonly Channel<Frame> _displayChannel;
    private readonly int _displayCapacity;
    private readonly CancellationTokenSource _readCts = new();
    private readonly ConcurrentQueue<Frame> _bufferedFrames = new();
    private readonly object _expectLock = new();
    private readonly object _openGate = new();
    private readonly object _framerGate = new();
    private readonly List<ExpectWaiter> _waiters = new();

    private Subscription[] _subscribers = Array.Empty<Subscription>();
    private Task? _readTask;
    private Task? _framerPollTask;
    private bool _opened;
    private int _disposed;
    private long _capturedCount;
    private long _channelDroppedCount;
    private Exception? _readLoopError;
    private Exception? _subscriberError;

    public Session(ushort id, string name, ITransport transport, IFramer framer, int displayCapacity = 1024)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(framer);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(displayCapacity);

        Id = id;
        Name = name;
        _transport = transport;
        _framer = framer;
        _displayCapacity = displayCapacity;
        _displayChannel = Channel.CreateBounded<Frame>(new BoundedChannelOptions(displayCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = false,
            SingleWriter = true,
        });
    }

    public ushort Id { get; }

    public string Name { get; }

    public TransportStatus Status => _transport.Status;

    /// <summary>采集到的帧数。显示通道丢弃不影响此计数。</summary>
    internal long CapturedCount => Interlocked.Read(ref _capturedCount);

    /// <summary>显示通道丢弃数（DropOldest）。</summary>
    internal long ChannelDroppedCount => Interlocked.Read(ref _channelDroppedCount);

    /// <summary>统计快照。消费方可选属性轮询或事件推送，两种模式并存。</summary>
    public SessionStatsSnapshot GetStatsSnapshot() => new(
        Interlocked.Read(ref _capturedCount),
        Interlocked.Read(ref _channelDroppedCount));

    /// <summary>统计变更事件，与 <see cref="GetStatsSnapshot"/> 等价，调用方任选其一。</summary>
    public event EventHandler<SessionStatsSnapshot>? StatsChanged;

    /// <summary>显示通道读取端，供测试观察丢弃行为；不属于 ISession 公共契约。</summary>
    internal ChannelReader<Frame> DisplayReader => _displayChannel.Reader;

    /// <summary>暂停采集：为 true 时读循环丢弃新到帧，不递增采集计数、不投递给订阅者。</summary>
    public bool IsPaused
    {
        get => Volatile.Read(ref _paused) != 0;
        set => Volatile.Write(ref _paused, value ? 1 : 0);
    }

    private int _paused;

    /// <summary>读循环是否已因永久故障退出。只读，供应用调用者观察。</summary>
    public bool IsFaulted => Volatile.Read(ref _readLoopError) is not null;

    /// <summary>导致读循环退出的永久故障；未故障时为空。</summary>
    public Exception? Fault => Volatile.Read(ref _readLoopError);

    /// <summary>永久故障事件。订阅者在事件触发时可立即读取 <see cref="Fault"/>。</summary>
    public event EventHandler<Exception>? Faulted;

    internal Exception? ReadLoopError => _readLoopError;

    internal Exception? SubscriberError => _subscriberError;

    /// <summary>打开传输并启动读循环。重复调用幂等；首次失败后允许再次调用重试。</summary>
    public async ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        lock (_openGate)
        {
            if (_opened)
                return;
        }

        await _transport.OpenAsync(cancellationToken).ConfigureAwait(false);

        lock (_openGate)
        {
            if (_opened)
                return;

            _opened = true;
            _readTask = ReadLoopAsync(_readCts.Token);
            if (!_transport.PreserveMessageBoundary)
                _framerPollTask = PollFramerAsync(_readCts.Token);
        }
    }

    public async ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        int written = await _transport.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        if (written != data.Length)
            throw new IOException($"写入不完整：期望 {data.Length} 字节，实际 {written} 字节。");
    }

    public async ValueTask<Frame> ExpectAsync(ExpectOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ThrowIfDisposed();

        var waiter = new ExpectWaiter(options);
        lock (_expectLock)
        {
            if (options.IncludeBuffered)
            {
                foreach (Frame buffered in _bufferedFrames)
                {
                    if (Matches(buffered, options))
                        return buffered;
                }
            }

            _waiters.Add(waiter);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(options.Timeout);

        try
        {
            return await waiter.Completion.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"等待帧超时：{options.Timeout}。");
        }
        finally
        {
            lock (_expectLock)
            {
                _waiters.Remove(waiter);
            }
        }
    }

    public IDisposable OnFrame(Action<Frame> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ThrowIfDisposed();

        var subscription = new Subscription(this, handler);
        while (true)
        {
            Subscription[] current = Volatile.Read(ref _subscribers);
            var updated = new Subscription[current.Length + 1];
            Array.Copy(current, updated, current.Length);
            updated[^1] = subscription;
            if (ReferenceEquals(Interlocked.CompareExchange(ref _subscribers, updated, current), current))
                break;
        }

        return subscription;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _readCts.Cancel();
        _displayChannel.Writer.TryComplete();

        if (_readTask is not null)
        {
            try
            {
                await _readTask.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RaiseFault(ex);
            }
        }

        if (_framerPollTask is not null)
            await _framerPollTask.ConfigureAwait(false);

        await _transport.CloseAsync().ConfigureAwait(false);
        await _transport.DisposeAsync().ConfigureAwait(false);
        _readCts.Dispose();
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ReadBufferSize);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int read;
                try
                {
                    read = await _transport.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException)
                {
                    TransportState state = _transport.Status.State;
                    if (state == TransportState.Reconnecting)
                    {
                        await WaitForReconnectAsync(cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    if (state == TransportState.Open && IsRecoverableTimeout(ex))
                    {
                        await Task.Delay(1, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    RaiseFault(ex);
                    break;
                }

                if (read == 0)
                {
                    TransportState state = _transport.Status.State;
                    if (state == TransportState.Open)
                    {
                        DrainFramer();
                        continue; // 暂时无数据（如 UDP 空数据报），不是 EOF
                    }
                    if (state == TransportState.Reconnecting)
                    {
                        await WaitForReconnectAsync(cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    break; // Closed / Failed：对端已关闭或不可恢复
                }

                if (_transport.PreserveMessageBoundary)
                {
                    Publish(CreateFrame(buffer.AsMemory(0, read)));
                }
                else
                {
                    lock (_framerGate)
                    {
                        _framer.Append(buffer.AsSpan(0, read));
                    }
                    DrainFramer();
                }
            }

            lock (_framerGate)
            {
                if (_framer.TryFlushFrame(out ReadOnlyMemory<byte> last))
                    Publish(CreateFrame(last));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 会话自身取消是正常关闭，包括超时退避与重连等待期间的取消。
        }
        catch (Exception ex)
        {
            RaiseFault(ex);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void DrainFramer()
    {
        lock (_framerGate)
        {
            while (_framer.TryReadFrame(out ReadOnlyMemory<byte> payload))
                Publish(CreateFrame(payload));
        }
    }

    private async Task PollFramerAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(FramerPollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                DrainFramer();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 会话释放时停止轮询，属于正常退出。
        }
    }

    private void RaiseFault(Exception ex)
    {
        if (Interlocked.CompareExchange(ref _readLoopError, ex, null) is not null)
            return;

        Faulted?.Invoke(this, ex);
    }

    /// <summary>两种可切换信号：专用异常类型，或带 Data 标记的 IOException。</summary>
    private static bool IsRecoverableTimeout(Exception ex) =>
        ex is TransportTimeoutException ||
        ex.Data.Contains(TransportTimeoutException.TimeoutMarkerKey);

    private async Task WaitForReconnectAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested &&
               _transport.Status.State == TransportState.Reconnecting)
        {
            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }
    }

    private static ulong ToNs(long ticks)
    {
        long frequency = Stopwatch.Frequency;
        ulong seconds = (ulong)(ticks / frequency);
        ulong remainder = (ulong)(ticks % frequency);
        return seconds * 1_000_000_000UL + remainder * 1_000_000_000UL / (ulong)frequency;
    }

    private Frame CreateFrame(ReadOnlyMemory<byte> payload)
    {
        byte[] copy = payload.ToArray();
        return new Frame(
            ToNs(Stopwatch.GetTimestamp()),
            Id,
            Direction.Rx,
            FrameFlags.None,
            copy);
    }

    private void Publish(Frame frame)
    {
        if (IsPaused)
            return;

        Interlocked.Increment(ref _capturedCount);

        ExpectWaiter[] waiters;
        lock (_expectLock)
        {
            _bufferedFrames.Enqueue(frame);
            while (_bufferedFrames.Count > MaxBufferedFrames)
            {
                _bufferedFrames.TryDequeue(out _);
            }

            waiters = _waiters.ToArray();
        }

        if (_displayChannel.Reader.Count >= _displayCapacity)
            Interlocked.Increment(ref _channelDroppedCount);

        _displayChannel.Writer.TryWrite(frame);

        RaiseStatsChanged();

        foreach (ExpectWaiter waiter in waiters)
        {
            waiter.TryMatch(frame);
        }

        foreach (Subscription subscription in Volatile.Read(ref _subscribers))
        {
            try
            {
                subscription.Handler(frame);
            }
            catch (Exception ex)
            {
                _subscriberError ??= ex;
            }
        }
    }

    private void RaiseStatsChanged()
    {
        StatsChanged?.Invoke(this, GetStatsSnapshot());
    }

    private static bool Matches(Frame frame, ExpectOptions options)
    {
        if (options.RxOnly && frame.Direction != Direction.Rx)
            return false;

        if (options.Prefix is { } prefix)
        {
            if (frame.Payload.Length < prefix.Length)
                return false;
            if (!frame.Payload.Span[..prefix.Length].SequenceEqual(prefix.Span))
                return false;
        }

        return options.Predicate is null || options.Predicate(frame.Payload);
    }

    private void RemoveSubscriber(Subscription subscription)
    {
        while (true)
        {
            Subscription[] current = Volatile.Read(ref _subscribers);
            int index = Array.IndexOf(current, subscription);
            if (index < 0)
                return;

            var updated = new Subscription[current.Length - 1];
            Array.Copy(current, 0, updated, 0, index);
            Array.Copy(current, index + 1, updated, index, current.Length - index - 1);
            if (ReferenceEquals(Interlocked.CompareExchange(ref _subscribers, updated, current), current))
                return;
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }

    private sealed class ExpectWaiter(ExpectOptions options)
    {
        private readonly TaskCompletionSource<Frame> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<Frame> Completion => _completion.Task;

        public void TryMatch(Frame frame)
        {
            if (Matches(frame, options))
                _completion.TrySetResult(frame);
        }
    }

    private sealed class Subscription(Session owner, Action<Frame> handler) : IDisposable
    {
        public Action<Frame> Handler { get; } = handler;

        public void Dispose() => owner.RemoveSubscriber(this);
    }
}
