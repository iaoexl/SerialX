using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SerialX.Core;
using SerialX.Core.Framing;
using SerialX.Core.Transport;
using Xunit;

#pragma warning disable xUnit1051

namespace SerialX.Integration.Tests;

/// <summary>
/// M2 端到端验收：Transport → Framer → Session 全链路，8 会话并发隔离，
/// UDP 空闲超时后恢复接收，TCP 重连后恢复收帧，以及显示通道丢弃不反压采集。
/// </summary>
public sealed class M2IntegrationTests
{
    [Fact]
    public async Task EightSessions_Concurrent_DataIsolationAndCorrectness()
    {
        const int sessionCount = 8;
        const int framesPerSession = 200;
        var received = new ConcurrentDictionary<ushort, ConcurrentQueue<Frame>>();
        var sessions = new List<Session>();
        var writers = new List<LoopbackTransport>();

        for (ushort i = 0; i < sessionCount; i++)
        {
            var (a, b) = VirtualLoopbackTransport.CreatePair($"m2-{i}");
            await a.OpenAsync();
            await b.OpenAsync();
            writers.Add(a);

            var session = new Session(i, $"session-{i}", b, new FixedLengthFramer(4), displayCapacity: 8);
            var queue = new ConcurrentQueue<Frame>();
            received[i] = queue;
            session.OnFrame(queue.Enqueue);
            await session.OpenAsync();
            sessions.Add(session);
        }

        using var writeCts = new CancellationTokenSource();
        var writeTasks = new List<Task>();
        try
        {
            for (ushort i = 0; i < sessionCount; i++)
            {
                int sessionId = i;
                writeTasks.Add(Task.Run(async () =>
                {
                    for (int n = 0; n < framesPerSession && !writeCts.IsCancellationRequested; n++)
                    {
                        byte[] data = [(byte)sessionId, (byte)(n & 0xFF), (byte)(n >> 8), 0xEE];
                        await writers[sessionId].WriteAsync(data, writeCts.Token);
                    }
                }, writeCts.Token));
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (received.Values.Any(q => q.Count < framesPerSession) && !timeout.IsCancellationRequested)
                await Task.Delay(10, timeout.Token);

            Assert.False(timeout.IsCancellationRequested, "接收超时");
            await Task.WhenAll(writeTasks).WaitAsync(TimeSpan.FromSeconds(5));

            for (ushort i = 0; i < sessionCount; i++)
            {
                Assert.Equal(framesPerSession, received[i].Count);
                for (int n = 0; n < framesPerSession; n++)
                {
                    Assert.True(received[i].TryDequeue(out Frame frame));
                    Assert.Equal((ushort)i, frame.SessionId);
                    Assert.Equal(new byte[] { (byte)i, (byte)(n & 0xFF), (byte)(n >> 8), 0xEE }, frame.Payload.ToArray());
                }
            }
        }
        finally
        {
            writeCts.Cancel();
            try
            {
                await Task.WhenAll(writeTasks).WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                // 清理阶段取消 writer 是预期行为；不让它掩盖 try 块中的断言失败。
                Assert.True(ex is TimeoutException or OperationCanceledException);
            }

            foreach (Session session in sessions)
            {
                await session.DisposeAsync();
            }

            foreach (LoopbackTransport writer in writers)
            {
                await writer.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task UdpSession_AfterIdleTimeout_StillReceivesLaterDatagrams()
    {
        IPEndPoint localA = FreeUdpEndpoint();
        IPEndPoint localB = FreeUdpEndpoint();

        await using var sender = new UdpTransport(localA, localB, readTimeoutMs: 100);
        await using var receiver = new UdpTransport(localB, localA, readTimeoutMs: 100);
        await sender.OpenAsync();
        await receiver.OpenAsync();

        var session = new Session(42, "udp", receiver, new FixedLengthFramer(3), displayCapacity: 16);
        var frames = new ConcurrentQueue<Frame>();
        session.OnFrame(frames.Enqueue);
        await session.OpenAsync();

        await Task.Delay(300);

        byte[] payload = [0xAA, 0xBB, 0xCC];
        await sender.WriteAsync(payload);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (frames.IsEmpty && !timeout.IsCancellationRequested)
            await Task.Delay(10, timeout.Token);

        Assert.True(frames.TryDequeue(out Frame frame));
        Assert.Equal(payload, frame.Payload.ToArray());

        await session.DisposeAsync();
    }

    [Fact]
    public async Task TcpClientSession_AfterReconnect_ResumesReceivingFrames()
    {
        int port = FreeTcpPort();
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        var firstAccept = listener.AcceptTcpClientAsync();

        await using var transport = new TcpClientTransport(new TcpClientTransportOptions
        {
            Host = IPAddress.Loopback.ToString(),
            Port = port,
            Reconnect = new ReconnectPolicy { MaxAttempts = 20, DelayMs = 20 },
        });
        await transport.OpenAsync();

        var session = new Session(11, "tcp", transport, new FixedLengthFramer(3), displayCapacity: 16);
        var frames = new ConcurrentQueue<Frame>();
        session.OnFrame(frames.Enqueue);
        await session.OpenAsync();

        using (var first = await firstAccept)
        {
            first.Dispose();
        }
        listener.Stop();

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (transport.Status.State != TransportState.Reconnecting && !deadline.IsCancellationRequested)
            await Task.Delay(10, deadline.Token);

        var second = new TcpListener(IPAddress.Loopback, port);
        second.Start();
        var secondAccept = second.AcceptTcpClientAsync();

        while (transport.Status.State != TransportState.Open && !deadline.IsCancellationRequested)
            await Task.Delay(10, deadline.Token);
        Assert.Equal(TransportState.Open, transport.Status.State);

        using var secondClient = await secondAccept;
        await secondClient.GetStream().WriteAsync(new byte[] { 1, 2, 3 });

        while (frames.IsEmpty && !deadline.IsCancellationRequested)
            await Task.Delay(10, deadline.Token);

        Assert.True(frames.TryDequeue(out Frame frame));
        Assert.Equal(new byte[] { 1, 2, 3 }, frame.Payload.ToArray());

        second.Stop();
        await session.DisposeAsync();
    }

    [Fact]
    public async Task DisplayChannelSlowConsumer_DoesNotReduceCapturedCount()
    {
        var (a, b) = VirtualLoopbackTransport.CreatePair("backpressure");
        await a.OpenAsync();
        await b.OpenAsync();

        var session = new Session(5, "backpressure", b, new FixedLengthFramer(1), displayCapacity: 2);
        await session.OpenAsync();

        const int total = 1_000;
        for (int i = 0; i < total; i++)
            await a.WriteAsync(new[] { (byte)i });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var sw = Stopwatch.StartNew();
        while (session.CapturedCount < total && !timeout.IsCancellationRequested)
            await Task.Delay(5, timeout.Token);
        sw.Stop();

        Assert.Equal(total, session.CapturedCount);
        Assert.True(session.DisplayReader.Count <= 2);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(8));

        await session.DisposeAsync();
    }

    private static IPEndPoint FreeUdpEndpoint()
    {
        var socket = new Socket(SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = (IPEndPoint)socket.LocalEndPoint!;
        socket.Dispose();
        return endpoint;
    }

    private static int FreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
