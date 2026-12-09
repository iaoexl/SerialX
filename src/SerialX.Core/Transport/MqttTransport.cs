using System.Buffers;
using System.Threading.Channels;
using MQTTnet;

namespace SerialX.Core.Transport;

/// <summary>
/// MQTT 链路：订阅主题作为 RX，发布主题作为 TX。
/// 每条 MQTT 消息按一帧字节交付给会话层，不在传输层解析内容。
/// </summary>
public sealed class MqttTransport : ITransport
{
    private readonly MqttTransportOptions _options;
    private readonly MqttClientFactory _factory = new();
    private readonly object _gate = new();
    private Channel<byte[]> _inbound = CreateInboundChannel();

    private IMqttClient? _client;
    private CancellationTokenSource? _lifetimeCts;
    private Task _reconnectTask = Task.CompletedTask;
    private TransportState _state = TransportState.Closed;
    private string? _lastError;
    private byte[]? _pending;
    private int _offset;
    private bool _disposed;

    public MqttTransport(MqttTransportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    private static Channel<byte[]> CreateInboundChannel() => Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });

    public string Id => $"mqtt://{_options.Host}:{_options.Port}/{_options.SubscribeTopic}";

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
                return;

            _state = TransportState.Opening;
            _lastError = null;
            _inbound = CreateInboundChannel();
            _pending = null;
            _offset = 0;
            _lifetimeCts?.Dispose();
            _lifetimeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        IMqttClient? client = null;
        try
        {
            client = _factory.CreateMqttClient();
            client.ApplicationMessageReceivedAsync += OnMessageReceived;
            client.DisconnectedAsync += OnDisconnected;

            var builder = new MqttClientOptionsBuilder()
                .WithTcpServer(_options.Host, _options.Port)
                .WithClientId(string.IsNullOrWhiteSpace(_options.ClientId) ? $"serialx-{Guid.NewGuid():N}" : _options.ClientId);
            if (!string.IsNullOrWhiteSpace(_options.UserName))
                builder.WithCredentials(_options.UserName, _options.Password);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_options.ConnectTimeoutMs);
            await client.ConnectAsync(builder.Build(), timeout.Token).ConfigureAwait(false);

            MqttClientSubscribeOptions subscribe = _factory.CreateSubscribeOptionsBuilder()
                .WithTopicFilter(filter => filter
                    .WithTopic(_options.SubscribeTopic)
                    .WithQualityOfServiceLevel(_options.QualityOfService))
                .Build();
            await client.SubscribeAsync(subscribe, cancellationToken).ConfigureAwait(false);

            lock (_gate)
            {
                if (_disposed || cancellationToken.IsCancellationRequested)
                {
                    _state = TransportState.Closed;
                    return;
                }

                _client = client;
                client = null; // 所有权已移交，finally 不再释放
                _state = TransportState.Open;
                _lastError = null;
            }
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            MarkFailed($"连接 MQTT {_options.Host}:{_options.Port} 超时。", ex);
            throw new IOException($"连接 MQTT {_options.Host}:{_options.Port} 超时。", ex);
        }
        catch (Exception ex)
        {
            MarkFailed($"连接 MQTT {_options.Host}:{_options.Port} 失败：{ex.Message}", ex);
            throw new IOException($"连接 MQTT {_options.Host}:{_options.Port} 失败：{ex.Message}", ex);
        }
        finally
        {
            if (client is not null)
            {
                client.ApplicationMessageReceivedAsync -= OnMessageReceived;
                client.DisconnectedAsync -= OnDisconnected;
                client.Dispose();
            }
        }
    }

    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        _ = GetOpenClient();

        if (_pending is null || _offset >= _pending.Length)
        {
            _pending = await _inbound.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            _offset = 0;
        }

        int count = Math.Min(buffer.Length, _pending.Length - _offset);
        _pending.AsSpan(_offset, count).CopyTo(buffer.Span);
        _offset += count;
        return count;
    }

    public async ValueTask<int> WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        IMqttClient client = GetOpenClient();
        var message = new MqttApplicationMessage
        {
            Topic = _options.PublishTopic,
            PayloadSegment = new ArraySegment<byte>(data.ToArray()),
            QualityOfServiceLevel = _options.QualityOfService,
        };

        await client.PublishAsync(message, cancellationToken).ConfigureAwait(false);
        return data.Length;
    }

    public async ValueTask CloseAsync()
    {
        IMqttClient? client;
        Channel<byte[]> inbound;
        CancellationTokenSource? lifetime;
        Task reconnectTask;
        lock (_gate)
        {
            client = _client;
            inbound = _inbound;
            lifetime = _lifetimeCts;
            _lifetimeCts = null;
            reconnectTask = _reconnectTask;
            _reconnectTask = Task.CompletedTask;
            _client = null;
            _state = TransportState.Closed;
            _lastError = null;
            _pending = null;
            _offset = 0;
        }

        inbound.Writer.TryComplete();
        lifetime?.Cancel();
        if (client is not null)
        {
            client.ApplicationMessageReceivedAsync -= OnMessageReceived;
            client.DisconnectedAsync -= OnDisconnected;
            client.Dispose();
        }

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

        lifetime?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        await CloseAsync().ConfigureAwait(false);
    }

    private Task OnMessageReceived(MqttApplicationMessageReceivedEventArgs args)
    {
        byte[] payload = args.ApplicationMessage.Payload.ToArray();
        _inbound.Writer.TryWrite(payload);
        return Task.CompletedTask;
    }

    private Task OnDisconnected(MqttClientDisconnectedEventArgs args)
    {
        CancellationToken token;
        lock (_gate)
        {
            if (_disposed || _state != TransportState.Open || _client is null || _lifetimeCts is null)
                return Task.CompletedTask;
            _state = TransportState.Reconnecting;
            token = _lifetimeCts.Token;
        }

        _ = ReconnectLoopAsync(token);
        return Task.CompletedTask;
    }

    private async Task ReconnectLoopAsync(CancellationToken cancellationToken)
    {
        ReconnectPolicy policy = _options.Reconnect;
        int attempts = 0;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (policy.MaxAttempts != 0 && ++attempts > policy.MaxAttempts)
                {
                    lock (_gate)
                    {
                        if (_state != TransportState.Closed)
                        {
                            _state = TransportState.Failed;
                            _lastError = $"MQTT {_options.Host}:{_options.Port} 重连次数已耗尽。";
                        }
                    }
                    return;
                }

                await Task.Delay(policy.EffectiveDelayMs, cancellationToken).ConfigureAwait(false);

                IMqttClient? candidate = null;
                IMqttClient? previous = null;
                bool connected = false;
                try
                {
                    candidate = _factory.CreateMqttClient();
                    candidate.ApplicationMessageReceivedAsync += OnMessageReceived;
                    candidate.DisconnectedAsync += OnDisconnected;

                    var builder = new MqttClientOptionsBuilder()
                        .WithTcpServer(_options.Host, _options.Port)
                        .WithClientId(string.IsNullOrWhiteSpace(_options.ClientId) ? $"serialx-{Guid.NewGuid():N}" : _options.ClientId);
                    if (!string.IsNullOrWhiteSpace(_options.UserName))
                        builder.WithCredentials(_options.UserName, _options.Password);

                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(_options.ConnectTimeoutMs);
                    await candidate.ConnectAsync(builder.Build(), timeout.Token).ConfigureAwait(false);

                    MqttClientSubscribeOptions subscribe = _factory.CreateSubscribeOptionsBuilder()
                        .WithTopicFilter(filter => filter
                            .WithTopic(_options.SubscribeTopic)
                            .WithQualityOfServiceLevel(_options.QualityOfService))
                        .Build();
                    await candidate.SubscribeAsync(subscribe, cancellationToken).ConfigureAwait(false);

                    lock (_gate)
                    {
                        if (_disposed || cancellationToken.IsCancellationRequested || _state == TransportState.Closed)
                            return;

                        previous = _client;
                        _client = candidate;
                        candidate = null; // 所有权已移交
                        connected = true;
                        _state = TransportState.Open;
                        _lastError = null;
                    }

                    if (previous is not null)
                    {
                        previous.ApplicationMessageReceivedAsync -= OnMessageReceived;
                        previous.DisconnectedAsync -= OnDisconnected;
                        previous.Dispose();
                    }

                    if (connected)
                        return;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    lock (_gate)
                    {
                        if (_state != TransportState.Closed)
                            _lastError = $"MQTT {_options.Host}:{_options.Port} 重连失败：{ex.Message}";
                    }
                }
                finally
                {
                    if (candidate is not null)
                    {
                        candidate.ApplicationMessageReceivedAsync -= OnMessageReceived;
                        candidate.DisconnectedAsync -= OnDisconnected;
                        candidate.Dispose();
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

    private IMqttClient GetOpenClient()
    {
        lock (_gate)
        {
            if (_state != TransportState.Open || _client is null)
                throw new InvalidOperationException("MQTT 客户端未打开，无法读写。");

            return _client;
        }
    }

    private void MarkFailed(string message, Exception exception)
    {
        lock (_gate)
        {
            if (_state == TransportState.Closed)
                return;

            _state = TransportState.Failed;
            _lastError = $"{message} {exception.GetType().Name}";
        }
    }
}
