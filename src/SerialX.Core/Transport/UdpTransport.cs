using System.Net;
using System.Net.Sockets;

namespace SerialX.Core.Transport;

public sealed class UdpTransport : ITransport
{
    private readonly IPEndPoint _localEndpoint;
    private readonly IPEndPoint _remoteEndpoint;
    private readonly bool _enableBroadcast;
    private readonly int _readTimeoutMs;
    private readonly object _gate = new();

    private Socket? _socket;
    private TransportState _state = TransportState.Closed;
    private string? _lastError;

    public UdpTransport(IPEndPoint localEndpoint, IPEndPoint remoteEndpoint, bool enableBroadcast = false, int readTimeoutMs = 200)
    {
        ArgumentNullException.ThrowIfNull(localEndpoint);
        ArgumentNullException.ThrowIfNull(remoteEndpoint);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(readTimeoutMs);

        _localEndpoint = localEndpoint;
        _remoteEndpoint = remoteEndpoint;
        _enableBroadcast = enableBroadcast;
        _readTimeoutMs = readTimeoutMs;
    }

    public string Id => $"udp://{_localEndpoint}->{_remoteEndpoint}";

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

    public async ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (_state is TransportState.Open or TransportState.Opening)
            {
                return;
            }

            _state = TransportState.Opening;
            _lastError = null;
        }

        try
        {
            var socket = new Socket(SocketType.Dgram, ProtocolType.Udp)
            {
                ReceiveTimeout = _readTimeoutMs,
                SendTimeout = _readTimeoutMs,
                EnableBroadcast = _enableBroadcast,
            };

            socket.Bind(_localEndpoint);

            lock (_gate)
            {
                _socket = socket;
                _state = TransportState.Open;
            }
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException)
        {
            lock (_gate)
            {
                _state = TransportState.Failed;
                _lastError = $"open UDP {_localEndpoint} failed: {ex.Message}";
            }

            throw new IOException(_lastError, ex);
        }
    }

    public ValueTask CloseAsync()
    {
        Socket? socket;
        lock (_gate)
        {
            socket = _socket;
            _socket = null;
            _state = TransportState.Closed;
            _lastError = null;
        }

        try
        {
            socket?.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => CloseAsync();

    public async ValueTask<int> WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        Socket? socket;
        lock (_gate)
        {
            socket = _socket;
            if (socket is null || _state != TransportState.Open)
            {
                throw new InvalidOperationException("UDP not open, cannot send.");
            }
        }

        try
        {
            var written = await socket.SendToAsync(data, SocketFlags.None, _remoteEndpoint, cancellationToken).ConfigureAwait(false);
            return written;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SocketException ex)
        {
            var message = $"UDP send failed ({ex.SocketErrorCode}): {ex.Message}";
            lock (_gate)
            {
                _state = TransportState.Failed;
                _lastError = message;
            }
            throw new IOException(message, ex);
        }
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Socket? socket;
        lock (_gate)
        {
            socket = _socket;
            if (socket is null || _state != TransportState.Open)
            {
                throw new InvalidOperationException("UDP not open, cannot receive.");
            }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_readTimeoutMs);

        try
        {
            var result = await socket.ReceiveFromAsync(buffer, SocketFlags.None, _remoteEndpoint, timeout.Token).ConfigureAwait(false);
            return result.ReceivedBytes;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TransportTimeoutException($"UDP 接收超时（{_readTimeoutMs} ms）", ex);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SocketException ex)
        {
            var message = $"UDP receive failed ({ex.SocketErrorCode}): {ex.Message}";
            lock (_gate)
            {
                _state = TransportState.Failed;
                _lastError = message;
            }
            throw new IOException(message, ex);
        }
    }
}
