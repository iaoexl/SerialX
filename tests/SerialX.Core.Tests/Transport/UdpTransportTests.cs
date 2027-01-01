using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SerialX.Core.Transport;
using Xunit;

#pragma warning disable xUnit1051

namespace SerialX.Core.Tests.Transport;

public sealed class UdpTransportTests : IAsyncDisposable
{
    private readonly List<Socket> _cleanup = new();

    private static IPEndPoint GetFreeEndpoint()
    {
        var s = new Socket(SocketType.Dgram, ProtocolType.Udp);
        s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var ep = (IPEndPoint)s.LocalEndPoint!;
        s.Dispose();
        return ep;
    }

    private Socket CreateBoundListener(IPEndPoint ep)
    {
        var s = new Socket(SocketType.Dgram, ProtocolType.Udp);
        s.Bind(ep);
        _cleanup.Add(s);
        return s;
    }

    private Socket CreateBoundSender(IPEndPoint ep)
    {
        var s = new Socket(SocketType.Dgram, ProtocolType.Udp);
        s.Bind(ep);
        _cleanup.Add(s);
        return s;
    }

    public ValueTask DisposeAsync()
    {
        foreach (var s in _cleanup)
        {
            try { s.Dispose(); } catch { }
        }
        _cleanup.Clear();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task OpenAsync_BindsSuccessfully()
    {
        var local = GetFreeEndpoint();
        var remote = GetFreeEndpoint();

        await using var transport = new UdpTransport(local, remote);
        await transport.OpenAsync();

        Assert.Equal(TransportState.Open, transport.Status.State);
        Assert.Contains("udp://", transport.Status.Description);
    }

    [Fact]
    public async Task OpenAsync_Idempotent()
    {
        var local = GetFreeEndpoint();
        var remote = GetFreeEndpoint();

        await using var transport = new UdpTransport(local, remote);
        await transport.OpenAsync();
        await transport.OpenAsync();

        Assert.Equal(TransportState.Open, transport.Status.State);
    }

    [Fact]
    public async Task CloseAsync_IsIdempotent()
    {
        var local = GetFreeEndpoint();
        var remote = GetFreeEndpoint();

        var transport = new UdpTransport(local, remote);
        await transport.OpenAsync();

        await transport.CloseAsync();
        await transport.CloseAsync();

        Assert.Equal(TransportState.Closed, transport.Status.State);
    }

    [Fact]
    public async Task SendRecv_1000Datagrams_AllArrive()
    {
        var localA = GetFreeEndpoint();
        var localB = GetFreeEndpoint();

        await using var transportA = new UdpTransport(localA, localB);
        await using var transportB = new UdpTransport(localB, localA);

        await transportA.OpenAsync();
        await transportB.OpenAsync();

        var totalPackets = 1000;
        var receivedData = new HashSet<int>();
        Exception? recvError = null;
        using var recvCts = new CancellationTokenSource();

        var recvTask = Task.Run(async () =>
        {
            try
            {
                var buffer = new byte[256];
                while (!recvCts.IsCancellationRequested && receivedData.Count < totalPackets)
                {
                    try
                    {
                        var n = await transportB.ReadAsync(buffer.AsMemory(), recvCts.Token);
                        if (n > 0)
                        {
                            var id = BitConverter.ToInt32(buffer, 0);
                            lock (receivedData)
                            {
                                receivedData.Add(id);
                            }
                        }
                    }
                    catch (TransportTimeoutException)
                    {
                        // 单次读超时不代表失败：UDP 允许丢包/延迟，继续接收直到收齐或外层总超时。
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                recvError = ex;
            }
        });

        for (int i = 0; i < totalPackets; i++)
        {
            var data = BitConverter.GetBytes(i);
            await transportA.WriteAsync(data.AsMemory());
            // 容器 UDP 接收缓冲较小，连续突发发送会溢出丢包；按批让出以平稳发送。
            if (i % 50 == 49)
                await Task.Delay(1, recvCts.Token);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await recvTask.WaitAsync(timeout.Token);
        }
        catch (TimeoutException)
        {
            recvCts.Cancel();
            await recvTask;
        }

        Assert.True(recvError == null, "Receiver threw: " + recvError?.Message);
        lock (receivedData)
        {
            Assert.Equal(totalPackets, receivedData.Count);
            for (int i = 0; i < totalPackets; i++)
            {
                Assert.Contains(i, receivedData);
            }
        }
    }
    [Fact]
    public async Task ReadAsync_TimeoutThrowsTransportTimeoutException()
    {
        var local = GetFreeEndpoint();
        var remote = GetFreeEndpoint();

        await using var transport = new UdpTransport(local, remote, readTimeoutMs: 100);
        await transport.OpenAsync();

        var buffer = new byte[64];
        var sw = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<TransportTimeoutException>(
            () => transport.ReadAsync(buffer.AsMemory()).AsTask());
        sw.Stop();

        Assert.Contains("超时", ex.Message);
        Assert.Equal(true, ex.Data[TransportTimeoutException.TimeoutMarkerKey]);
        Assert.True(sw.ElapsedMilliseconds >= 80);
    }
    [Fact]
    public async Task WriteAsync_WhenNotOpen_Throws()
    {
        var local = GetFreeEndpoint();
        var remote = GetFreeEndpoint();

        await using var transport = new UdpTransport(local, remote);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => transport.WriteAsync(new byte[] { 1, 2, 3 }.AsMemory()).AsTask());
    }

    [Fact]
    public async Task ReadAsync_WhenNotOpen_Throws()
    {
        var local = GetFreeEndpoint();
        var remote = GetFreeEndpoint();

        await using var transport = new UdpTransport(local, remote);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => transport.ReadAsync(new byte[64].AsMemory()).AsTask());
    }

    [Fact]
    public async Task SendRecv_BasicLoopback()
    {
        var localA = GetFreeEndpoint();
        var localB = GetFreeEndpoint();

        await using var transportA = new UdpTransport(localA, localB, readTimeoutMs: 500);
        await using var transportB = new UdpTransport(localB, localA, readTimeoutMs: 500);

        await transportA.OpenAsync();
        await transportB.OpenAsync();

        var payload = Encoding.UTF8.GetBytes("Hello UDP!");
        await transportA.WriteAsync(payload.AsMemory());

        var buffer = new byte[256];
        var n = await transportB.ReadAsync(buffer.AsMemory());

        Assert.True(n > 0);
        var received = Encoding.UTF8.GetString(buffer, 0, n);
        Assert.Equal("Hello UDP!", received);
    }
}
