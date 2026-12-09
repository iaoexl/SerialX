using System.Collections.Concurrent;

namespace SerialX.Core.Transport;

public static class VirtualLoopbackTransport
{
    public static (LoopbackTransport A, LoopbackTransport B) CreatePair(
        string? pairName = null,
        int maxQueueSize = 4096)
    {
        var name = pairName ?? Guid.NewGuid().ToString("N");
        var queueAtoB = new ConcurrentQueue<byte[]>();
        var queueBtoA = new ConcurrentQueue<byte[]>();
        var ctsA = new CancellationTokenSource();
        var ctsB = new CancellationTokenSource();

        var a = new LoopbackTransport(name, 'a', queueAtoB, queueBtoA, ctsA, ctsB, maxQueueSize);
        var b = new LoopbackTransport(name, 'b', queueBtoA, queueAtoB, ctsB, ctsA, maxQueueSize);

        return (a, b);
    }
}

public sealed class LoopbackTransport : ITransport
{
    private readonly string _pairName;
    private readonly char _side;
    private readonly ConcurrentQueue<byte[]> _sendQueue;
    private readonly ConcurrentQueue<byte[]> _recvQueue;
    private readonly CancellationTokenSource _myCts;
    private readonly CancellationTokenSource _peerCts;
    private readonly int _maxQueueSize;
    private readonly object _gate = new();

    private TransportState _state = TransportState.Closed;
    private string? _lastError;
    private int _disposed;
    private byte[]? _leftoverPacket;
    private int _leftoverOffset;

    internal LoopbackTransport(
        string pairName,
        char side,
        ConcurrentQueue<byte[]> sendQueue,
        ConcurrentQueue<byte[]> recvQueue,
        CancellationTokenSource myCts,
        CancellationTokenSource peerCts,
        int maxQueueSize)
    {
        _pairName = pairName;
        _side = side;
        _sendQueue = sendQueue;
        _recvQueue = recvQueue;
        _myCts = myCts;
        _peerCts = peerCts;
        _maxQueueSize = maxQueueSize;
    }

    public string Id => $"loopback://{_pairName}/{_side}";

    public TransportStatus Status
    {
        get
        {
            lock (_gate)
            {
                return new TransportStatus(_state, Id, _lastError);
            }
        }
    }

    public ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (_state is TransportState.Open or TransportState.Opening)
            {
                return ValueTask.CompletedTask;
            }

            _state = TransportState.Open;
            _lastError = null;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask CloseAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            lock (_gate)
            {
                _state = TransportState.Closed;
                _lastError = null;
            }

            try { _peerCts.Cancel(); } catch (ObjectDisposedException) { }
            try { _myCts.Cancel(); } catch (ObjectDisposedException) { }
            _myCts.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => CloseAsync();

    public async ValueTask<int> WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_state != TransportState.Open)
            {
                throw new InvalidOperationException("VirtualLoopback not open, cannot write.");
            }

            if (data.Length == 0)
            {
                return 0;
            }

            if (_sendQueue.Count >= _maxQueueSize)
            {
                throw new IOException($"VirtualLoopback {Id} send queue full ({_maxQueueSize})");
            }

            var copy = data.ToArray();
            _sendQueue.Enqueue(copy);
        }

        await Task.Yield();
        return data.Length;
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _myCts.Token);
        var token = linkedCts.Token;

        while (true)
        {
            lock (_gate)
            {
                if (_state != TransportState.Open)
                {
                    return 0;
                }
            }

            if (_leftoverPacket != null)
            {
                var remaining = _leftoverPacket.Length - _leftoverOffset;
                var copyLen = Math.Min(remaining, buffer.Length);
                _leftoverPacket.AsSpan(_leftoverOffset, copyLen).CopyTo(buffer.Span);
                _leftoverOffset += copyLen;
                if (_leftoverOffset >= _leftoverPacket.Length)
                {
                    _leftoverPacket = null;
                    _leftoverOffset = 0;
                }
                return copyLen;
            }

            if (_recvQueue.TryDequeue(out var packet))
            {
                var copyLen = Math.Min(packet.Length, buffer.Length);
                packet.AsSpan(0, copyLen).CopyTo(buffer.Span);
                if (copyLen < packet.Length)
                {
                    _leftoverPacket = packet;
                    _leftoverOffset = copyLen;
                }
                return copyLen;
            }

            if (token.IsCancellationRequested)
            {
                if (_myCts.IsCancellationRequested)
                {
                    lock (_gate)
                    {
                        _state = TransportState.Closed;
                    }
                    return 0;
                }
                return 0;
            }

            try
            {
                await Task.Delay(5, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (_myCts.IsCancellationRequested)
                {
                    lock (_gate)
                    {
                        _state = TransportState.Closed;
                    }
                    return 0;
                }
                return 0;
            }
        }
    }
}
