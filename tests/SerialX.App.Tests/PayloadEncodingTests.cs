using System.Globalization;
using System.Text;
using SerialX.App.Models;
using SerialX.App.Services;
using SerialX.App.ViewModels;
using SerialX.Core;
using SerialX.Core.Transport;
using Xunit;

namespace SerialX.App.Tests;

public sealed class PayloadEncodingTests
{
    private static string Hex(byte[] bytes) =>
        string.Join(' ', bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData(SendEncoding.Plaintext, "hello", "68 65 6C 6C 6F")]
    [InlineData(SendEncoding.Json, "{\"a\":1}", "7B 22 61 22 3A 31 7D")]
    [InlineData(SendEncoding.Base64, "AQID", "01 02 03")]
    [InlineData(SendEncoding.Hex, "AA 55", "AA 55")]
    public void TextEncodings_ProduceExpectedBytes(SendEncoding encoding, string input, string expectedHex)
    {
        byte[]? bytes = PayloadEncoder.Encode(encoding, input, out string? error);

        Assert.Null(error);
        Assert.NotNull(bytes);
        Assert.Equal(expectedHex, Hex(bytes!));
    }

    [Fact]
    public void Cbor_EncodesJsonObject()
    {
        byte[]? bytes = PayloadEncoder.Encode(SendEncoding.Cbor, "{\"a\":1,\"b\":\"hi\"}", out string? error);

        Assert.Null(error);
        Assert.Equal("A2 61 61 01 61 62 62 68 69", Hex(bytes!));
    }

    [Fact]
    public void MsgPack_EncodesJsonObject()
    {
        byte[]? bytes = PayloadEncoder.Encode(SendEncoding.MsgPack, "{\"a\":1,\"b\":\"hi\"}", out string? error);

        Assert.Null(error);
        Assert.Equal("82 A1 61 01 A1 62 A2 68 69", Hex(bytes!));
    }

    [Fact]
    public void CborAndMsgPack_EncodeNegativeNumbersAndFloat()
    {
        const string json = "{\"v\":-2,\"f\":1.5}";

        byte[]? cbor = PayloadEncoder.Encode(SendEncoding.Cbor, json, out string? cborError);
        byte[]? msgpack = PayloadEncoder.Encode(SendEncoding.MsgPack, json, out string? packError);

        Assert.Null(cborError);
        Assert.Null(packError);
        Assert.Contains((byte)0x21, cbor!); // CBOR -2
        Assert.Contains((byte)0xFB, cbor!); // CBOR float64
        Assert.Contains((byte)0xFE, msgpack!); // msgpack negative fixint -2
        Assert.Contains((byte)0xCB, msgpack!); // msgpack float64
    }

    [Theory]
    [InlineData(SendEncoding.Json, "not-json")]
    [InlineData(SendEncoding.Cbor, "{bad")]
    [InlineData(SendEncoding.MsgPack, "")]
    [InlineData(SendEncoding.Base64, "!!!")]
    [InlineData(SendEncoding.Hex, "ABC")]
    public void InvalidInput_ReturnsError(SendEncoding encoding, string input)
    {
        Assert.Null(PayloadEncoder.Encode(encoding, input, out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public async Task SendPanel_UsesSelectedEncoding()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        var panel = new SendPanelViewModel(manager)
        {
            Encoding = SendEncoding.MsgPack,
            Input = "{\"k\":1}",
        };

        Assert.Equal("81 A1 6B 01", Hex(panel.ParsePayload()!));
        Assert.Equal(6, panel.Encodings.Count);
        panel.Dispose();
    }

    [Fact]
    public async Task SessionConfig_MqttServerType_UpdatesDefaultPortAndBuildConfig()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        var vm = new SessionConfigViewModel(manager)
        {
            Kind = ConnectionKind.Mqtt,
        };

        vm.MqttServerTypeText = "mqtts://";
        Assert.Equal(8883, vm.PortNumber);
        Assert.Equal("mqtts://", vm.BuildConfig().MqttServerType.Scheme());

        vm.MqttServerTypeText = "wss://";
        Assert.Equal(8084, vm.PortNumber);
        Assert.True(vm.IsMqttWebSocket);
        Assert.Equal($"wss://{vm.Host}:8084/serialx/rx", vm.BuildConfig().BuildTransport(1).Id);
    }

    [Fact]
    public async Task TabBar_AddSessionCommand_CreatesClosedSession()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        var tabs = new SessionTabBarViewModel(manager);
        tabs.Refresh();

        tabs.AddSessionCommand.Execute(null);
        tabs.Refresh();

        Assert.Single(manager.Sessions);
        Assert.Single(tabs.Tabs);
        Assert.Equal(TransportState.Closed, manager.Sessions[0].State);
        Assert.Equal(manager.Sessions[0].Id, tabs.Tabs[0].Id);
    }

    [Fact]
    public async Task TabBar_SelectClosedSession_BacksOutAndUpdatesName()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        var tabs = new SessionTabBarViewModel(manager);

        SessionHandle first = manager.CreateClosedSession(new SessionConfigModel { Name = "旧会话" });
        manager.CreateClosedSession(new SessionConfigModel { Name = "新会话" });
        tabs.Refresh();

        tabs.SelectCommand.Execute(tabs.Tabs.Single(t => t.Id == first.Id));
        tabs.Refresh();

        Assert.Equal(first.Id, manager.ActiveSessionId);
        Assert.Equal(first.Id, tabs.SelectedId);
        Assert.Equal($"{first.Id}:旧会话", tabs.Tabs.Single(t => t.Id == first.Id).DisplayText);
        Assert.True(tabs.Tabs.Single(t => t.Id == first.Id).IsSelected);
    }

    [Fact]
    public async Task TabBar_Refresh_SyncsRenamedSession()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        var tabs = new SessionTabBarViewModel(manager);
        SessionHandle handle = manager.CreateClosedSession(new SessionConfigModel
        {
            Name = "原名称",
            Kind = ConnectionKind.Loopback,
        });
        tabs.Refresh();

        await manager.ReopenAsync(handle.Id, new SessionConfigModel
        {
            Name = "改名后",
            Kind = ConnectionKind.Loopback,
        }, TestContext.Current.CancellationToken);
        tabs.Refresh();

        Assert.Equal($"{handle.Id}:改名后", tabs.Tabs.Single(t => t.Id == handle.Id).DisplayText);
    }

    [Fact]
    public async Task ReceiveDecoding_AllSixEncodings()
    {
        const string json = "{\"a\":1,\"b\":\"hi\"}";
        byte[] cbor = PayloadEncoder.Encode(SendEncoding.Cbor, json, out string? cborError)!;
        byte[] msgpack = PayloadEncoder.Encode(SendEncoding.MsgPack, json, out string? packError)!;
        Assert.Null(cborError);
        Assert.Null(packError);

        Assert.Equal("A2 61 61 01", PayloadDecoder.Decode(SendEncoding.Hex, new byte[] { 0xA2, 0x61, 0x61, 0x01 }));
        Assert.Equal("hello", PayloadDecoder.Decode(SendEncoding.Plaintext, Encoding.UTF8.GetBytes("hello")));
        Assert.Contains("\"a\": 1", PayloadDecoder.Decode(SendEncoding.Json, Encoding.UTF8.GetBytes(json)));
        Assert.Equal("AQID", PayloadDecoder.Decode(SendEncoding.Base64, new byte[] { 0x01, 0x02, 0x03 }));
        Assert.Equal("{\"a\": 1, \"b\": \"hi\"}", PayloadDecoder.Decode(SendEncoding.Cbor, cbor));
        Assert.Equal("{\"a\": 1, \"b\": \"hi\"}", PayloadDecoder.Decode(SendEncoding.MsgPack, msgpack));

        var row = new FrameRowModel(1, 0, 1, "Rx", cbor.Length, 0, cbor, displayEncoding: SendEncoding.Cbor);
        Assert.Equal("{\"a\": 1, \"b\": \"hi\"}", row.Preview);
    }

    [Fact]
    public async Task MqttPublishTopic_RuntimeUpdateFromSendPanel()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        var panel = new SendPanelViewModel(manager);
        SessionHandle handle = manager.CreateClosedSession(new SessionConfigModel
        {
            Kind = ConnectionKind.Mqtt,
            Name = "mqtt",
            MqttPublishTopic = "n/tx/initial",
        });
        manager.SetActiveSession(handle.Id);

        Assert.True(panel.IsMqttTarget);
        Assert.Equal("n/tx/initial", panel.MqttPublishTopic);

        panel.MqttPublishTopic = "n/tx/changed";
        Assert.Equal("n/tx/changed", manager.GetPublishTopic(handle.Id));
        Assert.Equal("n/tx/changed", handle.Config.MqttPublishTopic);
        panel.Dispose();
    }

    [Fact]
    public async Task MqttPublishQos_RuntimeUpdateFromSendPanel()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        var panel = new SendPanelViewModel(manager);
        SessionHandle handle = manager.CreateClosedSession(new SessionConfigModel
        {
            Kind = ConnectionKind.Mqtt,
            Name = "mqtt",
            MqttQos = 2,
        });
        manager.SetActiveSession(handle.Id);

        Assert.True(panel.IsMqttTarget);
        Assert.Equal(2, panel.MqttPublishQos);
        Assert.Equal("2 仅一次", panel.SelectedMqttQosOption.ToString());

        panel.SelectedMqttQosOption = MqttQosOption.FromValue(0);
        Assert.Equal(0, panel.MqttPublishQos);
        Assert.Equal(0, manager.GetPublishQos(handle.Id));
        Assert.Equal(0, handle.Config.MqttPublishQos);
        Assert.Equal("0 最多一次", panel.SelectedMqttQosOption.ToString());
        Assert.Equal("1 至少一次", MqttQosOption.FromValue(1).ToString());

        Assert.Equal(["0 最多一次", "1 至少一次", "2 仅一次"],
            MqttQosOption.Options.Select(o => o.ToString()).ToArray());
        panel.Dispose();
    }

    [Fact]
    public async Task SessionManager_PausePropagatesToAllSessions()
    {
        await using var manager = new SessionManager(_ => { }, _ => { });
        SessionHandle first = manager.CreateClosedSession(new SessionConfigModel { Name = "first" });
        SessionHandle second = manager.CreateClosedSession(new SessionConfigModel { Name = "second" });

        manager.IsPaused = true;
        Assert.True(first.Session.IsPaused);
        Assert.True(second.Session.IsPaused);

        SessionHandle third = manager.CreateClosedSession(new SessionConfigModel { Name = "third" });
        Assert.True(third.Session.IsPaused);

        manager.IsPaused = false;
        Assert.False(first.Session.IsPaused);
        Assert.False(second.Session.IsPaused);
        Assert.False(third.Session.IsPaused);
    }

    [Fact]
    public void CsvExport_MatchesDisplayPreviewWithEscaping()
    {
        var vm = new TimelineViewModel { ReceiveEncoding = SendEncoding.Plaintext };
        try
        {
            byte[] json = Encoding.UTF8.GetBytes("{\"a\":1,\"b\":\"x,y\"}");
            vm.PushFrame(new Frame(1, 2, Direction.Rx, FrameFlags.None, json));
            typeof(TimelineViewModel).GetMethod("OnRefresh",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(vm, new object?[] { null, EventArgs.Empty });

            string csv = vm.BuildCsv();
            Assert.StartsWith("#,时间,会话,方向,间隔,字节,内容", csv, StringComparison.Ordinal);
            Assert.Contains("\"{\"\"a\"\":1,\"\"b\"\":\"\"x,y\"\"}\"", csv, StringComparison.Ordinal);
            Assert.DoesNotContain("payload_hex", csv, StringComparison.Ordinal);
        }
        finally
        {
            vm.Dispose();
        }
    }
}
