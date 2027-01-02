using System.Reflection;
using System.Threading.Channels;
using MQTTnet.Protocol;
using SerialX.Core;
using SerialX.Core.Transport;
using Xunit;

namespace SerialX.Core.Tests.Transport;

public sealed class MqttTransportTests
{
    [Fact]
    public void Options_DescribeBrokerAndTopics()
    {
        var options = ValidOptions();

        options.Validate();

        Assert.Equal("MQTT mqtt://broker.local:1883 pub=serialx/tx sub=serialx/rx", options.BuildDescription());
    }

    [Theory]
    [InlineData("", 1883)]
    [InlineData("broker.local", 0)]
    public void Options_RejectInvalidConfiguration(string host, int port)
    {
        var options = ValidOptions() with
        {
            Host = host,
            Port = port,
        };

        Assert.ThrowsAny<ArgumentException>(() => options.Validate());
    }

    [Theory]
    [InlineData("", "serialx/rx")]
    [InlineData("serialx/tx", "")]
    [InlineData("", "")]
    public void Options_AllowEmptyTopics(string publish, string subscribe)
    {
        var options = ValidOptions() with
        {
            PublishTopic = publish,
            SubscribeTopic = subscribe,
        };

        options.Validate();
    }

    [Fact]
    public void Options_DescribeEmptyTopics()
    {
        var options = ValidOptions() with { PublishTopic = "", SubscribeTopic = "" };

        Assert.Equal("MQTT mqtt://broker.local:1883 pub=(未设置) sub=(未设置)", options.BuildDescription());
    }

    [Fact]
    public void Options_DefaultProtocolVersionIsV500()
    {
        Assert.Equal(MQTTnet.Formatter.MqttProtocolVersion.V500, ValidOptions().ProtocolVersion);
    }

    [Fact]
    public void NormalizeConnAck_RewritesIllegalMaximumQoS2To1()
    {
        // CONNACK: 固定头 0x20 0x05, flags 0x00, reason 0x00, 属性长度 0x02, MaximumQoS(0x24)=2
        var packet = new List<byte> { 0x20, 0x05, 0x00, 0x00, 0x02, 0x24, 0x02 };

        Assert.True(ConnAckNormalizingChannel.NormalizeConnAck(packet, packet.Count));
        Assert.Equal(0x24, packet[5]);
        Assert.Equal(0x01, packet[6]);
    }

    [Fact]
    public void NormalizeConnAck_LeavesCompliantConnAckUnchanged()
    {
        var packet = new List<byte> { 0x20, 0x05, 0x00, 0x00, 0x02, 0x24, 0x00 };

        Assert.False(ConnAckNormalizingChannel.NormalizeConnAck(packet, packet.Count));
        Assert.Equal(0x00, packet[6]);
    }

    [Fact]
    public void NormalizeConnAck_SkipsOtherPropertiesBeforeMaximumQoS()
    {
        // 属性：SessionExpiryInterval(0x11)=4字节 + MaximumQoS(0x24)=2
        var packet = new List<byte>
        {
            0x20, 0x0B, 0x00, 0x00, 0x08,
            0x11, 0x00, 0x00, 0x00, 0x10,
            0x24, 0x02,
        };

        Assert.True(ConnAckNormalizingChannel.NormalizeConnAck(packet, packet.Count));
        Assert.Equal(0x01, packet[11]);
        Assert.Equal(0x10, packet[9]);
    }

    [Fact]
    public void NormalizeConnAck_HandlesRealBrokerConnAck()
    {
        // 实际 broker 的 CONNACK：SessionExpiryInterval(0x11=4) + MaximumQoS(0x24=2)
        // + RetainAvailable(0x25=1) + SharedSubAvailable(0x2A=1)
        var packet = new List<byte>
        {
            0x20, 0x0E, 0x00, 0x00, 0x0B,
            0x11, 0x00, 0x10, 0x00, 0x00,
            0x24, 0x02,
            0x25, 0x01,
            0x2A, 0x01,
        };

        Assert.True(ConnAckNormalizingChannel.NormalizeConnAck(packet, packet.Count));
        Assert.Equal(0x01, packet[11]);
        Assert.Equal(0x01, packet[13]);
    }

    [Theory]
    [InlineData(MqttServerType.Mqtt, "mqtt://", 1883, false)]
    [InlineData(MqttServerType.Mqtts, "mqtts://", 8883, true)]
    [InlineData(MqttServerType.Ws, "ws://", 8083, false)]
    [InlineData(MqttServerType.Wss, "wss://", 8084, true)]
    public void ServerType_ExposesSchemeAndDefaultPort(
        MqttServerType serverType,
        string scheme,
        int defaultPort,
        bool isTls)
    {
        Assert.Equal(scheme, serverType.Scheme());
        Assert.Equal(defaultPort, serverType.DefaultPort());
        Assert.Equal(isTls, serverType.IsTls());
    }

    [Fact]
    public void Options_DescribeServerTypeScheme()
    {
        var options = ValidOptions() with { ServerType = MqttServerType.Wss, Port = 8084 };

        Assert.Equal("MQTT wss://broker.local:8084 pub=serialx/tx sub=serialx/rx", options.BuildDescription());
        Assert.Equal("wss://broker.local:8084/serialx/rx", new MqttTransport(options).Id);
    }

    [Fact]
    public void Options_RejectEmptyWebSocketPath()
    {
        var options = ValidOptions() with { ServerType = MqttServerType.Ws, WebSocketPath = "  " };

        Assert.ThrowsAny<ArgumentException>(() => options.Validate());
    }

    [Theory]
    [InlineData(MqttServerType.Mqtt, 1883, false, false)]
    [InlineData(MqttServerType.Mqtts, 8883, true, false)]
    [InlineData(MqttServerType.Ws, 8083, false, true)]
    [InlineData(MqttServerType.Wss, 8084, true, true)]
    public void BuildClientOptions_SelectsChannelByServerType(
        MqttServerType serverType,
        int port,
        bool isTls,
        bool isWebSocket)
    {
        var transport = new MqttTransport(ValidOptions() with
        {
            ServerType = serverType,
            Port = port,
            WebSocketPath = "/mqtt",
        });
        MethodInfo build = typeof(MqttTransport).GetMethod("BuildClientOptions", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var options = (MQTTnet.MqttClientOptions)build.Invoke(transport, null)!;

        if (isWebSocket)
        {
            var ws = Assert.IsType<MQTTnet.MqttClientWebSocketOptions>(options.ChannelOptions);
            Assert.Equal($"{(isTls ? "wss" : "ws")}://broker.local:{port}/mqtt", ws.Uri);
            Assert.Equal(isTls, ws.TlsOptions?.UseTls == true);
        }
        else
        {
            var tcp = Assert.IsType<MQTTnet.MqttClientTcpOptions>(options.ChannelOptions);
            Assert.Equal("broker.local", RemoteHost(tcp));
            Assert.Equal(port, RemotePort(tcp));
            Assert.Equal(isTls, tcp.TlsOptions?.UseTls == true);
        }
    }

    private static string RemoteHost(MQTTnet.MqttClientTcpOptions tcp) => tcp.RemoteEndpoint switch
    {
        System.Net.DnsEndPoint dns => dns.Host,
        System.Net.IPEndPoint ip => ip.Address.ToString(),
        _ => string.Empty,
    };

    private static int RemotePort(MQTTnet.MqttClientTcpOptions tcp) => tcp.RemoteEndpoint switch
    {
        System.Net.DnsEndPoint dns => dns.Port,
        System.Net.IPEndPoint ip => ip.Port,
        _ => 0,
    };

    [Fact]
    public void Mqtt_PreservesMessageBoundary()
    {
        var transport = new MqttTransport(ValidOptions());
        Assert.True(transport.PreserveMessageBoundary);
    }

    [Fact]
    public async Task Mqtt_CloseThenOpen_RecreatesInboundChannel()
    {
        var transport = new MqttTransport(UnreachableOptions());
        FieldInfo channelField = typeof(MqttTransport)
            .GetField("_inbound", BindingFlags.NonPublic | BindingFlags.Instance)!;

        var initial = (Channel<byte[]>)channelField.GetValue(transport)!;
        await transport.CloseAsync();
        Assert.False(initial.Writer.TryWrite(new byte[] { 1 }));

        await Assert.ThrowsAsync<IOException>(() => transport.OpenAsync(TestContext.Current.CancellationToken).AsTask());
        var reopened = (Channel<byte[]>)channelField.GetValue(transport)!;

        Assert.NotSame(initial, reopened);
        Assert.True(reopened.Writer.TryWrite(new byte[] { 2 }));
        await transport.CloseAsync();
    }

    [Fact]
    public async Task Mqtt_OpenFailure_LeavesNoClientAndMarksFailed()
    {
        var transport = new MqttTransport(UnreachableOptions());
        FieldInfo clientField = typeof(MqttTransport)
            .GetField("_client", BindingFlags.NonPublic | BindingFlags.Instance)!;

        await Assert.ThrowsAsync<IOException>(() => transport.OpenAsync(TestContext.Current.CancellationToken).AsTask());

        Assert.Equal(TransportState.Failed, transport.Status.State);
        Assert.Null(clientField.GetValue(transport));
        await transport.CloseAsync();
    }

    [Fact]
    public async Task PublishQos_RuntimeMutableAndValidated()
    {
        await using var transport = new MqttTransport(ValidOptions());
        Assert.Equal((int)MqttQualityOfServiceLevel.AtLeastOnce, transport.PublishQos);

        transport.PublishQos = 0;
        Assert.Equal(0, transport.PublishQos);
        transport.PublishQos = 2;
        Assert.Equal(2, transport.PublishQos);
        Assert.Throws<ArgumentOutOfRangeException>(() => transport.PublishQos = 3);
    }

    private static MqttTransportOptions UnreachableOptions() => new()
    {
        Host = "127.0.0.1",
        Port = 1,
        PublishTopic = "serialx/tx",
        SubscribeTopic = "serialx/rx",
        ConnectTimeoutMs = 200,
    };

    private static MqttTransportOptions ValidOptions() => new()
    {
        Host = "broker.local",
        Port = 1883,
        PublishTopic = "serialx/tx",
        SubscribeTopic = "serialx/rx",
    };
}
