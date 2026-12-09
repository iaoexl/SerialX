using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Channels;
using SerialX.Core;
using SerialX.Core.Framing;
using SerialX.Core.Transport;
using Xunit;

namespace SerialX.Integration.Tests;

public sealed class TcpServerTransportIntegrationTests
{
    [Fact]
    public async Task TcpServer_ReceivesClientBytesAndBroadcastsReplies()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = new TcpServerTransport(new TcpServerTransportOptions
        {
            BindAddress = IPAddress.Loopback.ToString(),
            Port = 0,
            MaxClients = 2,
        });

        await server.OpenAsync(cts.Token);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, server.Port, cts.Token);
            NetworkStream stream = client.GetStream();

            await stream.WriteAsync(new byte[] { 0x01, 0x02, 0x03 }, cts.Token);

            var inbound = new byte[16];
            int read = await server.ReadAsync(inbound, cts.Token);
            Assert.Equal(3, read);
            Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, inbound.AsSpan(0, read).ToArray());

            int written = await server.WriteAsync(new byte[] { 0x09 }, cts.Token);
            Assert.Equal(1, written);

            var reply = new byte[4];
            int replyLength = await stream.ReadAsync(reply, cts.Token);
            Assert.Equal(1, replyLength);
            Assert.Equal((byte)0x09, reply[0]);
        }
        finally
        {
            await server.CloseAsync();
        }
    }

    [Fact]
    public async Task TcpServer_ReopenAfterClose_StillReceivesClientBytes()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = new TcpServerTransport(new TcpServerTransportOptions
        {
            BindAddress = IPAddress.Loopback.ToString(),
            Port = 0,
            MaxClients = 2,
        });

        await server.OpenAsync(cts.Token);
        await server.CloseAsync();
        await server.OpenAsync(cts.Token);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, server.Port, cts.Token);
            await client.GetStream().WriteAsync(new byte[] { 0x7F }, cts.Token);

            var inbound = new byte[8];
            int read = await server.ReadAsync(inbound, cts.Token);
            Assert.Equal(1, read);
            Assert.Equal((byte)0x7F, inbound[0]);
            Assert.Contains("客户端 1", server.Status.Description);
        }
        finally
        {
            await server.CloseAsync();
        }
    }

    [Fact]
    public async Task TcpServerSession_ExternalClientBytes_BecomeRxFrame()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new TcpServerTransport(new TcpServerTransportOptions
        {
            BindAddress = IPAddress.Loopback.ToString(),
            Port = 0,
            MaxClients = 2,
        });
        var session = new SerialX.Core.Session(9, "server-session", transport, new FixedLengthFramer(3));
        var frames = Channel.CreateUnbounded<Frame>();
        using var subscription = session.OnFrame(frame => frames.Writer.TryWrite(frame));

        await transport.OpenAsync(cts.Token);
        await session.OpenAsync(cts.Token);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, transport.Port, cts.Token);
            await client.GetStream().WriteAsync(new byte[] { 0x11, 0x22, 0x33 }, cts.Token);

            Frame frame = await frames.Reader.ReadAsync(cts.Token);
            Assert.Equal(Direction.Rx, frame.Direction);
            Assert.Equal(new byte[] { 0x11, 0x22, 0x33 }, frame.Payload.ToArray());
        }
        finally
        {
            await session.DisposeAsync();
            await transport.CloseAsync();
        }
    }

    [Fact]
    public async Task TcpServer_ClientReset_RemovesClientAndFiresDisconnected()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = new TcpServerTransport(new TcpServerTransportOptions
        {
            BindAddress = IPAddress.Loopback.ToString(),
            Port = 0,
            MaxClients = 2,
        });

        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.ClientDisconnected += (_, _) => disconnected.TrySetResult();

        await server.OpenAsync(cts.Token);
        try
        {
            var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, server.Port, cts.Token);
            TcpServerClientTransport serverClient = await server.AcceptAsync(cts.Token);
            Assert.Equal(1, server.ClientCount);

            client.LingerState = new LingerOption(true, 0);
            client.Close();

            await disconnected.Task.WaitAsync(cts.Token);
            Assert.Equal(0, server.ClientCount);
            Assert.Equal(TransportState.Closed, serverClient.Status.State);
        }
        finally
        {
            await server.CloseAsync();
        }
    }

    [Fact]
    public async Task TcpServer_Broadcast_SkipsFailedClientAndReachesHealthyClient()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = new TcpServerTransport(new TcpServerTransportOptions
        {
            BindAddress = IPAddress.Loopback.ToString(),
            Port = 0,
            MaxClients = 4,
        });

        await server.OpenAsync(cts.Token);
        try
        {
            using var healthy = new TcpClient();
            await healthy.ConnectAsync(IPAddress.Loopback, server.Port, cts.Token);
            await server.AcceptAsync(cts.Token);

            using var deadListener = new TcpListener(IPAddress.Loopback, 0);
            deadListener.Start();
            using var deadSocket = new TcpClient();
            await deadSocket.ConnectAsync(
                IPAddress.Loopback,
                ((IPEndPoint)deadListener.LocalEndpoint).Port,
                cts.Token);
            using TcpClient acceptedDead = await deadListener.AcceptTcpClientAsync(cts.Token);
            var deadClient = new TcpServerClientTransport(acceptedDead);

            FieldInfo streamField = typeof(TcpServerClientTransport)
                .GetField("_stream", BindingFlags.NonPublic | BindingFlags.Instance)!;
            ((NetworkStream)streamField.GetValue(deadClient)!).Dispose();

            FieldInfo mapField = typeof(TcpServerTransport)
                .GetField("_clientMap", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var map = (Dictionary<string, TcpServerClientTransport>)mapField.GetValue(server)!;
            lock (map)
            {
                map[deadClient.Id] = deadClient;
            }

            int written = await server.WriteAsync(new byte[] { 0x42 }, cts.Token);
            Assert.Equal(1, written);

            var buffer = new byte[1];
            int read = await healthy.GetStream().ReadAsync(buffer, cts.Token);
            Assert.Equal(1, read);
            Assert.Equal((byte)0x42, buffer[0]);
            Assert.Equal(TransportState.Closed, deadClient.Status.State);
            Assert.Contains("广播到客户端", server.Status.LastError ?? string.Empty);
        }
        finally
        {
            await server.CloseAsync();
        }
    }

    [Fact]
    public async Task TcpServer_HeartbeatCleanup_ClosesStaleClientAndKeepsActive()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = new TcpServerTransport(new TcpServerTransportOptions
        {
            BindAddress = IPAddress.Loopback.ToString(),
            Port = 0,
            MaxClients = 2,
            HeartbeatTimeoutMinutes = 1,
        });

        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.ClientDisconnected += (_, _) => disconnected.TrySetResult();

        await server.OpenAsync(cts.Token);
        try
        {
            using var staleSocket = new TcpClient();
            await staleSocket.ConnectAsync(IPAddress.Loopback, server.Port, cts.Token);
            TcpServerClientTransport stale = await server.AcceptAsync(cts.Token);

            using var activeSocket = new TcpClient();
            await activeSocket.ConnectAsync(IPAddress.Loopback, server.Port, cts.Token);
            TcpServerClientTransport active = await server.AcceptAsync(cts.Token);

            FieldInfo activityField = typeof(TcpServerClientTransport).GetField(
                "<LastActivityUtc>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)!;
            activityField.SetValue(stale, DateTimeOffset.UtcNow.AddMinutes(-2));

            await server.CleanupStaleClientsAsync();

            await disconnected.Task.WaitAsync(cts.Token);
            Assert.Equal(1, server.ClientCount);
            Assert.Equal(TransportState.Closed, stale.Status.State);
            Assert.Equal(TransportState.Open, active.Status.State);
        }
        finally
        {
            await server.CloseAsync();
        }
    }

    [Fact]
    public async Task TcpServer_HeartbeatDisabled_DoesNotCloseIdleClient()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = new TcpServerTransport(new TcpServerTransportOptions
        {
            BindAddress = IPAddress.Loopback.ToString(),
            Port = 0,
            MaxClients = 1,
            HeartbeatTimeoutMinutes = 0,
        });

        await server.OpenAsync(cts.Token);
        try
        {
            using var socket = new TcpClient();
            await socket.ConnectAsync(IPAddress.Loopback, server.Port, cts.Token);
            TcpServerClientTransport client = await server.AcceptAsync(cts.Token);

            FieldInfo activityField = typeof(TcpServerClientTransport).GetField(
                "<LastActivityUtc>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)!;
            activityField.SetValue(client, DateTimeOffset.UtcNow.AddDays(-1));

            await server.CleanupStaleClientsAsync();

            Assert.Equal(1, server.ClientCount);
            Assert.Equal(TransportState.Open, client.Status.State);
        }
        finally
        {
            await server.CloseAsync();
        }
    }
}
