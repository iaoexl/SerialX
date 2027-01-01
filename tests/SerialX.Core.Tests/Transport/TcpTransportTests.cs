using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using SerialX.Core.Transport;
using Xunit;

namespace SerialX.Core.Tests.Transport;

public sealed class TcpTransportTests
{
    [Fact]
    public async Task Client_TransfersOneMegabyteVerbatim()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var payload = new byte[1_048_576];
        Random.Shared.NextBytes(payload);
        async Task EchoAsync()
        {
            using var server = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
            await using var stream = server.GetStream();
            var buffer = new byte[16_384];
            var remaining = payload.Length;
            while (remaining > 0)
            {
                var read = await stream.ReadAsync(buffer, TestContext.Current.CancellationToken);
                if (read == 0)
                {
                    break;
                }

                await stream.WriteAsync(buffer.AsMemory(0, read), TestContext.Current.CancellationToken);
                remaining -= read;
            }
        }

        var echoTask = EchoAsync();

        await using var transport = new TcpClientTransport(new TcpClientTransportOptions
        {
            Host = IPAddress.Loopback.ToString(),
            Port = port,
            Reconnect = new ReconnectPolicy { MaxAttempts = 3, DelayMs = 20 },
        });
        await transport.OpenAsync(TestContext.Current.CancellationToken);

        var written = await transport.WriteAsync(payload, TestContext.Current.CancellationToken);
        Assert.Equal(payload.Length, written);

        var received = new byte[payload.Length];
        var offset = 0;
        while (offset < received.Length)
        {
            var read = await transport.ReadAsync(received.AsMemory(offset), TestContext.Current.CancellationToken);
            Assert.NotEqual(0, read);
            offset += read;
        }

        Assert.Equal(payload, received);
        await echoTask;
        await transport.CloseAsync();
        listener.Stop();
    }

    [Fact]
    public async Task Client_ReconnectsAfterServerRestart()
    {
        var port = GetAvailablePort();
        var first = new TcpListener(IPAddress.Loopback, port);
        first.Start();

        var firstAccept = first.AcceptTcpClientAsync(TestContext.Current.CancellationToken).AsTask();
        await using var transport = new TcpClientTransport(new TcpClientTransportOptions
        {
            Host = IPAddress.Loopback.ToString(),
            Port = port,
            Reconnect = new ReconnectPolicy { MaxAttempts = 20, DelayMs = 20 },
        });
        await transport.OpenAsync(TestContext.Current.CancellationToken);

        using (var firstClient = await firstAccept)
        {
            firstClient.Dispose();
        }

        first.Stop();
        await transport.ReadAsync(new byte[1], TestContext.Current.CancellationToken);

        for (var i = 0; i < 100; i++)
        {
            if (transport.Status.State == TransportState.Reconnecting)
            {
                break;
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        var second = new TcpListener(IPAddress.Loopback, port);
        second.Start();
        var secondAccept = second.AcceptTcpClientAsync(TestContext.Current.CancellationToken).AsTask();

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (transport.Status.State != TransportState.Open && !deadline.IsCancellationRequested)
        {
            await Task.Delay(10, deadline.Token);
        }

        Assert.Equal(TransportState.Open, transport.Status.State);
        using var secondClient = await secondAccept;
        second.Stop();
    }

    [Fact]
    public async Task Server_AcceptsFourClientsAndKeepsDataIsolated()
    {
        await using var server = new TcpServerTransport(new TcpServerTransportOptions
        {
            BindAddress = IPAddress.Loopback.ToString(),
            Port = 0,
            MaxClients = 4,
        });
        await server.OpenAsync(TestContext.Current.CancellationToken);

        var clients = new TcpClient[4];
        var serverClients = new TcpServerClientTransport[4];
        for (var i = 0; i < clients.Length; i++)
        {
            clients[i] = new TcpClient();
            await clients[i].ConnectAsync(IPAddress.Loopback, server.Port, TestContext.Current.CancellationToken);
            serverClients[i] = await server.AcceptAsync(TestContext.Current.CancellationToken);
        }

        for (var i = 0; i < clients.Length; i++)
        {
            byte[] payload = [(byte)i, (byte)(i + 1), (byte)(i + 2)];
            await serverClients[i].WriteAsync(payload, TestContext.Current.CancellationToken);
            var buffer = new byte[payload.Length];
            var read = await clients[i].GetStream().ReadAsync(buffer, TestContext.Current.CancellationToken);

            Assert.Equal(payload.Length, read);
            Assert.Equal(payload, buffer);
        }

        for (var i = 0; i < clients.Length; i++)
        {
            clients[i].Dispose();
        }
    }

    [Fact]
    public async Task Server_RejectsConnectionsAboveMaxClients()
    {
        await using var server = new TcpServerTransport(new TcpServerTransportOptions
        {
            BindAddress = IPAddress.Loopback.ToString(),
            Port = 0,
            MaxClients = 1,
        });
        await server.OpenAsync(TestContext.Current.CancellationToken);

        using var first = new TcpClient();
        await first.ConnectAsync(IPAddress.Loopback, server.Port, TestContext.Current.CancellationToken);
        var accepted = await server.AcceptAsync(TestContext.Current.CancellationToken);

        using var second = new TcpClient();
        await second.ConnectAsync(IPAddress.Loopback, server.Port, TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(1, server.ClientCount);

        await accepted.CloseAsync();
    }

    [Fact]
    public async Task Server_DirectWrite_WithNoClients_ReturnsZero()
    {
        await using var server = new TcpServerTransport(new TcpServerTransportOptions
        {
            BindAddress = IPAddress.Loopback.ToString(),
            Port = 0,
        });
        await server.OpenAsync(TestContext.Current.CancellationToken);

        int written = await server.WriteAsync(new byte[] { 1 }, TestContext.Current.CancellationToken);

        Assert.Equal(0, written);
    }

    [Fact]
    public async Task Client_DisabledPolicy_DoesNotReconnect()
    {
        Assert.False(ReconnectPolicy.Disabled.Enabled);

        var port = GetAvailablePort();
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();

        await using var transport = new TcpClientTransport(new TcpClientTransportOptions
        {
            Host = IPAddress.Loopback.ToString(),
            Port = port,
            Reconnect = ReconnectPolicy.Disabled,
        });
        await transport.OpenAsync(TestContext.Current.CancellationToken);

        using var client = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
        client.Dispose();
        listener.Stop();

        var read = await transport.ReadAsync(new byte[1], TestContext.Current.CancellationToken);
        Assert.Equal(0, read);

        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(TransportState.Failed, transport.Status.State);
    }

    [Fact]
    public async Task Client_BindInterface_BindsSpecifiedLocalAddress()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        await using var transport = new TcpClientTransport(new TcpClientTransportOptions
        {
            Host = IPAddress.Loopback.ToString(),
            Port = port,
            BindInterface = IPAddress.Loopback.ToString(),
            Reconnect = ReconnectPolicy.Disabled,
        });
        await transport.OpenAsync(TestContext.Current.CancellationToken);

        using var accepted = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
        var localEndpoint = (IPEndPoint)accepted.Client.LocalEndPoint!;
        Assert.Equal(IPAddress.Loopback, localEndpoint.Address);

        listener.Stop();
    }

    [Fact]
    public async Task Client_BindInterface_ByNicName_BindsThatNicAddress()
    {
        string? nicName = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(nic => nic.GetIPProperties().UnicastAddresses
                .Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.Address.Equals(IPAddress.Loopback)))
            ?.Name;

        if (nicName is null)
        {
            return;
        }

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        await using var transport = new TcpClientTransport(new TcpClientTransportOptions
        {
            Host = IPAddress.Loopback.ToString(),
            Port = port,
            BindInterface = nicName,
            Reconnect = ReconnectPolicy.Disabled,
        });
        await transport.OpenAsync(TestContext.Current.CancellationToken);

        using var accepted = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
        Assert.Equal(IPAddress.Loopback, ((IPEndPoint)accepted.Client.LocalEndPoint!).Address);
        listener.Stop();
    }

    [Fact]
    public async Task Client_BindInterface_InvalidValue_ThrowsWithAvailableNics()
    {
        await using var transport = new TcpClientTransport(new TcpClientTransportOptions
        {
            Host = IPAddress.Loopback.ToString(),
            Port = 12345,
            BindInterface = "不存在的网卡",
            Reconnect = ReconnectPolicy.Disabled,
        });

        var ex = await Assert.ThrowsAsync<ArgumentException>(
            () => transport.OpenAsync(TestContext.Current.CancellationToken).AsTask());
        Assert.Contains("不存在的网卡", ex.Message);
        Assert.Contains("可用网卡", ex.Message);
        Assert.Equal(TransportState.Failed, transport.Status.State);
    }

    [Fact]
    public async Task Client_ConnectTimeout_EntersFailedAndCanRetry()
    {
        int port = GetAvailablePort();
        await using var transport = new TcpClientTransport(new TcpClientTransportOptions
        {
            Host = IPAddress.Loopback.ToString(),
            Port = port,
            ConnectTimeoutMs = 50,
            Reconnect = ReconnectPolicy.Disabled,
        });

        // 连接未监听的回环端口：Windows 等待至超时（TransportTimeoutException），
        // Linux 立即 RST（Connection refused → IOException）。两者均为 IOException，
        // 且都应将状态置为 Failed 并允许监听起来后重试。
        var ex = await Assert.ThrowsAnyAsync<IOException>(
            () => transport.OpenAsync(TestContext.Current.CancellationToken).AsTask());
        Assert.Contains($"{IPAddress.Loopback}:{port}", ex.Message);
        Assert.Equal(TransportState.Failed, transport.Status.State);
        Assert.NotNull(transport.Status.LastError);

        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        await transport.OpenAsync(TestContext.Current.CancellationToken);
        Assert.Equal(TransportState.Open, transport.Status.State);
        listener.Stop();
    }

    private static int GetAvailablePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
