using System.IO.Ports;
using System.Net;
using MQTTnet.Protocol;
using SerialX.Core.Framing;
using SerialX.Core.Transport;

namespace SerialX.App.Models;

public enum ConnectionKind
{
    Loopback,
    Serial,
    TcpClient,
    TcpServer,
    Udp,
    Mqtt,
}

/// <summary>
/// 会话配置的可编辑数据。只保存原始参数；真正创建对象时由 <see cref="BuildTransport"/>
/// 和 <see cref="BuildFramer"/> 映射到 Core 的既有实现，不新增传输逻辑。
/// </summary>
public sealed class SessionConfigModel
{
    public ConnectionKind Kind { get; set; } = ConnectionKind.Loopback;

    public string Name { get; set; } = "新会话";

    public string Port { get; set; } = "COM3";

    public int BaudRate { get; set; } = 115200;

    public int DataBits { get; set; } = 8;

    public Parity Parity { get; set; } = Parity.None;

    public StopBits StopBits { get; set; } = StopBits.One;

    public Handshake Handshake { get; set; } = Handshake.None;

    public string Host { get; set; } = "127.0.0.1";

    public int PortNumber { get; set; } = 9000;

    public int RemotePort { get; set; } = 9001;

    public string BindInterface { get; set; } = string.Empty;

    public string BindAddress { get; set; } = "0.0.0.0";

    public int MaxClients { get; set; } = 4;

    /// <summary>TCP Server 清理超时客户端的心跳超时分钟数；0 表示禁用。</summary>
    public int HeartbeatTimeoutMinutes { get; set; } = 720;

    /// <summary>连接时不再显示提示（仅控制状态栏提示详略）。</summary>
    public bool SuppressConnectPrompt { get; set; }

    public string MqttPublishTopic { get; set; } = "serialx/tx";

    public string MqttSubscribeTopic { get; set; } = "serialx/rx";

    public string MqttClientId { get; set; } = string.Empty;

    public string MqttUserName { get; set; } = string.Empty;

    public string MqttPassword { get; set; } = string.Empty;

    public int MqttQos { get; set; } = 1;

    /// <summary>发送区选用的发布 QoS（null 表示跟随订阅 QoS）；运行时可修改并随配置保留。</summary>
    public int? MqttPublishQos { get; set; }

    public MqttServerType MqttServerType { get; set; } = MqttServerType.Mqtt;

    public string MqttWebSocketPath { get; set; } = "/";

    public bool EnableBroadcast { get; set; }

    public int ReadTimeoutMs { get; set; } = 200;

    public FramerKind FramerKind { get; set; } = FramerKind.Idle;

    public int GapMs { get; set; } = 20;

    public int FrameLength { get; set; } = 16;

    public string DelimiterHex { get; set; } = "0D0A";

    public int MaxFrame { get; set; } = 8192;

    public string LengthHeaderHex { get; set; } = "0000";

    public int LengthOffset { get; set; } = 4;

    public int LengthSize { get; set; } = 2;

    public bool LengthBigEndian { get; set; } = true;

    public bool LengthIncludesHeader { get; set; } = true;

    public bool ReconnectEnabled { get; set; } = true;

    public int ReconnectMaxAttempts { get; set; }

    public int ReconnectDelayMs { get; set; } = 1000;

    public int ConnectTimeoutMs { get; set; } = 5000;

    public SessionConfigModel Clone() => (SessionConfigModel)MemberwiseClone();

    public ITransport BuildTransport(ushort sessionId)
    {
        switch (Kind)
        {
            case ConnectionKind.Loopback:
                var (a, _) = VirtualLoopbackTransport.CreatePair($"session-{sessionId}");
                return a;

            case ConnectionKind.Serial:
                return new SerialTransport(new SerialTransportOptions
                {
                    Port = Port,
                    BaudRate = BaudRate,
                    DataBits = DataBits,
                    Parity = Parity,
                    StopBits = StopBits,
                    Handshake = Handshake,
                    ReadTimeoutMs = ReadTimeoutMs,
                });

            case ConnectionKind.TcpClient:
                return new TcpClientTransport(new TcpClientTransportOptions
                {
                    Host = Host,
                    Port = PortNumber,
                    BindInterface = BindInterface,
                    Reconnect = new ReconnectPolicy
                    {
                        Enabled = ReconnectEnabled,
                        MaxAttempts = ReconnectMaxAttempts,
                        DelayMs = ReconnectDelayMs,
                    },
                    ConnectTimeoutMs = ConnectTimeoutMs,
                });

            case ConnectionKind.TcpServer:
                return new TcpServerTransport(new TcpServerTransportOptions
                {
                    BindAddress = BindAddress,
                    Port = PortNumber,
                    MaxClients = MaxClients,
                    HeartbeatTimeoutMinutes = HeartbeatTimeoutMinutes,
                });

            case ConnectionKind.Udp:
                IPEndPoint local = new(IPAddress.Parse(BindAddress), PortNumber);
                IPEndPoint remote = new(IPAddress.Parse(Host), RemotePort);
                return new UdpTransport(local, remote, EnableBroadcast, ReadTimeoutMs);

            case ConnectionKind.Mqtt:
                MqttTransport transport = new(new MqttTransportOptions
                {
                    Host = Host,
                    Port = PortNumber,
                    ServerType = MqttServerType,
                    WebSocketPath = MqttWebSocketPath,
                    PublishTopic = MqttPublishTopic,
                    SubscribeTopic = MqttSubscribeTopic,
                    ClientId = MqttClientId,
                    UserName = MqttUserName,
                    Password = MqttPassword,
                    Reconnect = new ReconnectPolicy
                    {
                        Enabled = ReconnectEnabled,
                        MaxAttempts = ReconnectMaxAttempts,
                        DelayMs = ReconnectDelayMs,
                    },
                    QualityOfService = MqttQos switch
                    {
                        0 => MqttQualityOfServiceLevel.AtMostOnce,
                        1 => MqttQualityOfServiceLevel.AtLeastOnce,
                        2 => MqttQualityOfServiceLevel.ExactlyOnce,
                        _ => throw new InvalidOperationException("MQTT QoS 只能是 0、1 或 2。"),
                    },
                });
                if (MqttPublishQos is { } publishQos)
                    transport.PublishQos = publishQos;
                return transport;

            default:
                throw new InvalidOperationException($"未知连接类型：{Kind}");
        }
    }

    public IFramer BuildFramer()
    {
        switch (FramerKind)
        {
            case FramerKind.Idle:
                return new IdleFramer(GapMs, MaxFrame);

            case FramerKind.FixedLength:
                return new FixedLengthFramer(FrameLength);

            case FramerKind.Delimiter:
                return new DelimiterFramer(ParseHex(DelimiterHex), false, MaxFrame);

            case FramerKind.LengthField:
                return new LengthFieldFramer(
                    ParseHex(LengthHeaderHex),
                    LengthOffset,
                    LengthSize,
                    LengthBigEndian,
                    LengthIncludesHeader,
                    MaxFrame);

            default:
                throw new InvalidOperationException($"暂不支持的分帧类型：{FramerKind}");
        }
    }

    private static byte[] ParseHex(string text)
    {
        string cleaned = text.Replace(" ", string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);
        if (cleaned.Length == 0 || cleaned.Length % 2 != 0)
        {
            throw new FormatException("分隔符必须是偶数长度的十六进制字符串。");
        }

        var bytes = new byte[cleaned.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = byte.Parse(cleaned.AsSpan(i * 2, 2), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture);
        }

        return bytes;
    }
}
