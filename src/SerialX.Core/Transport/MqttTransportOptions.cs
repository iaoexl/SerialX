using MQTTnet.Protocol;

namespace SerialX.Core.Transport;

/// <summary>MQTT 链路配置。写操作发布到 <see cref="PublishTopic"/>，读操作来自 <see cref="SubscribeTopic"/>。</summary>
public sealed record MqttTransportOptions
{
    public required string Host { get; init; }

    public int Port { get; init; } = 1883;

    public required string PublishTopic { get; init; }

    public required string SubscribeTopic { get; init; }

    public string ClientId { get; init; } = string.Empty;

    public string UserName { get; init; } = string.Empty;

    public string Password { get; init; } = string.Empty;

    public MqttQualityOfServiceLevel QualityOfService { get; init; } = MqttQualityOfServiceLevel.AtLeastOnce;

    public int ConnectTimeoutMs { get; init; } = 5_000;

    /// <summary>断线重连策略；0 次表示无限重试。</summary>
    public ReconnectPolicy Reconnect { get; init; } = new();

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
            throw new ArgumentException("MQTT Broker 地址不能为空。", nameof(Host));
        if (Port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(Port), "端口必须在 1..65535 之间。");
        if (string.IsNullOrWhiteSpace(PublishTopic))
            throw new ArgumentException("MQTT 发布主题不能为空。", nameof(PublishTopic));
        if (string.IsNullOrWhiteSpace(SubscribeTopic))
            throw new ArgumentException("MQTT 订阅主题不能为空。", nameof(SubscribeTopic));
        if (ConnectTimeoutMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(ConnectTimeoutMs), "连接超时必须为正数。");

        Reconnect.Validate();
    }

    internal string BuildDescription() => $"MQTT {Host}:{Port} pub={PublishTopic} sub={SubscribeTopic}";
}
