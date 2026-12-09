using System.Reflection;
using System.Threading.Channels;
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

        Assert.Equal("MQTT broker.local:1883 pub=serialx/tx sub=serialx/rx", options.BuildDescription());
    }

    [Theory]
    [InlineData("", 1883, "serialx/tx", "serialx/rx")]
    [InlineData("broker.local", 0, "serialx/tx", "serialx/rx")]
    [InlineData("broker.local", 1883, "", "serialx/rx")]
    [InlineData("broker.local", 1883, "serialx/tx", "")]
    public void Options_RejectInvalidConfiguration(string host, int port, string publish, string subscribe)
    {
        var options = ValidOptions() with
        {
            Host = host,
            Port = port,
            PublishTopic = publish,
            SubscribeTopic = subscribe,
        };

        Assert.ThrowsAny<ArgumentException>(() => options.Validate());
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
