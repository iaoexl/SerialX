namespace SerialX.Core.Transport;

/// <summary>MQTT 服务器连接类型，对应 mqtt:// / mqtts:// / ws:// / wss:// 四种传输方式。</summary>
public enum MqttServerType
{
    /// <summary>明文 TCP，默认端口 1883。</summary>
    Mqtt = 0,

    /// <summary>TLS TCP，默认端口 8883。</summary>
    Mqtts = 1,

    /// <summary>明文 WebSocket，默认端口 8083。</summary>
    Ws = 2,

    /// <summary>TLS WebSocket，默认端口 8084。</summary>
    Wss = 3,
}

public static class MqttServerTypeExtensions
{
    public static string Scheme(this MqttServerType type) => type switch
    {
        MqttServerType.Mqtts => "mqtts://",
        MqttServerType.Ws => "ws://",
        MqttServerType.Wss => "wss://",
        _ => "mqtt://",
    };

    public static string WebSocketScheme(this MqttServerType type) => type switch
    {
        MqttServerType.Wss => "wss",
        _ => "ws",
    };

    public static int DefaultPort(this MqttServerType type) => type switch
    {
        MqttServerType.Mqtts => 8883,
        MqttServerType.Ws => 8083,
        MqttServerType.Wss => 8084,
        _ => 1883,
    };

    public static bool IsWebSocket(this MqttServerType type) =>
        type is MqttServerType.Ws or MqttServerType.Wss;

    public static bool IsTls(this MqttServerType type) =>
        type is MqttServerType.Mqtts or MqttServerType.Wss;
}
