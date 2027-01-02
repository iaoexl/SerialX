using MQTTnet.Formatter;
using MQTTnet.Protocol;

namespace SerialX.Core.Transport;

/// <summary>MQTT 链路配置。写操作发布到 <see cref="PublishTopic"/>，读操作来自 <see cref="SubscribeTopic"/>；两者均可留空。</summary>
public sealed record MqttTransportOptions
{
    public required string Host { get; init; }

    public int Port { get; init; } = 1883;

    /// <summary>服务器类型：mqtt:// / mqtts:// / ws:// / wss://。</summary>
    public MqttServerType ServerType { get; init; } = MqttServerType.Mqtt;

    /// <summary>WebSocket 路径（仅 ws:// 与 wss:// 使用）。</summary>
    public string WebSocketPath { get; init; } = "/";

    public string PublishTopic { get; init; } = string.Empty;

    public string SubscribeTopic { get; init; } = string.Empty;

    public string ClientId { get; init; } = string.Empty;

    public string UserName { get; init; } = string.Empty;

    public string Password { get; init; } = string.Empty;

    public MqttQualityOfServiceLevel QualityOfService { get; init; } = MqttQualityOfServiceLevel.AtLeastOnce;

    /// <summary>
    /// 默认使用 MQTT 5.0，与 MQTTX 等主流客户端一致；对返回非法 Maximum QoS=2 的 broker，
    /// <see cref="LenientMqttClientAdapterFactory"/> 会在 CONNACK 字节层归一化为 1，无需降级协议。
    /// </summary>
    public MqttProtocolVersion ProtocolVersion { get; init; } = MqttProtocolVersion.V500;

    public int ConnectTimeoutMs { get; init; } = 5_000;

    /// <summary>断线重连策略；0 次表示无限重试。</summary>
    public ReconnectPolicy Reconnect { get; init; } = new();

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
            throw new ArgumentException("MQTT Broker 地址不能为空。", nameof(Host));
        if (Port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(Port), "端口必须在 1..65535 之间。");
        if (ServerType.IsWebSocket() && string.IsNullOrWhiteSpace(WebSocketPath))
            throw new ArgumentException("WebSocket 路径不能为空。", nameof(WebSocketPath));
        if (ConnectTimeoutMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(ConnectTimeoutMs), "连接超时必须为正数。");

        Reconnect.Validate();
    }

    internal string BuildDescription()
    {
        string pub = string.IsNullOrWhiteSpace(PublishTopic) ? "(未设置)" : PublishTopic;
        string sub = string.IsNullOrWhiteSpace(SubscribeTopic) ? "(未设置)" : SubscribeTopic;
        return $"MQTT {ServerType.Scheme()}{Host}:{Port} pub={pub} sub={sub}";
    }
}
