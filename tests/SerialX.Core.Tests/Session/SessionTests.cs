using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using SerialX.Core.Framing;
using SerialX.Core.Transport;
using Xunit;
using CoreSession = SerialX.Core.Session;

namespace SerialX.Core.Tests.Session;

public sealed class SessionTests
{
    [Fact]
    public async Task Open_Send_Receive_AndDispose_Work()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(7, "main", transport, new FixedLengthFramer(3));

        await session.OpenAsync(TestContext.Current.CancellationToken);

        Assert.Equal((ushort)7, session.Id);
        Assert.Equal("main", session.Name);
        Assert.Equal(TransportState.Open, session.Status.State);

        await session.SendAsync(new byte[] { 1, 2, 3 }, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 1, 2, 3 }, transport.LastWritten);

        var received = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = session.OnFrame(frame => received.TrySetResult(frame));
        transport.Emit(0xAA, 0xBB, 0xCC);

        Frame frame = await received.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC }, frame.Payload.ToArray());
        Assert.Equal(Direction.Rx, frame.Direction);
        Assert.Equal((ushort)7, frame.SessionId);

        await session.DisposeAsync();

        Assert.Equal(TransportState.Closed, session.Status.State);
        Assert.Equal(1, transport.CloseCount);
        Assert.Equal(1, transport.DisposeCount);
    }

    [Fact]
    public async Task MessageBoundaryTransport_BypassesFramerAndEmitsEachReadImmediately()
    {
        var transport = new FakeTransport { PreserveMessageBoundary = true };
        var session = new CoreSession(1, "mqtt", transport, new IdleFramer(gapMs: 10_000, maxFrame: 4096));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        var frames = new ConcurrentQueue<Frame>();
        using var subscription = session.OnFrame(frames.Enqueue);

        transport.Emit(0x01, 0x02);
        transport.Emit(0x03, 0x04, 0x05);
        await WaitUntilAsync(() => frames.Count == 2, TestContext.Current.CancellationToken);

        Assert.Equal(2, frames.Count);
        Assert.Equal(new byte[][] { [0x01, 0x02], [0x03, 0x04, 0x05] },
            frames.Select(f => f.Payload.ToArray()).ToArray());

        await session.DisposeAsync();
    }

    [Fact]
    public async Task Pause_DropsIncomingFramesAndFreezesCapturedCount()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "pause", transport, new FixedLengthFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        var frames = new ConcurrentQueue<Frame>();
        using var subscription = session.OnFrame(frames.Enqueue);

        session.IsPaused = true;
        transport.Emit(0x01, 0x02, 0x03);
        await Task.Delay(80, TestContext.Current.CancellationToken);

        Assert.Empty(frames);
        Assert.Equal(0, session.CapturedCount);

        session.IsPaused = false;
        transport.Emit(0x04, 0x05, 0x06);
        await WaitUntilAsync(() => frames.Count == 1, TestContext.Current.CancellationToken);

        Assert.Equal(1, session.CapturedCount);
        await session.DisposeAsync();
    }

    [Fact]
    public async Task IdleFramer_EmitsFrameWithoutSecondRead()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "idle", transport, new IdleFramer(gapMs: 20, maxFrame: 64));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        var frames = new ConcurrentQueue<Frame>();
        using var subscription = session.OnFrame(frames.Enqueue);

        transport.Emit(0x01, 0x02, 0x03);
        await WaitUntilAsync(() => frames.Count == 1, TestContext.Current.CancellationToken);

        Assert.True(frames.TryDequeue(out Frame frame));
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, frame.Payload.ToArray());
        Assert.Equal(Direction.Rx, frame.Direction);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task ExpectAsync_PrefixAndPredicate_MatchOnlyMatchingFrame()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "expect", transport, new FixedLengthFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        ValueTask<Frame> pending = session.ExpectAsync(
            new ExpectOptions
            {
                Prefix = new byte[] { 0xAA },
                Predicate = payload => payload.Span[1] == 0x02,
            },
            TestContext.Current.CancellationToken);

        transport.Emit(0x01, 0x02, 0x03);
        transport.Emit(0xAA, 0x02, 0x04);

        Frame matched = await pending;
        Assert.Equal(new byte[] { 0xAA, 0x02, 0x04 }, matched.Payload.ToArray());

        await session.DisposeAsync();
    }

    [Fact]
    public async Task ExpectAsync_Timeout_ThrowsTimeoutException()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "timeout", transport, new FixedLengthFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<TimeoutException>(async () =>
            await session.ExpectAsync(
                new ExpectOptions { Timeout = TimeSpan.FromMilliseconds(80) },
                TestContext.Current.CancellationToken));

        await session.DisposeAsync();
    }

    [Fact]
    public async Task ExpectAsync_ExternalCancellation_ThrowsOperationCanceledException()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "cancel", transport, new FixedLengthFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await session.ExpectAsync(
                new ExpectOptions { Timeout = TimeSpan.FromSeconds(5) },
                cts.Token));

        await session.DisposeAsync();
    }

    [Fact]
    public async Task ExpectAsync_IncludeBuffered_MatchesFrameDeliveredBeforeCall()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "buffered", transport, new FixedLengthFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        var received = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = session.OnFrame(frame => received.TrySetResult(frame));
        transport.Emit(0xAA, 0x01, 0x02);
        await received.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Frame matched = await session.ExpectAsync(
            new ExpectOptions
            {
                Prefix = new byte[] { 0xAA },
                IncludeBuffered = true,
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 0xAA, 0x01, 0x02 }, matched.Payload.ToArray());

        await session.DisposeAsync();
    }

    [Fact]
    public async Task OnFrame_Dispose_UnsubscribesHandler()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "unsubscribe", transport, new FixedLengthFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        int calls = 0;
        IDisposable subscription = session.OnFrame(_ => Interlocked.Increment(ref calls));
        transport.Emit(1, 1, 1);
        await WaitUntilAsync(() => Volatile.Read(ref calls) == 1, TestContext.Current.CancellationToken);

        subscription.Dispose();
        transport.Emit(2, 2, 2);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Null(session.SubscriberError);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task DisposeAsync_IsIdempotent_AndStopsReadLoop()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "dispose", transport, new FixedLengthFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        await session.DisposeAsync();
        await session.DisposeAsync();

        Assert.Equal(1, transport.CloseCount);
        Assert.Equal(1, transport.DisposeCount);
        Assert.Null(session.ReadLoopError);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await session.SendAsync(new byte[] { 1 }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAsync_ReturningZero_ExitsLoopWithoutError()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "closed-peer", transport, new FixedLengthFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        transport.CompletePeer();
        await WaitUntilAsync(() => session.CapturedCount == 0 && transport.ReadCompleted,
            TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.Null(session.ReadLoopError);
        Assert.Null(session.SubscriberError);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task DisplayChannel_DropOldest_DoesNotAffectCaptureCount()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "display", transport, new FixedLengthFramer(1), displayCapacity: 2);
        await session.OpenAsync(TestContext.Current.CancellationToken);

        for (byte i = 1; i <= 5; i++)
            transport.Emit(i);

        await WaitUntilAsync(() => session.CapturedCount == 5, TestContext.Current.CancellationToken);

        Assert.Equal(5, session.CapturedCount);
        Assert.Equal(2, session.DisplayReader.Count);
        Assert.True(session.DisplayReader.TryRead(out Frame first));
        Assert.True(session.DisplayReader.TryRead(out Frame second));
        Assert.Equal(new byte[] { 4 }, first.Payload.ToArray());
        Assert.Equal(new byte[] { 5 }, second.Payload.ToArray());

        await session.DisposeAsync();
    }

    [Fact]
    public async Task FramePayload_IsCopiedBeforeFramerBufferReuse()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "copy", transport, new ReusingFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        var frames = new ConcurrentQueue<Frame>();
        using var subscription = session.OnFrame(frames.Enqueue);

        transport.Emit(1, 2, 3);
        await WaitUntilAsync(() => frames.Count == 1, TestContext.Current.CancellationToken);
        transport.Emit(4, 5, 6);
        await WaitUntilAsync(() => frames.Count == 2, TestContext.Current.CancellationToken);

        Assert.True(frames.TryDequeue(out Frame first));
        Assert.True(frames.TryDequeue(out Frame second));
        Assert.Equal(new byte[] { 1, 2, 3 }, first.Payload.ToArray());
        Assert.Equal(new byte[] { 4, 5, 6 }, second.Payload.ToArray());
        Assert.True(first.TsNs > 0);
        Assert.True(second.TsNs >= first.TsNs);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task OpenAsync_FirstFailure_CanRetry()
    {
        var transport = new FakeTransport { FailFirstOpen = true };
        var session = new CoreSession(1, "retry", transport, new FixedLengthFramer(3));

        await Assert.ThrowsAsync<IOException>(async () =>
            await session.OpenAsync(TestContext.Current.CancellationToken));

        await session.OpenAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, transport.OpenCount);
        Assert.Equal(TransportState.Open, session.Status.State);

        var received = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = session.OnFrame(frame => received.TrySetResult(frame));
        transport.Emit(1, 2, 3);
        Frame frame = await received.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 1, 2, 3 }, frame.Payload.ToArray());

        await session.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadLoop_RecoverableTimeout_KeepsReading(bool withMarker)
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "transient", transport, new FixedLengthFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        var received = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = session.OnFrame(frame => received.TrySetResult(frame));

        transport.FailNextRead(asTimeout: !withMarker, withMarker: withMarker);
        transport.Emit(9, 8, 7);
        Frame frame = await received.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 9, 8, 7 }, frame.Payload.ToArray());
        Assert.Null(session.ReadLoopError);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task Dispose_DuringTimeoutBackoff_DoesNotRaiseFault()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "cancel-timeout", transport, new FixedLengthFramer(3));

        int faults = 0;
        session.Faulted += (_, _) => Interlocked.Increment(ref faults);

        Task failed = transport.WaitForNextReadFailure();
        transport.FailNextRead(asTimeout: true);
        await session.OpenAsync(TestContext.Current.CancellationToken);
        await failed.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        await session.DisposeAsync();

        Assert.Equal(0, Volatile.Read(ref faults));
        Assert.Null(session.Fault);
    }

    [Fact]
    public async Task Dispose_DuringReconnectWait_DoesNotRaiseFault()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "cancel-reconnect", transport, new FixedLengthFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        int faults = 0;
        session.Faulted += (_, _) => Interlocked.Increment(ref faults);

        transport.CompletePeerAsReconnecting();
        await WaitUntilAsync(() => transport.ReadCompleted, TestContext.Current.CancellationToken);
        await Task.Delay(20, TestContext.Current.CancellationToken);

        await session.DisposeAsync();

        Assert.Equal(0, Volatile.Read(ref faults));
        Assert.Null(session.Fault);
    }

    [Fact]
    public async Task ReadLoop_PermanentIOException_StopsAndExposesError()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "permanent", transport, new FixedLengthFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        transport.FailNextRead(asTimeout: false);
        transport.Emit(1, 2, 3);
        await WaitUntilAsync(() => session.ReadLoopError is not null, TestContext.Current.CancellationToken);

        Assert.IsType<IOException>(session.ReadLoopError);
        Assert.NotEqual(TransportState.Closed, session.Status.State);
        Assert.True(session.IsFaulted);
        Assert.Same(session.ReadLoopError, session.Fault);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task PermanentIOException_RaisesFaultedEventToPublicCaller()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "faulted-event", transport, new FixedLengthFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        Exception? observed = null;
        int raised = 0;
        session.Faulted += (_, ex) =>
        {
            observed = ex;
            Interlocked.Increment(ref raised);
        };

        transport.FailNextRead(asTimeout: false);
        transport.Emit(1, 2, 3);
        await WaitUntilAsync(() => Volatile.Read(ref raised) == 1, TestContext.Current.CancellationToken);

        Assert.IsType<IOException>(observed);
        Assert.Same(session.Fault, observed);
        Assert.True(session.IsFaulted);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task StatsSnapshot_AndEvent_AreBothAvailable()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "stats", transport, new FixedLengthFramer(1), displayCapacity: 1);
        await session.OpenAsync(TestContext.Current.CancellationToken);

        SessionStatsSnapshot? lastEvent = null;
        int eventCount = 0;
        session.StatsChanged += (_, snapshot) =>
        {
            lastEvent = snapshot;
            Interlocked.Increment(ref eventCount);
        };

        transport.Emit(1, 2, 3);
        await WaitUntilAsync(() => session.CapturedCount == 3 && session.ChannelDroppedCount >= 2,
            TestContext.Current.CancellationToken);

        SessionStatsSnapshot snapshot = session.GetStatsSnapshot();
        Assert.Equal(3, snapshot.CapturedCount);
        Assert.True(snapshot.ChannelDroppedCount >= 2);
        Assert.Equal(snapshot.ChannelDroppedCount, session.ChannelDroppedCount);
        Assert.True(eventCount >= 3);
        Assert.Equal(snapshot.CapturedCount, lastEvent?.CapturedCount);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task ReadLoop_Reconnect_ResumesReading()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "reconnect", transport, new FixedLengthFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        var frames = new ConcurrentQueue<Frame>();
        using var subscription = session.OnFrame(frames.Enqueue);

        transport.Emit(1, 1, 1);
        await WaitUntilAsync(() => frames.Count == 1, TestContext.Current.CancellationToken);

        transport.CompletePeerAsReconnecting();
        await WaitUntilAsync(() => transport.ReadCompleted, TestContext.Current.CancellationToken);

        transport.ReconnectAndReopen();
        transport.Emit(2, 2, 2);
        await WaitUntilAsync(() => frames.Count == 2, TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 2, 2, 2 }, frames.Last().Payload.ToArray());
        Assert.Null(session.ReadLoopError);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task Frame_TsNs_IsNanosecondsNotRawTicks()
    {
        var transport = new FakeTransport();
        var session = new CoreSession(1, "ts", transport, new FixedLengthFramer(3));
        await session.OpenAsync(TestContext.Current.CancellationToken);

        var received = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = session.OnFrame(frame => received.TrySetResult(frame));
        transport.Emit(1, 2, 3);
        Frame frame = await received.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        ulong nowNs = ToNs(Stopwatch.GetTimestamp());
        Assert.InRange(frame.TsNs, nowNs - 10_000_000_000UL, nowNs + 1_000_000_000UL);

        await session.DisposeAsync();
    }

    private static ulong ToNs(long ticks)
    {
        long frequency = Stopwatch.Frequency;
        return (ulong)(ticks / frequency) * 1_000_000_000UL +
               (ulong)(ticks % frequency) * 1_000_000_000UL / (ulong)frequency;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        while (!condition())
            await Task.Delay(5, linked.Token);
    }

    private sealed class FakeTransport : ITransport
    {
        private Channel<byte[]> _chunks = Channel.CreateUnbounded<byte[]>();
        private byte[]? _pending;
        private int _pendingOffset;
        private int _closeCount;
        private int _disposeCount;

        public string Id => "fake://session";

        public bool PreserveMessageBoundary { get; set; }

        public TransportStatus Status { get; private set; } =
            new(TransportState.Closed, "fake://session", null);

        public byte[] LastWritten { get; private set; } = Array.Empty<byte>();

        public int CloseCount => Volatile.Read(ref _closeCount);

        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public bool ReadCompleted { get; private set; }

        public int OpenCount { get; private set; }

        public bool FailFirstOpen { get; set; }

        public ValueTask OpenAsync(CancellationToken cancellationToken = default)
        {
            OpenCount++;
            if (FailFirstOpen && OpenCount == 1)
            {
                Status = new TransportStatus(TransportState.Failed, "fake://session", "open failed");
                throw new IOException("open failed");
            }

            Status = new TransportStatus(TransportState.Open, "fake://session", null);
            return default;
        }

        public ValueTask CloseAsync()
        {
            Interlocked.Increment(ref _closeCount);
            Status = new TransportStatus(TransportState.Closed, "fake://session", null);
            _chunks.Writer.TryComplete();
            return default;
        }

        public ValueTask<int> WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            LastWritten = data.ToArray();
            return new ValueTask<int>(data.Length);
        }

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_failNextRead)
            {
                _failNextRead = false;
                _readFailureSignal?.TrySetResult();
                if (_failWithMarker)
                {
                    var marked = new IOException("timed out");
                    marked.Data[TransportTimeoutException.TimeoutMarkerKey] = true;
                    throw marked;
                }

                throw _failAsTimeout
                    ? new TransportTimeoutException("timed out")
                    : new IOException("permanent failure");
            }

            while (true)
            {
                if (_pending is { } pending && _pendingOffset < pending.Length)
                {
                    int count = Math.Min(buffer.Length, pending.Length - _pendingOffset);
                    pending.AsSpan(_pendingOffset, count).CopyTo(buffer.Span);
                    _pendingOffset += count;
                    return count;
                }

                if (!await _chunks.Reader.WaitToReadAsync(cancellationToken))
                {
                    ReadCompleted = true;
                    return 0;
                }

                if (_chunks.Reader.TryRead(out byte[]? chunk))
                {
                    _pending = chunk;
                    _pendingOffset = 0;
                }
            }
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposeCount);
            _chunks.Writer.TryComplete();
            return default;
        }

        public void Emit(params byte[] data) => _chunks.Writer.TryWrite(data);

        public void CompletePeer()
        {
            Status = new TransportStatus(TransportState.Closed, "fake://session", null);
            _chunks.Writer.TryComplete();
        }

        public void SetReconnecting() =>
            Status = new TransportStatus(TransportState.Reconnecting, "fake://session", null);

        public void CompletePeerAsReconnecting()
        {
            Status = new TransportStatus(TransportState.Reconnecting, "fake://session", null);
            _chunks.Writer.TryComplete();
        }

        public void SetOpen() =>
            Status = new TransportStatus(TransportState.Open, "fake://session", null);

        public void ReconnectAndReopen()
        {
            _chunks = Channel.CreateUnbounded<byte[]>();
            _pending = null;
            _pendingOffset = 0;
            Status = new TransportStatus(TransportState.Open, "fake://session", null);
        }

        public void FailNextRead(bool asTimeout = true, bool withMarker = false)
        {
            _failNextRead = true;
            _failAsTimeout = asTimeout;
            _failWithMarker = withMarker;
        }

        private bool _failNextRead;
        private bool _failAsTimeout;
        private bool _failWithMarker;
        private TaskCompletionSource? _readFailureSignal;

        public Task WaitForNextReadFailure() =>
            (_readFailureSignal ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
    }

    /// <summary>故意返回内部缓冲，用来验证 Session 是否在跨界前复制。</summary>
    private sealed class ReusingFramer(int frameLength) : IFramer
    {
        private readonly byte[] _buffer = new byte[frameLength];
        private int _length;

        public FramerKind Kind => FramerKind.FixedLength;

        public void Append(ReadOnlySpan<byte> chunk)
        {
            foreach (byte value in chunk)
            {
                if (_length == _buffer.Length)
                    _length = 0;
                _buffer[_length++] = value;
            }
        }

        public bool TryReadFrame(out ReadOnlyMemory<byte> frame)
        {
            if (_length < _buffer.Length)
            {
                frame = default;
                return false;
            }

            frame = _buffer.AsMemory(0, _buffer.Length);
            _length = 0;
            return true;
        }

        public bool TryFlushFrame(out ReadOnlyMemory<byte> frame)
        {
            frame = default;
            return false;
        }

        public void Reset() => _length = 0;
    }
}
