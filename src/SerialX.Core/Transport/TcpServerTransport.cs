using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace SerialX.Core.Transport;

public sealed record TcpServerTransportOptions
{
    public string BindAddress { get; init; } = IPAddress.Any.ToString();

    public int Port { get; init; }

    public int MaxClients { get; init; } = 4;

    /// <summary>心跳超时分钟数；0 表示禁用超时客户端清理。</summary>
    public int HeartbeatTimeoutMinutes { get; init; } = 720;

    internal void Validate()
    {
        if (Port is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(Port), "端口必须在 0..65535 之间。");
        }

        if (MaxClients <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxClients), "最大客户端数必须为正数。");
        }

        if (HeartbeatTimeoutMinutes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(HeartbeatTimeoutMinutes), "心跳超时不能为负数。");
        }

        if (!IPAddress.TryParse(BindAddress, out _))
        {
            throw new ArgumentException("绑定地址不是有效 IP 地址。", nameof(BindAddress));
        }
    }
}

public sealed class TcpServerTransport : ITransport
{
    private readonly TcpServerTransportOptions _options;
    private Channel<TcpServerClientTransport> _clients = CreateClientChannel();
    private Channel<byte[]> _inbound = CreateInboundChannel();
    private readonly object _gate = new();
    private readonly object _readGate = new();
    private readonly Dictionary<string, TcpServerClientTransport> _clientMap = new(StringComparer.Ordinal);
    private TcpListener? _listener;
    private Task? _acceptTask;
    private Task _cleanupTask = Task.CompletedTask;
    private CancellationTokenSource? _lifetimeCts;
    private TransportState _state = TransportState.Closed;
    private string? _lastError;
    private byte[]? _pending;
    private int _offset;

    public TcpServerTransport(TcpServerTransportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    private static Channel<TcpServerClientTransport> CreateClientChannel() =>
        Channel.CreateUnbounded<TcpServerClientTransport>(
            new UnboundedChannelOptions { SingleReader = false, SingleWriter = true });

    private static Channel<byte[]> CreateInboundChannel() => Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });

    public string Id => $"tcp-server://{_options.BindAddress}:{Port}";

    public int Port
    {
        get
        {
            lock (_gate)
            {
                return (_listener?.LocalEndpoint as IPEndPoint)?.Port ?? _options.Port;
            }
        }
    }

    public int ClientCount
    {
        get
        {
            lock (_gate)
            {
                RemoveClosedClients();
                return _clientMap.Count;
            }
        }
    }

    public IReadOnlyList<TcpServerClientTransport> Clients
    {
        get
        {
            lock (_gate)
            {
                RemoveClosedClients();
                return _clientMap.Values.ToArray();
            }
        }
    }

    public TransportStatus Status
    {
        get
        {
            lock (_gate)
            {
                return new TransportStatus(
                    _state,
                    $"TCP Server {_options.BindAddress}:{Port}，客户端 {_clientMap.Count}",
                    _lastError);
            }
        }
    }

    public event EventHandler<TcpServerClientTransport>? ClientConnected;

    public event EventHandler<TcpServerClientTransport>? ClientDisconnected;

    public async ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        _options.Validate();

        lock (_gate)
        {
            if (_state is TransportState.Open or TransportState.Opening)
            {
                return;
            }

            _lifetimeCts?.Dispose();
            _lifetimeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _state = TransportState.Opening;
            _lastError = null;
            _clients = CreateClientChannel();
            _inbound = CreateInboundChannel();

            var address = IPAddress.Parse(_options.BindAddress);
            _listener = new TcpListener(address, _options.Port);
        }

        try
        {
            _listener!.Start();
            lock (_gate)
            {
                _state = TransportState.Open;
            }

            _acceptTask = AcceptLoopAsync(_lifetimeCts.Token);
            _cleanupTask = CleanupLoopAsync(_lifetimeCts.Token);
            await Task.CompletedTask.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            var message = $"打开 TCP Server {_options.BindAddress}:{_options.Port} 失败：{ex.Message}";
            lock (_gate)
            {
                _listener?.Stop();
                _listener = null;
                _state = TransportState.Failed;
                _lastError = message;
            }

            throw new IOException(message, ex);
        }
    }

    public async ValueTask<TcpServerClientTransport> AcceptAsync(CancellationToken cancellationToken = default)
    {
        if (_lifetimeCts is not null)
        {
            using var combined = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetimeCts.Token);
            return await _clients.Reader.ReadAsync(combined.Token).ConfigureAwait(false);
        }

        return await _clients.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>读取所有已连接客户端的聚合字节流。</summary>
    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        lock (_readGate)
        {
            if (_pending is not null && _offset < _pending.Length)
                return CopyPending(buffer);
        }

        byte[] next = await _inbound.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        lock (_readGate)
        {
            _pending = next;
            _offset = 0;
            return CopyPending(buffer);
        }
    }

    /// <summary>向所有已连接客户端广播；没有客户端时返回 0。</summary>
    /// <remarks>单个客户端写入失败时会关闭该客户端并继续广播，故障写入 Status.LastError。</remarks>
    public async ValueTask<int> WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<TcpServerClientTransport> clients = Clients;
        if (clients.Count == 0)
            return 0;

        int succeeded = 0;
        foreach (TcpServerClientTransport client in clients)
        {
            try
            {
                await client.WriteAsync(data, cancellationToken).ConfigureAwait(false);
                succeeded++;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
            {
                lock (_gate)
                {
                    _lastError = $"广播到客户端 {client.Id} 失败：{ex.Message}";
                }

                await client.CloseAsync().ConfigureAwait(false);
            }
        }

        return succeeded == 0 ? 0 : data.Length;
    }

    public async ValueTask CloseAsync()
    {
        CancellationTokenSource? lifetime;
        TcpListener? listener;
        Task? acceptTask;
        Task cleanupTask;
        TcpServerClientTransport[] clients;
        Channel<byte[]> inbound;
        Channel<TcpServerClientTransport> clientChannel;

        lock (_gate)
        {
            inbound = _inbound;
            clientChannel = _clients;
            lifetime = _lifetimeCts;
            _lifetimeCts = null;
            listener = _listener;
            _listener = null;
            acceptTask = _acceptTask;
            _acceptTask = null;
            cleanupTask = _cleanupTask;
            _cleanupTask = Task.CompletedTask;
            clients = _clientMap.Values.ToArray();
            _clientMap.Clear();
            _state = TransportState.Closed;
            _lastError = null;
        }

        lock (_readGate)
        {
            _pending = null;
            _offset = 0;
        }
        inbound.Writer.TryComplete();
        clientChannel.Writer.TryComplete();

        lifetime?.Cancel();
        listener?.Stop();

        foreach (var client in clients)
        {
            await client.CloseAsync().ConfigureAwait(false);
        }

        if (acceptTask is not null)
        {
            try
            {
                await acceptTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (cleanupTask != Task.CompletedTask)
        {
            try
            {
                await cleanupTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        lifetime?.Dispose();
    }

    public ValueTask DisposeAsync() => CloseAsync();

    private int CopyPending(Memory<byte> buffer)
    {
        if (_pending is null)
            return 0;

        int count = Math.Min(buffer.Length, _pending.Length - _offset);
        _pending.AsSpan(_offset, count).CopyTo(buffer.Span);
        _offset += count;
        return count;
    }

    private async Task PumpClientAsync(TcpServerClientTransport client, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int read = await client.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                    return;

                _inbound.Writer.TryWrite(buffer.AsSpan(0, read).ToArray());
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            await client.CloseAsync().ConfigureAwait(false);
        }
    }

    private async Task CleanupLoopAsync(CancellationToken cancellationToken)
    {
        if (_options.HeartbeatTimeoutMinutes <= 0)
            return;

        var interval = TimeSpan.FromMinutes(Math.Max(1, _options.HeartbeatTimeoutMinutes / 2.0));
        using var timer = new PeriodicTimer(interval);

        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            await CleanupStaleClientsAsync().ConfigureAwait(false);
    }

    /// <summary>执行一次超时客户端清理；供定时循环与测试复用。</summary>
    internal async Task CleanupStaleClientsAsync()
    {
        if (_options.HeartbeatTimeoutMinutes <= 0)
            return;

        TcpServerClientTransport[] stale;
        lock (_gate)
        {
            DateTimeOffset cutoff = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(_options.HeartbeatTimeoutMinutes);
            stale = _clientMap.Values.Where(c => c.LastActivityUtc < cutoff).ToArray();
        }

        foreach (TcpServerClientTransport client in stale)
            await client.CloseAsync().ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient tcpClient;
            try
            {
                tcpClient = await _listener!.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            TcpServerClientTransport? client = null;
            lock (_gate)
            {
                RemoveClosedClients();
                if (_clientMap.Count >= _options.MaxClients)
                {
                    tcpClient.Dispose();
                }
                else
                {
                    client = new TcpServerClientTransport(tcpClient);
                    _clientMap.Add(client.Id, client);
                    client.Disposed += OnClientDisposed;
                }
            }

            if (client is not null)
            {
                _ = PumpClientAsync(client, cancellationToken);
                _clients.Writer.TryWrite(client);
                ClientConnected?.Invoke(this, client);
            }
        }
    }

    private void OnClientDisposed(object? sender, EventArgs e)
    {
        if (sender is TcpServerClientTransport client)
        {
            lock (_gate)
            {
                _clientMap.Remove(client.Id);
            }

            ClientDisconnected?.Invoke(this, client);
        }
    }

    private void RemoveClosedClients()
    {
        foreach (var pair in _clientMap.ToArray())
        {
            if (pair.Value.Status.State == TransportState.Closed)
            {
                _clientMap.Remove(pair.Key);
            }
        }
    }
}

public sealed class TcpServerClientTransport : ITransport
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly object _gate = new();
    private TransportState _state = TransportState.Open;

    internal TcpServerClientTransport(TcpClient client)
    {
        _client = client;
        _stream = client.GetStream();
        var endpoint = client.Client.RemoteEndPoint as IPEndPoint;
        Id = endpoint is null ? Guid.NewGuid().ToString("N") : $"tcp-client://{endpoint.Address}:{endpoint.Port}";
        RemoteEndpoint = endpoint;
    }

    public string Id { get; }

    public IPEndPoint? RemoteEndpoint { get; }

    /// <summary>最近一次读写时间，供服务端心跳超时清理使用。</summary>
    internal DateTimeOffset LastActivityUtc { get; private set; } = DateTimeOffset.UtcNow;

    public TransportStatus Status
    {
        get
        {
            lock (_gate)
            {
                return new TransportStatus(
                    _state,
                    $"TCP Client {RemoteEndpoint?.Address}:{RemoteEndpoint?.Port}",
                    null);
            }
        }
    }

    internal event EventHandler? Disposed;

    public async ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask.ConfigureAwait(false);
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var count = await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (count == 0)
        {
            await CloseAsync().ConfigureAwait(false);
        }
        else
        {
            LastActivityUtc = DateTimeOffset.UtcNow;
        }

        return count;
    }

    public async ValueTask<int> WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        await _stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        LastActivityUtc = DateTimeOffset.UtcNow;
        return data.Length;
    }

    public ValueTask CloseAsync()
    {
        lock (_gate)
        {
            if (_state == TransportState.Closed)
            {
                return ValueTask.CompletedTask;
            }

            _state = TransportState.Closed;
        }

        _stream.Dispose();
        _client.Dispose();
        Disposed?.Invoke(this, EventArgs.Empty);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => CloseAsync();
}
