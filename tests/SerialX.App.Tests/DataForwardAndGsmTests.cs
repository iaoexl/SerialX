using System.Net;
using SerialX.App.Models;
using SerialX.App.ViewModels;
using SerialX.Core;
using SerialX.Core.Framing;
using SerialX.Core.Transport;
using Xunit;

#pragma warning disable xUnit1051

namespace SerialX.App.Tests;

public sealed class DataForwardAndGsmTests
{
    [Fact]
    public async Task DataForward_ForwardsBytesInBothDirections()
    {
        var aggregator = new SessionTimelineAggregator(capacity: 64);
        var manager = new SessionManager(s => aggregator.Register(s), s => aggregator.Unregister(s));

        SessionHandle h1 = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.Udp,
            Name = "s1",
            BindAddress = "127.0.0.1",
            Host = "127.0.0.1",
            PortNumber = 19101,
            RemotePort = 19102,
            FramerKind = FramerKind.FixedLength,
            FrameLength = 2,
        });
        SessionHandle h2 = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.Udp,
            Name = "s2",
            BindAddress = "127.0.0.1",
            Host = "127.0.0.1",
            PortNumber = 19102,
            RemotePort = 19101,
            FramerKind = FramerKind.FixedLength,
            FrameLength = 2,
        });
        await using var sender1 = new UdpTransport(
            new IPEndPoint(IPAddress.Loopback, 19103),
            new IPEndPoint(IPAddress.Loopback, 19101));
        await using var sender2 = new UdpTransport(
            new IPEndPoint(IPAddress.Loopback, 19104),
            new IPEndPoint(IPAddress.Loopback, 19102));
        await sender1.OpenAsync();
        await sender2.OpenAsync();

        var vm = new DataForwardViewModel(manager);
        try
        {
            vm.SourceId = h1.Id;
            vm.TargetId = h2.Id;
            vm.StartCommand.Execute(null);
            Assert.True(vm.IsRunning);

            await sender1.WriteAsync(new byte[] { 0xAA, 0xBB });
            await sender2.WriteAsync(new byte[] { 0xCC, 0xDD });

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while ((vm.ForwardedCount < 2 || vm.ReverseCount < 2) && !timeout.IsCancellationRequested)
                await Task.Delay(10, timeout.Token);

            Assert.True(vm.ForwardedCount >= 2);
            Assert.True(vm.ReverseCount >= 2);

            vm.StopCommand.Execute(null);
            Assert.False(vm.IsRunning);
        }
        finally
        {
            vm.Dispose();
            await manager.DisposeAsync();
            await aggregator.DisposeAsync();
        }
    }

    [Fact]
    public void GsmCommands_AllTemplatesHaveHelpText()
    {
        Assert.Equal(24, GsmCommands.TextCommands.Count);
        Assert.All(GsmCommands.TextCommands, command =>
        {
            Assert.False(string.IsNullOrWhiteSpace(command.Name));
            Assert.False(string.IsNullOrWhiteSpace(command.Command));
            Assert.False(string.IsNullOrWhiteSpace(command.Help));
        });

        AtCommandTemplate moduleId = Assert.Single(
            GsmCommands.TextCommands, command => command.Name == "查询模块标识");
        Assert.Equal("AT+CGMI\r\n", moduleId.Command);
        Assert.Contains("AT+CGMI", moduleId.Help);
    }

    [Fact]
    public void GsmCommands_TextSms_HasExpectedFormat()
    {
        string command = GsmCommands.BuildTextSms("13800138000", "Hi");
        Assert.Equal("AT+CMGS=\"13800138000\"\rHi\u001A", command);
    }

    [Fact]
    public void GsmCommands_Ucs2Pdu_MatchesKnownVector()
    {
        (int cpLength, string pdu) = GsmCommands.BuildUcs2Pdu("+8613800138000", "Hi");

        // 号码 8613800138000 → BCD 交换 683108108300F0；UCS-2 "Hi" = 00480069
        Assert.Equal(19, cpLength);
        Assert.StartsWith("0001000E91683108108300F00008", pdu);
        Assert.EndsWith("00480069", pdu);
    }

    [Fact]
    public void GsmTestViewModel_Generate_SetsCommandWithoutThrowing()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var vm = new GsmTestViewModel(manager)
        {
            PhoneNumber = "13800138000",
            Text = "测试",
            UsePdu = true,
        };

        vm.GenerateCommand.Execute(null);

        Assert.StartsWith("AT+CMGF=0", vm.GeneratedCommand);
        Assert.Contains("AT+CMGS=", vm.GeneratedCommand);
        Assert.Equal(string.Empty, vm.StatusMessage);
    }
}
