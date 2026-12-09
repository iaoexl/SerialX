using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SerialX.Core.Transport;

public sealed record TcpClientTransportOptions
{
    public required string Host { get; init; }

    public int Port { get; init; }

    public string BindInterface { get; init; } = string.Empty;

    public ReconnectPolicy Reconnect { get; init; } = new();

    public ReconnectPolicy ReconnectPolicy
    {
        get => Reconnect;
        init => Reconnect = value;
    }

    public int ConnectTimeoutMs { get; init; } = 5_000;

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            throw new ArgumentException("主机地址不能为空。", nameof(Host));
        }

        if (Port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(Port), "端口必须在 1..65535 之间。");
        }

        if (ConnectTimeoutMs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ConnectTimeoutMs), "连接超时必须为正数。");
        }

        Reconnect.Validate();
    }

    /// <summary>
    /// 解析出口绑定地址：优先按网卡名精确匹配，其次按本机 IPv4 地址匹配。
    /// 两种模式由配置值自身决定，可在不修改契约的前提下切换。
    /// </summary>
    internal static IPAddress? ResolveBindAddress(string bindInterface)
    {
        if (string.IsNullOrWhiteSpace(bindInterface))
        {
            return null;
        }

        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (!string.Equals(nic.Name, bindInterface, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            IPAddress? address = nic.GetIPProperties().UnicastAddresses
                .Select(info => info.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (address is not null)
            {
                return address;
            }
        }

        if (IPAddress.TryParse(bindInterface, out IPAddress? parsed) &&
            parsed.AddressFamily == AddressFamily.InterNetwork)
        {
            bool local = NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
                .Any(info => info.Address.Equals(parsed));
            if (local)
            {
                return parsed;
            }
        }

        string available = string.Join(", ", NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.GetIPProperties().UnicastAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
            .Select(nic => nic.Name));
        throw new ArgumentException(
            $"绑定接口 '{bindInterface}' 既不是网卡名也不是本机 IPv4 地址。可用网卡：{available}",
            nameof(bindInterface));
    }

    internal string BuildDescription() => $"TCP {Host}:{Port}";
}

public sealed class TcpClientTransport : ITransport
{
    private readonly TcpClientTransportOptions _options;
    private readonly object _gate = new();
    private TcpClient? _client;
    private NetworkStream? _stream;
    private TransportState _state = TransportState.Closed;
    private string? _lastError;
    private CancellationTokenSource? _lifetimeCts;
    private Task _reconnectTask = Task.CompletedTask;
    private bool _disposed;

    public TcpClientTransport(TcpClientTransportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    public string Id => $"tcp://{_options.Host}:{_options.Port}";

    public TransportStatus Status
    {
        get
        {
            lock (_gate)
            {
                return new TransportStatus(_state, _options.BuildDescription(), _lastError);
            }
        }
    }

    public async ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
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
        }

        try
        {
            await ConnectOnceAsync(_lifetimeCts.Token).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            lock (_gate)
            {
                _state = TransportState.Failed;
                _lastError = $"绑定接口配置无效。";
            }
            throw;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            string message = $"连接 {_options.Host}:{_options.Port} 超时（{_options.ConnectTimeoutMs} ms）。";
            lock (_gate)
            {
                _state = TransportState.Failed;
                _lastError = message;
            }
            throw new TransportTimeoutException(message, ex);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await CloseAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException)
        {
            MarkDisconnected($"连接 {_options.Host}:{_options.Port} 失败：{ex.Message}", ex);
            throw new IOException($"连接 {_options.Host}:{_options.Port} 失败：{ex.Message}", ex);
        }
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var stream = GetOpenStream();

        try
        {
            var count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                MarkDisconnected($"TCP {_options.Host}:{_options.Port} 对端已关闭。", null);
            }

            return count;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            var message = $"读取 TCP {_options.Host}:{_options.Port} 失败：{ex.Message}";
            MarkDisconnected(message, ex);
            throw new IOException(message, ex);
        }
    }

    public async ValueTask<int> WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        var stream = GetOpenStream();

        try
        {
            await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            return data.Length;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            var message = $"写入 TCP {_options.Host}:{_options.Port} 失败：{ex.Message}";
            MarkDisconnected(message, ex);
            throw new IOException(message, ex);
        }
    }

    public async ValueTask CloseAsync()
    {
        CancellationTokenSource? lifetime;
        Task reconnectTask;
        TcpClient? client;

        lock (_gate)
        {
            lifetime = _lifetimeCts;
            _lifetimeCts = null;
            reconnectTask = _reconnectTask;
            client = _client;
            _client = null;
            _stream = null;
            _state = TransportState.Closed;
            _lastError = null;
        }

        lifetime?.Cancel();
        lifetime?.Dispose();
        client?.Dispose();

        if (reconnectTask != Task.CompletedTask)
        {
            try
            {
                await reconnectTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        await CloseAsync().ConfigureAwait(false);
    }

    private async Task ConnectOnceAsync(CancellationToken cancellationToken)
    {
        var client = new TcpClient();
        try
        {
            IPAddress? bindAddress = TcpClientTransportOptions.ResolveBindAddress(_options.BindInterface);
            if (bindAddress is not null)
            {
                client.Client.Bind(new IPEndPoint(bindAddress, 0));
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_options.ConnectTimeoutMs);
            await client.ConnectAsync(_options.Host, _options.Port, timeout.Token).ConfigureAwait(false);

            lock (_gate)
            {
                if (_disposed || cancellationToken.IsCancellationRequested)
                {
                    client.Dispose();
                    return;
                }

                _client = client;
                _stream = client.GetStream();
                _state = TransportState.Open;
                _lastError = null;
            }
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private NetworkStream GetOpenStream()
    {
        lock (_gate)
        {
            if (_state != TransportState.Open || _stream is null)
            {
                throw new InvalidOperationException("TCP 客户端未打开，无法读写。");
            }

            return _stream;
        }
    }

    private void MarkDisconnected(string message, Exception? exception)
    {
        Task reconnectTask;
        lock (_gate)
        {
            if (_state == TransportState.Closed || _state == TransportState.Reconnecting)
            {
                return;
            }

            _stream = null;
            var client = _client;
            _client = null;
            _lastError = message;
            client?.Dispose();

            if (!_options.Reconnect.Enabled || _lifetimeCts is null)
            {
                _state = TransportState.Failed;
                return;
            }

            _state = TransportState.Reconnecting;
            reconnectTask = _reconnectTask = ReconnectLoopAsync(_lifetimeCts.Token);
        }

        _ = reconnectTask;
    }

    private async Task ReconnectLoopAsync(CancellationToken cancellationToken)
    {
        var attempts = 0;
        var maxAttempts = _options.Reconnect.MaxAttempts;
        var delay = _options.Reconnect.EffectiveDelayMs;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (maxAttempts != 0 && ++attempts > maxAttempts)
                {
                    lock (_gate)
                    {
                        if (_state != TransportState.Closed)
                        {
                            _state = TransportState.Failed;
                            _lastError = $"TCP {_options.Host}:{_options.Port} 重连次数已耗尽。";
                        }
                    }

                    return;
                }

                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);

                try
                {
                    await ConnectOnceAsync(cancellationToken).ConfigureAwait(false);
                    if (Status.State == TransportState.Open)
                    {
                        return;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    lock (_gate)
                    {
                        if (_state != TransportState.Closed)
                        {
                            _lastError = $"TCP {_options.Host}:{_options.Port} 重连失败：{ex.Message}";
                        }
                    }
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _reconnectTask = Task.CompletedTask;
            }
        }
    }
}
