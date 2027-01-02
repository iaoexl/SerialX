using System.Reflection;
using SerialX.App.Models;
using SerialX.App.ViewModels;
using SerialX.Core;
using SerialX.Core.Framing;
using SerialX.Core.Recorder;
using SerialX.Core.Transport;
using Xunit;

#pragma warning disable xUnit1030

#pragma warning disable xUnit1051

namespace SerialX.App.Tests;

public sealed class SessionWorkspaceTests
{
    [Fact]
    public async Task SessionManager_CreateOpenSendClose_ReleasesAllReferences()
    {
        var aggregator = new SessionTimelineAggregator(capacity: 64);
        var sessions = new List<Session>();
        var manager = new SessionManager(
            session =>
            {
                sessions.Add(session);
                aggregator.Register(session);
            },
            session =>
            {
                sessions.Remove(session);
                aggregator.Unregister(session);
            });

        SessionHandle handle = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.Loopback,
            Name = "loop",
            FramerKind = FramerKind.FixedLength,
            FrameLength = 2,
        });

        Assert.Equal(TransportState.Open, handle.State);
        Assert.Single(manager.Sessions);
        Assert.Single(sessions);
        Assert.Equal(1, aggregator.RegisteredCount);

        int written = await manager.SendAsync(handle.Id, new byte[] { 1, 2 });
        Assert.Equal(2, written);
        Assert.Equal(2, handle.TxCount);

        await manager.RemoveAsync(handle.Id);
        Assert.Empty(manager.Sessions);
        Assert.Empty(sessions);
        Assert.Equal(0, aggregator.RegisteredCount);

        await manager.DisposeAsync();
        await aggregator.DisposeAsync();
    }

    [Fact]
    public async Task TcpServerSession_ExternalClientBytes_ReachTimelineAggregator()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var aggregator = new SessionTimelineAggregator(capacity: 64);
        var manager = new SessionManager(
            aggregator.Register,
            aggregator.Unregister);

        SessionHandle handle = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.TcpServer,
            Name = "server",
            BindAddress = System.Net.IPAddress.Loopback.ToString(),
            PortNumber = 0,
            FramerKind = FramerKind.FixedLength,
            FrameLength = 3,
        }, cts.Token);

        try
        {
            int port = ((TcpServerTransport)handle.Transport).Port;
            Assert.NotEqual(0, port);

            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(System.Net.IPAddress.Loopback, port, cts.Token);
            await client.GetStream().WriteAsync(new byte[] { 0x11, 0x22, 0x33 }, cts.Token);

            Frame frame = await aggregator.Reader.ReadAsync(cts.Token);
            Assert.Equal(handle.Id, frame.SessionId);
            Assert.Equal(Direction.Rx, frame.Direction);
            Assert.Equal(new byte[] { 0x11, 0x22, 0x33 }, frame.Payload.ToArray());
        }
        finally
        {
            await manager.DisposeAsync();
            await aggregator.DisposeAsync();
        }
    }

    [Fact]
    public async Task TcpServerSession_DefaultIdleFramer_EmitsRxFrame()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var aggregator = new SessionTimelineAggregator(capacity: 64);
        var manager = new SessionManager(aggregator.Register, aggregator.Unregister);

        SessionHandle handle = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.TcpServer,
            Name = "server-idle",
            BindAddress = System.Net.IPAddress.Loopback.ToString(),
            PortNumber = 0,
        }, cts.Token);

        try
        {
            int port = ((TcpServerTransport)handle.Transport).Port;
            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(System.Net.IPAddress.Loopback, port, cts.Token);
            await client.GetStream().WriteAsync(new byte[] { 0xAA, 0x55 }, cts.Token);

            Frame frame = await aggregator.Reader.ReadAsync(cts.Token);
            Assert.Equal(new byte[] { 0xAA, 0x55 }, frame.Payload.ToArray());
        }
        finally
        {
            await manager.DisposeAsync();
            await aggregator.DisposeAsync();
        }
    }

    [Fact]
    public async Task TcpServerSession_ExternalBytes_AppearInTimelineRows()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var vm = new MainWindowViewModel();
        try
        {
            SessionHandle handle = await vm.SessionManager.CreateAsync(new SessionConfigModel
            {
                Kind = ConnectionKind.TcpServer,
                Name = "server-ui",
                BindAddress = System.Net.IPAddress.Loopback.ToString(),
                PortNumber = 0,
            }, cts.Token);

            int port = ((TcpServerTransport)handle.Transport).Port;
            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(System.Net.IPAddress.Loopback, port, cts.Token);
            await client.GetStream().WriteAsync(new byte[] { 0xDE, 0xAD }, cts.Token);

            MethodInfo refresh = typeof(TimelineViewModel).GetMethod("OnRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!;
            for (int i = 0; i < 40 && vm.Timeline.Rows.All(row => row.PayloadHex != "DE AD"); i++)
            {
                refresh.Invoke(vm.Timeline, new object?[] { null, EventArgs.Empty });
                await Task.Delay(25, cts.Token);
            }

            Assert.Contains(vm.Timeline.Rows, row =>
                row.PayloadHex == "DE AD" && row.Direction == "Rx" && row.SessionId == handle.Id);
        }
        finally
        {
            await vm.DisposeAsync();
        }
    }

    [Fact]
    public async Task TcpServerAndTcpClientSessions_ExchangeFramesBothWays()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var aggregator = new SessionTimelineAggregator(capacity: 256);
        var manager = new SessionManager(aggregator.Register, aggregator.Unregister);
        var atServer = System.Threading.Channels.Channel.CreateUnbounded<Frame>();
        var atClient = System.Threading.Channels.Channel.CreateUnbounded<Frame>();

        SessionHandle server = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.TcpServer,
            Name = "server",
            BindAddress = System.Net.IPAddress.Loopback.ToString(),
            PortNumber = 0,
            FramerKind = FramerKind.FixedLength,
            FrameLength = 1,
        }, cts.Token);

        int port = ((TcpServerTransport)server.Transport).Port;
        SessionHandle client = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.TcpClient,
            Name = "client",
            Host = System.Net.IPAddress.Loopback.ToString(),
            PortNumber = port,
            ReconnectEnabled = false,
            FramerKind = FramerKind.FixedLength,
            FrameLength = 1,
        }, cts.Token);

        using var serverSub = server.Session.OnFrame(f => atServer.Writer.TryWrite(f));
        using var clientSub = client.Session.OnFrame(f => atClient.Writer.TryWrite(f));

        try
        {
            await manager.SendAsync(client.Id, new byte[] { 0xAB }, cts.Token);
            Frame receivedByServer = await atServer.Reader.ReadAsync(cts.Token);
            Assert.Equal((byte)0xAB, receivedByServer.Payload.Span[0]);

            await manager.SendAsync(server.Id, new byte[] { 0xCD }, cts.Token);
            Frame receivedByClient = await atClient.Reader.ReadAsync(cts.Token);
            Assert.Equal((byte)0xCD, receivedByClient.Payload.Span[0]);
        }
        finally
        {
            await manager.DisposeAsync();
            await aggregator.DisposeAsync();
        }
    }

    [Fact]
    public async Task TcpServerAndClient_ViaMainWindow_BothDirectionsAppearInTimeline()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var vm = new MainWindowViewModel();
        try
        {
            SessionHandle server = await vm.SessionManager.CreateAsync(new SessionConfigModel
            {
                Kind = ConnectionKind.TcpServer,
                Name = "srv",
                BindAddress = System.Net.IPAddress.Loopback.ToString(),
                PortNumber = 0,
                FramerKind = FramerKind.FixedLength,
                FrameLength = 1,
            }, cts.Token);
            int port = ((TcpServerTransport)server.Transport).Port;

            SessionHandle client = await vm.SessionManager.CreateAsync(new SessionConfigModel
            {
                Kind = ConnectionKind.TcpClient,
                Name = "cli",
                Host = System.Net.IPAddress.Loopback.ToString(),
                PortNumber = port,
                ReconnectEnabled = false,
                FramerKind = FramerKind.FixedLength,
                FrameLength = 1,
            }, cts.Token);

            MethodInfo refresh = typeof(TimelineViewModel).GetMethod("OnRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!;

            await vm.SessionManager.SendAsync(client.Id, new byte[] { 0xA1 }, cts.Token);
            await WaitForRow(vm, refresh, row => row.SessionId == server.Id && row.Direction == "Rx" && row.PayloadHex == "A1", cts.Token);

            await vm.SessionManager.SendAsync(server.Id, new byte[] { 0xB2 }, cts.Token);
            await WaitForRow(vm, refresh, row => row.SessionId == client.Id && row.Direction == "Rx" && row.PayloadHex == "B2", cts.Token);
        }
        finally
        {
            await vm.DisposeAsync();
        }
    }

    private static async Task WaitForRow(
        MainWindowViewModel vm,
        MethodInfo refresh,
        Func<FrameRowModel, bool> predicate,
        CancellationToken cancellationToken)
    {
        for (int i = 0; i < 60; i++)
        {
            refresh.Invoke(vm.Timeline, new object?[] { null, EventArgs.Empty });
            if (vm.Timeline.Rows.Any(predicate))
                return;
            await Task.Delay(25, cancellationToken);
        }

        Assert.Fail("等待时间轴出现目标帧超时。");
    }

    [Fact]
    public async Task UserSetup_ServerBindAllClientLoopback_ModbusFrameReachesServer()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var aggregator = new SessionTimelineAggregator(capacity: 256);
        var manager = new SessionManager(aggregator.Register, aggregator.Unregister);
        var atServer = System.Threading.Channels.Channel.CreateUnbounded<Frame>();

        int port = 19009;
        SessionHandle server = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.TcpServer,
            Name = "srv",
            BindAddress = System.Net.IPAddress.Any.ToString(),
            PortNumber = port,
            FramerKind = FramerKind.Idle,
            GapMs = 20,
        }, cts.Token);

        SessionHandle client = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.TcpClient,
            Name = "cli",
            Host = System.Net.IPAddress.Loopback.ToString(),
            PortNumber = port,
            ReconnectEnabled = true,
            ReconnectMaxAttempts = 0,
            FramerKind = FramerKind.Idle,
            GapMs = 20,
        }, cts.Token);

        using var serverSub = server.Session.OnFrame(f => atServer.Writer.TryWrite(f));
        try
        {
            byte[] modbus = [0x01, 0x03, 0x00, 0x00, 0x00, 0x01, 0x84, 0x0A];
            await manager.SendAsync(client.Id, modbus, cts.Token);
            Frame frame = await atServer.Reader.ReadAsync(cts.Token);
            Assert.Equal(modbus, frame.Payload.ToArray());
        }
        finally
        {
            await manager.DisposeAsync();
            await aggregator.DisposeAsync();
        }
    }

    [Fact]
    public async Task SessionConfig_OpenAndClose_TrackCurrentSession()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var config = new SessionConfigViewModel(manager);
        try
        {
            config.Kind = ConnectionKind.Loopback;
            config.Name = "open-close";
            await config.OpenSessionCommand.ExecuteAsync(null);

            Assert.NotNull(config.CurrentSessionId);
            Assert.True(config.CanCloseSession);
            Assert.Single(manager.Sessions);

            await config.CloseSessionCommand.ExecuteAsync(null);

            Assert.NotNull(config.CurrentSessionId);
            Assert.False(config.CanCloseSession);
            Assert.Single(manager.Sessions);
            Assert.Equal(TransportState.Closed, manager.Sessions[0].State);
            Assert.Contains("标签与配置已保留", config.StatusMessage);
        }
        finally
        {
            await manager.DisposeAsync();
        }
    }

    [Fact]
    public async Task SessionManager_CloseSession_KeepsTabAndConfigEditable()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var tabs = new SessionTabBarViewModel(manager);
        try
        {
            SessionHandle handle = await manager.CreateAsync(new SessionConfigModel
            {
                Kind = ConnectionKind.Loopback,
                Name = "keep-tab",
            });

            await manager.CloseSessionAsync(handle.Id);

            SessionTabViewModel tab = Assert.Single(tabs.Tabs);
            Assert.Equal(handle.Id, tab.Id);
            Assert.Equal(TransportState.Closed, tab.State);
            Assert.Single(manager.Sessions);
            Assert.Null(manager.ActiveSessionId);
            Assert.Equal("keep-tab", handle.Config.Name);
        }
        finally
        {
            await manager.DisposeAsync();
        }
    }

    [Fact]
    public async Task SessionManager_FailedCreate_DoesNotConsumeSessionId()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => manager.CreateAsync(new SessionConfigModel
            {
                Kind = ConnectionKind.TcpClient,
                Host = string.Empty,
                Name = "invalid",
            }).AsTask());

            SessionHandle first = await manager.CreateAsync(new SessionConfigModel
            {
                Kind = ConnectionKind.Loopback,
                Name = "第一会话",
            });

            Assert.Equal(1, first.Id);
            SessionHandle second = await manager.CreateAsync(new SessionConfigModel
            {
                Kind = ConnectionKind.Loopback,
                Name = "第二会话",
            });
            Assert.Equal(2, second.Id);
        }
        finally
        {
            await manager.DisposeAsync();
        }
    }

    [Fact]
    public async Task SessionConfig_Reopen_ReusesClosedTabAndId()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var tabs = new SessionTabBarViewModel(manager);
        var config = new SessionConfigViewModel(manager)
        {
            Kind = ConnectionKind.Loopback,
            Name = "reopen",
        };

        await config.OpenSessionCommand.ExecuteAsync(null);
        ushort id = config.CurrentSessionId!.Value;
        await config.CloseSessionCommand.ExecuteAsync(null);

        config.Name = "reopened";
        await config.OpenSessionCommand.ExecuteAsync(null);

        Assert.Equal(id, config.CurrentSessionId);
        Assert.Single(manager.Sessions);
        Assert.Single(tabs.Tabs);
        Assert.Equal(TransportState.Open, manager.Sessions[0].State);
        Assert.Equal("reopened", manager.Sessions[0].Name);
        Assert.Contains($"已打开会话 {id}:reopened", config.StatusMessage);

        await manager.DisposeAsync();
    }

    [Fact]
    public void SessionOption_Label_UsesIdAndName()
    {
        var option = new SessionOption(1, "新会话");
        Assert.Equal("1:新会话", option.ToString());
        Assert.Equal(1, (ushort)option);
    }

    [Fact]
    public async Task SendPanel_Targets_ShowIdAndName()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var panel = new SendPanelViewModel(manager);
        try
        {
            await manager.CreateAsync(new SessionConfigModel
            {
                Kind = ConnectionKind.Loopback,
                Name = "新会话",
            });

            SessionOption option = Assert.Single(panel.Targets);
            Assert.Equal("1:新会话", option.ToString());
            Assert.Equal((ushort)1, panel.TargetId);
            Assert.Equal(option, panel.SelectedTarget);
        }
        finally
        {
            await manager.DisposeAsync();
            panel.Dispose();
        }
    }

    [Fact]
    public async Task SessionTab_DisplayText_UsesIdAndName()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var tabs = new SessionTabBarViewModel(manager);
        try
        {
            SessionHandle handle = await manager.CreateAsync(new SessionConfigModel
            {
                Kind = ConnectionKind.Loopback,
                Name = "新会话",
            });

            SessionTabViewModel tab = Assert.Single(tabs.Tabs);
            Assert.Equal($"{handle.Id}:新会话", tab.DisplayText);
        }
        finally
        {
            await manager.DisposeAsync();
        }
    }

    [Fact]
    public async Task MainWindowViewModel_TwoSessions_AreIsolatedAndStatusReflectsCounts()
    {
        var vm = new MainWindowViewModel();
        try
        {
            for (ushort i = 0; i < 2; i++)
            {
                await vm.SessionManager.CreateAsync(new SessionConfigModel
                {
                    Kind = ConnectionKind.Loopback,
                    Name = $"s{i}",
                    FramerKind = FramerKind.FixedLength,
                    FrameLength = 1,
                });
            }

            Assert.Equal(2, vm.SessionManager.Sessions.Count);
            Assert.Equal(2, vm.Tabs.Tabs.Count);
            Assert.Equal(2, vm.ActiveSessionCount);

            vm.Tabs.SelectCommand.Execute(vm.Tabs.Tabs[0]);
            Assert.Equal(vm.Tabs.Tabs[0].Id, vm.Tabs.SelectedId);

            ushort target = vm.SessionManager.Sessions[1].Id;
            await vm.SessionManager.SendAsync(target, new byte[] { 0xAB });
            Assert.Equal(1, vm.SessionManager.Sessions[1].TxCount);
            Assert.Equal(0, vm.SessionManager.Sessions[0].TxCount);

            Assert.Contains("会话 2/2", vm.StatusText);
        }
        finally
        {
            await vm.DisposeAsync();
        }
    }

    [Fact]
    public async Task SendPanel_HexAndAscii_ProduceExpectedBytes()
    {
        var aggregator = new SessionTimelineAggregator(capacity: 16);
        var manager = new SessionManager(_ => { }, _ => { });
        var panel = new SendPanelViewModel(manager);

        SessionHandle handle = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.Loopback,
            Name = "send",
            FramerKind = FramerKind.FixedLength,
            FrameLength = 1,
        });
        Assert.Equal(handle.Id, panel.TargetId);

        panel.Input = "AA 55";
        panel.IsHex = true;
        await panel.SendOnceCommand.ExecuteAsync(null);
        Assert.Equal(2, handle.TxCount);

        panel.Input = "A";
        panel.IsHex = false;
        await panel.SendOnceCommand.ExecuteAsync(null);
        Assert.Equal(3, handle.TxCount);

        panel.Dispose();
        await manager.DisposeAsync();
        await aggregator.DisposeAsync();
    }

    [Fact]
    public async Task SessionManager_Send_PublishesTxFrame()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var frames = new List<Frame>();
        manager.FrameSent += frame => frames.Add(frame);

        SessionHandle handle = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.Loopback,
            Name = "tx",
            FramerKind = FramerKind.FixedLength,
            FrameLength = 2,
        });

        await manager.SendAsync(handle.Id, new byte[] { 0x01, 0x02 });

        Frame sent = Assert.Single(frames);
        Assert.Equal(Direction.Tx, sent.Direction);
        Assert.Equal(handle.Id, sent.SessionId);
        Assert.Equal(new byte[] { 0x01, 0x02 }, sent.Payload.ToArray());
        Assert.True(sent.TsNs > 0);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task MainWindowViewModel_SentBytes_AppearInTimelineAsTx()
    {
        var vm = new MainWindowViewModel();
        try
        {
            SessionHandle handle = await vm.SessionManager.CreateAsync(new SessionConfigModel
            {
                Kind = ConnectionKind.Loopback,
                Name = "timeline-tx",
                FramerKind = FramerKind.FixedLength,
                FrameLength = 1,
            });

            await vm.SessionManager.SendAsync(handle.Id, new byte[] { 0xAB });

            MethodInfo? refresh = typeof(TimelineViewModel).GetMethod(
                "OnRefresh",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(refresh);
            refresh!.Invoke(vm.Timeline, new object?[] { null, EventArgs.Empty });

            Assert.Contains(vm.Timeline.Rows, row =>
                row.Direction == "Tx" &&
                row.SessionId == handle.Id &&
                row.Payload.SequenceEqual(new byte[] { 0xAB }));
        }
        finally
        {
            await vm.DisposeAsync();
        }
    }

    [Fact]
    public void SessionConfig_SelectMqtt_UsesDefaultPort1883()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var vm = new SessionConfigViewModel(manager);

        vm.Kind = ConnectionKind.Mqtt;
        Assert.Equal(1883, vm.PortNumber);

        vm.Kind = ConnectionKind.TcpClient;
        Assert.Equal(9000, vm.PortNumber);
    }

    [Fact]
    public void SessionConfig_MqttBuildsMqttTransport()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var vm = new SessionConfigViewModel(manager)
        {
            Kind = ConnectionKind.Mqtt,
            Host = "broker.local",
            PortNumber = 1883,
            MqttPublishTopic = "serialx/tx",
            MqttSubscribeTopic = "serialx/rx",
            MqttQos = 2,
        };

        SessionConfigModel config = vm.BuildConfig();
        var transport = Assert.IsType<MqttTransport>(config.BuildTransport(9));

        Assert.Equal("mqtt://broker.local:1883/serialx/rx", transport.Id);
    }

    [Fact]
    public void SessionConfig_MqttAllowsEmptyTopics()
    {
        var vm = new SessionConfigViewModel(new SessionManager(_ => { }, _ => { }))
        {
            Kind = ConnectionKind.Mqtt,
            Host = "broker.local",
            PortNumber = 1883,
            MqttPublishTopic = "",
            MqttSubscribeTopic = "",
        };

        var transport = Assert.IsType<MqttTransport>(vm.BuildConfig().BuildTransport(10));
        Assert.Equal("mqtt://broker.local:1883/(无订阅)", transport.Id);
    }

    [Fact]
    public async Task SessionTabBar_ReflectsStateAndCountsOnCreateAndSend()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var tabs = new SessionTabBarViewModel(manager);

        SessionHandle handle = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.Loopback,
            Name = "tab",
            FramerKind = FramerKind.FixedLength,
            FrameLength = 2,
        });

        SessionTabViewModel tab = Assert.Single(tabs.Tabs);
        Assert.Equal(handle.Id, tab.Id);
        Assert.Equal(TransportState.Open, tab.State);
        Assert.Equal(0, tab.RxCount);
        Assert.Equal(0, tab.TxCount);

        await manager.SendAsync(handle.Id, new byte[] { 1, 2 });

        Assert.Equal(2, tab.TxCount);
        Assert.Equal(handle.Id, tabs.SelectedId);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task SessionTabBar_Refresh_ShowsFaultedState()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var tabs = new SessionTabBarViewModel(manager);

        SessionHandle handle = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.Loopback,
            Name = "faulted",
            FramerKind = FramerKind.FixedLength,
            FrameLength = 1,
        });

        FieldInfo? errorField = typeof(SerialX.Core.Session).GetField(
            "_readLoopError",
            BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(errorField);
        errorField!.SetValue(handle.Session, new IOException("test fault"));

        tabs.Refresh();
        SessionTabViewModel tab = Assert.Single(tabs.Tabs);
        Assert.True(tab.IsFaulted);
        Assert.Equal("#E81123", tab.StateColor);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task SessionTabBar_BackgroundActivity_PostsToCapturedContext()
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        var context = new RecordingSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var manager = new SessionManager(_ => { }, _ => { });
            var tabs = new SessionTabBarViewModel(manager);

            SessionHandle handle = await manager.CreateAsync(new SessionConfigModel
            {
                Kind = ConnectionKind.Loopback,
                Name = "dispatch",
                FramerKind = FramerKind.FixedLength,
                FrameLength = 1,
            }).ConfigureAwait(false);

            int before = Volatile.Read(ref context.PostCount);
            await Task.Run(async () => await manager.SendAsync(handle.Id, new byte[] { 1 })).ConfigureAwait(false);

            Assert.True(Volatile.Read(ref context.PostCount) > before);
            await manager.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public async Task SessionTabBar_HighFrequencyActivity_CoalescesUiPosts()
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        var context = new RecordingSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var manager = new SessionManager(_ => { }, _ => { });
            var tabs = new SessionTabBarViewModel(manager);

            await manager.CreateAsync(new SessionConfigModel
            {
                Kind = ConnectionKind.Loopback,
                Name = "coalesce",
                FramerKind = FramerKind.FixedLength,
                FrameLength = 1,
            }).ConfigureAwait(false);

            context.Drain();
            int before = Volatile.Read(ref context.PostCount);

            FieldInfo eventField = typeof(SessionManager).GetField(
                "SessionActivityChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var handler = (EventHandler?)eventField.GetValue(manager);
            Assert.NotNull(handler);

            await Task.Run(() =>
            {
                for (int i = 0; i < 200; i++)
                    handler.Invoke(manager, EventArgs.Empty);
            }).ConfigureAwait(false);

            Assert.Equal(1, Volatile.Read(ref context.PostCount) - before);
            await manager.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public async Task SessionTabBar_CoalescedRefresh_ReadsFinalCounts()
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        var context = new RecordingSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var manager = new SessionManager(_ => { }, _ => { });
            var tabs = new SessionTabBarViewModel(manager);

            SessionHandle handle = await manager.CreateAsync(new SessionConfigModel
            {
                Kind = ConnectionKind.Loopback,
                Name = "final-counts",
                FramerKind = FramerKind.FixedLength,
                FrameLength = 2,
            }).ConfigureAwait(false);

            context.Drain();

            await Task.Run(async () =>
            {
                for (int i = 0; i < 10; i++)
                    await manager.SendAsync(handle.Id, new byte[] { 1, 2 });
            }).ConfigureAwait(false);

            context.Drain();
            SessionTabViewModel tab = Assert.Single(tabs.Tabs);
            Assert.Equal(20, tab.TxCount);

            await manager.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public void SessionConfig_ExposesCommonBaudRates()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var vm = new SessionConfigViewModel(manager);

        Assert.Equal(115200, vm.BaudRate);
        Assert.Contains(2400, vm.BaudRates);
        Assert.Contains(4800, vm.BaudRates);
        Assert.Contains(9000, vm.BaudRates);
        Assert.Contains(115200, vm.BaudRates);
    }

    [Fact]
    public void SessionConfig_V6Settings_RoundTrip()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var vm = new SessionConfigViewModel(manager)
        {
            Kind = ConnectionKind.TcpServer,
            HeartbeatTimeoutMinutes = 15,
            SuppressConnectPrompt = true,
            MaxFrame = 4096,
            GapMs = 50,
        };

        SessionConfigModel config = vm.BuildConfig();
        Assert.Equal(15, config.HeartbeatTimeoutMinutes);
        Assert.True(config.SuppressConnectPrompt);
        Assert.Equal(4096, config.MaxFrame);
        Assert.Equal(50, config.GapMs);

        var restored = new SessionConfigViewModel(manager);
        restored.Load(config);
        Assert.Equal(15, restored.HeartbeatTimeoutMinutes);
        Assert.True(restored.SuppressConnectPrompt);
        Assert.Equal(4096, restored.MaxFrame);
        Assert.Equal(50, restored.GapMs);
    }

    [Fact]
    public async Task SessionConfig_SuppressConnectPrompt_ShortensFailureMessage()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var verbose = new SessionConfigViewModel(manager)
        {
            Kind = ConnectionKind.TcpClient,
            Host = string.Empty,
        };
        await verbose.OpenSessionCommand.ExecuteAsync(null);
        Assert.Contains("打开失败", verbose.StatusMessage);
        Assert.Contains("主机地址不能为空", verbose.StatusMessage);

        var quiet = new SessionConfigViewModel(manager)
        {
            Kind = ConnectionKind.TcpClient,
            Host = string.Empty,
            SuppressConnectPrompt = true,
        };
        await quiet.OpenSessionCommand.ExecuteAsync(null);
        Assert.Equal("连接失败（已省略详细信息）", quiet.StatusMessage);
    }

    [Fact]
    public void SessionConfig_BindInterfaceAuto_TogglesSpecifiedAddress()
    {
        var vm = new SessionConfigViewModel(new SessionManager(_ => { }, _ => { }));
        Assert.True(vm.BindInterfaceAuto);

        vm.BindInterfaceAuto = false;
        Assert.False(vm.BindInterfaceAuto);
        Assert.Equal("127.0.0.1", vm.BindInterface);

        vm.BindInterface = "192.168.1.10";
        Assert.False(vm.BindInterfaceAuto);

        vm.BindInterfaceAuto = true;
        Assert.Equal(string.Empty, vm.BindInterface);
    }

    [Fact]
    public void SessionConfig_MqttReconnectSettings_ReachTransportOptions()
    {
        var vm = new SessionConfigViewModel(new SessionManager(_ => { }, _ => { }))
        {
            Kind = ConnectionKind.Mqtt,
            ReconnectEnabled = true,
            ReconnectMaxAttempts = 5,
            ReconnectDelayMs = 2000,
        };

        var transport = Assert.IsType<MqttTransport>(vm.BuildConfig().BuildTransport(11));
        FieldInfo optionsField = typeof(MqttTransport)
            .GetField("_options", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var options = (MqttTransportOptions)optionsField.GetValue(transport)!;

        Assert.True(options.Reconnect.Enabled);
        Assert.Equal(5, options.Reconnect.MaxAttempts);
        Assert.Equal(2000, options.Reconnect.DelayMs);
    }

    [Theory]
    [InlineData(ConnectionKind.TcpClient, true, false, "远程主机 IP", "远程端口")]
    [InlineData(ConnectionKind.TcpServer, false, true, "远程主机 IP", "本地监听端口")]
    [InlineData(ConnectionKind.Udp, true, true, "远端主机 IP", "本地端口")]
    public void SessionConfig_NetworkLabels_DistinguishLocalAndRemote(
        ConnectionKind kind,
        bool showRemoteHost,
        bool showLocalBindAddress,
        string remoteHostLabel,
        string portLabel)
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var vm = new SessionConfigViewModel(manager) { Kind = kind };

        Assert.Equal(showRemoteHost, vm.ShowRemoteHost);
        Assert.Equal(showLocalBindAddress, vm.ShowLocalBindAddress);
        Assert.Equal(remoteHostLabel, vm.RemoteHostLabel);
        Assert.Equal(portLabel, vm.PortLabel);
    }

    [Fact]
    public void SessionConfig_ManualBaudRate_UpdatesConfig()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var vm = new SessionConfigViewModel(manager);

        vm.BaudRateText = "91234";

        Assert.Equal(91234, vm.BaudRate);
        Assert.Equal(91234, vm.BuildConfig().BaudRate);
    }

    [Fact]
    public void SessionConfig_InvalidBaudRateText_KeepsLastValidValue()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var vm = new SessionConfigViewModel(manager);

        vm.BaudRateText = "abc";

        Assert.Equal(115200, vm.BaudRate);
    }

    [Fact]
    public void Timeline_ExportAndCopy_FormatRows()
    {
        var vm = new TimelineViewModel();
        try
        {
            vm.PushFrame(new Frame(1, 2, Direction.Tx, FrameFlags.None, new byte[] { 0x01, 0xAB }));

            MethodInfo? refresh = typeof(TimelineViewModel).GetMethod(
                "OnRefresh",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(refresh);
            refresh!.Invoke(vm, new object?[] { null, EventArgs.Empty });

            string csv = vm.BuildCsv();
            Assert.StartsWith("#,时间,会话,方向,间隔,字节,内容", csv, StringComparison.Ordinal);
            Assert.Contains($"2,Tx,0.000 ms,2,{vm.Rows[0].Preview}", csv, StringComparison.Ordinal);
            Assert.Equal("01 AB", vm.BuildHexDump().Trim());
            Assert.Equal("01 AB", TimelineViewModel.BuildCopyText(vm.Rows[0]));
            Assert.Equal(string.Empty, TimelineViewModel.BuildCopyText(null));
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task ActiveSessionSwitch_UpdatesSendAndModbusTargets()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var send = new SendPanelViewModel(manager);
        var modbus = new ModbusViewModel(manager);
        var tabs = new SessionTabBarViewModel(manager);

        SessionHandle first = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.Loopback,
            Name = "first",
            FramerKind = FramerKind.FixedLength,
            FrameLength = 1,
        });
        SessionHandle second = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.Loopback,
            Name = "second",
            FramerKind = FramerKind.FixedLength,
            FrameLength = 1,
        });

        Assert.Equal(first.Id, manager.ActiveSessionId);
        Assert.Equal(first.Id, send.TargetId);
        Assert.Equal(first.Id, modbus.TargetId);

        SessionTabViewModel secondTab = tabs.Tabs.Single(tab => tab.Id == second.Id);
        tabs.SelectCommand.Execute(secondTab);

        Assert.Equal(second.Id, manager.ActiveSessionId);
        Assert.Equal(second.Id, tabs.SelectedId);
        Assert.Equal(second.Id, send.TargetId);
        Assert.Equal(second.Id, modbus.TargetId);

        await manager.DisposeAsync();
    }

    [Fact]
    public async Task MainWindow_ActiveSessionSwitch_LoadsSessionConfig()
    {
        var vm = new MainWindowViewModel();
        try
        {
            SessionHandle first = await vm.SessionManager.CreateAsync(new SessionConfigModel
            {
                Name = "A",
                Kind = ConnectionKind.Loopback,
                Host = "10.0.0.1",
                PortNumber = 9001,
                FramerKind = FramerKind.FixedLength,
                FrameLength = 1,
            });
            SessionHandle second = await vm.SessionManager.CreateAsync(new SessionConfigModel
            {
                Name = "B",
                Kind = ConnectionKind.Loopback,
                Host = "10.0.0.2",
                PortNumber = 9002,
                FramerKind = FramerKind.FixedLength,
                FrameLength = 2,
            });

            Assert.Equal(first.Id, vm.SessionManager.ActiveSessionId);
            Assert.Equal("A", vm.Config.Name);

            vm.SessionManager.SetActiveSession(second.Id);

            Assert.Equal("B", vm.Config.Name);
            Assert.Equal("10.0.0.2", vm.Config.Host);
            Assert.Equal(9002, vm.Config.PortNumber);
            Assert.Equal(2, vm.Config.FrameLength);
        }
        finally
        {
            await vm.DisposeAsync();
        }
    }

    [Fact]
    public async Task MainWindow_MqttSession_DefaultsToPlaintextEncoding()
    {
        var vm = new MainWindowViewModel();
        try
        {
            SessionHandle mqtt = vm.SessionManager.CreateClosedSession(new SessionConfigModel
            {
                Name = "mqtt",
                Kind = ConnectionKind.Mqtt,
            });

            Assert.Equal(SendEncoding.Plaintext, vm.Timeline.ReceiveEncoding);
            Assert.Equal(SendEncoding.Plaintext, vm.SendPanel.Encoding);
            Assert.True(vm.SendPanel.IsMqttTarget);
        }
        finally
        {
            await vm.DisposeAsync();
        }
    }

    [Fact]
    public void Timeline_Recording_WritesReadableSxcap()
    {
        string path = Path.Combine(Path.GetTempPath(), $"serialx-record-{Guid.NewGuid():N}.sxcap");
        var vm = new TimelineViewModel();
        try
        {
            vm.StartRecording(path);
            vm.PushFrame(new Frame(1, 1, Direction.Rx, FrameFlags.None, new byte[] { 0x01, 0x02 }));
            vm.StopRecording();

            Assert.Equal(1, vm.RecordedFrames);
            using var reader = new CaptureReader(path);
            Assert.Equal(1, reader.FrameCount);
        }
        finally
        {
            vm.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void SessionConfig_LengthFieldFramer_IsExposedAndBuilds()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var vm = new SessionConfigViewModel(manager)
        {
            FramerKind = FramerKind.LengthField,
            LengthHeaderHex = "0002",
            LengthOffset = 4,
            LengthSize = 2,
            LengthBigEndian = true,
            LengthIncludesHeader = true,
        };

        Assert.Contains(FramerKind.LengthField, vm.FramerKinds);
        Assert.IsType<LengthFieldFramer>(vm.BuildConfig().BuildFramer());
    }

    [Fact]
    public void SessionConfig_TcpReconnectSettings_FlowIntoConfig()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        var vm = new SessionConfigViewModel(manager)
        {
            Kind = ConnectionKind.TcpClient,
            ReconnectEnabled = false,
            ReconnectMaxAttempts = 3,
            ReconnectDelayMs = 250,
            ConnectTimeoutMs = 1200,
        };

        SessionConfigModel config = vm.BuildConfig();

        Assert.False(config.ReconnectEnabled);
        Assert.Equal(3, config.ReconnectMaxAttempts);
        Assert.Equal(250, config.ReconnectDelayMs);
        Assert.Equal(1200, config.ConnectTimeoutMs);
    }

    private sealed class RecordingSynchronizationContext : SynchronizationContext
    {
        private readonly object _gate = new();
        private readonly List<(SendOrPostCallback Callback, object? State)> _posts = new();

        public int PostCount;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref PostCount);
            lock (_gate)
            {
                _posts.Add((d, state));
            }
        }

        public int Drain()
        {
            (SendOrPostCallback Callback, object? State)[] posts;
            lock (_gate)
            {
                posts = _posts.ToArray();
                _posts.Clear();
            }

            foreach ((SendOrPostCallback callback, object? state) in posts)
                callback(state);

            return posts.Length;
        }
    }
}
