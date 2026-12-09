using System.Collections.Concurrent;
using SerialX.App;
using SerialX.Core;
using SerialX.Core.Framing;
using SerialX.Core.Transport;
using Xunit;

#pragma warning disable xUnit1051

namespace SerialX.App.Tests;

public sealed class SessionTimelineAggregatorTests
{
    [Fact]
    public async Task Register_MultipleSessions_FramesReachSingleReaderWithSessionId()
    {
        await using var aggregator = new SessionTimelineAggregator(capacity: 128);
        var sessions = new List<Session>();
        var writers = new List<LoopbackTransport>();

        for (ushort i = 0; i < 3; i++)
        {
            var (a, b) = VirtualLoopbackTransport.CreatePair($"agg-{i}");
            await a.OpenAsync();
            await b.OpenAsync();

            var session = new Session(i, $"s{i}", b, new FixedLengthFramer(2));
            await session.OpenAsync();
            aggregator.Register(session);
            sessions.Add(session);
            writers.Add(a);
        }

        Assert.Equal(3, aggregator.RegisteredCount);

        for (ushort i = 0; i < 3; i++)
        {
            await writers[i].WriteAsync(new byte[] { (byte)i, 0xEE });
        }

        var seen = new ConcurrentDictionary<ushort, byte[]>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (seen.Count < 3 && !timeout.IsCancellationRequested)
        {
            if (aggregator.Reader.TryRead(out Frame frame))
            {
                seen[frame.SessionId] = frame.Payload.ToArray();
            }
            else
            {
                await Task.Delay(5, timeout.Token);
            }
        }

        Assert.Equal(3, seen.Count);
        for (ushort i = 0; i < 3; i++)
        {
            Assert.Equal(new byte[] { (byte)i, 0xEE }, seen[i]);
        }

        foreach (Session session in sessions)
        {
            await session.DisposeAsync();
        }
    }

    [Fact]
    public async Task Unregister_StopsFramesFromThatSession()
    {
        await using var aggregator = new SessionTimelineAggregator(capacity: 64);
        var (a1, b1) = VirtualLoopbackTransport.CreatePair("keep");
        var (a2, b2) = VirtualLoopbackTransport.CreatePair("removed");
        await a1.OpenAsync();
        await b1.OpenAsync();
        await a2.OpenAsync();
        await b2.OpenAsync();

        var keep = new Session(1, "keep", b1, new FixedLengthFramer(1));
        var removed = new Session(2, "removed", b2, new FixedLengthFramer(1));
        await keep.OpenAsync();
        await removed.OpenAsync();
        aggregator.Register(keep);
        aggregator.Register(removed);
        aggregator.Unregister(removed);

        Assert.Equal(1, aggregator.RegisteredCount);

        await a1.WriteAsync(new byte[] { 1 });
        await a2.WriteAsync(new byte[] { 2 });
        await Task.Delay(100, TestContext.Current.CancellationToken);

        int count = 0;
        while (aggregator.Reader.TryRead(out Frame frame))
        {
            Assert.Equal((ushort)1, frame.SessionId);
            count++;
        }

        Assert.True(count >= 1);

        await keep.DisposeAsync();
        await removed.DisposeAsync();
    }

    [Fact]
    public async Task DisposeAsync_CompletesReaderAndReleasesSubscriptions()
    {
        var aggregator = new SessionTimelineAggregator(capacity: 16);
        var (a, b) = VirtualLoopbackTransport.CreatePair("dispose");
        await a.OpenAsync();
        await b.OpenAsync();

        var session = new Session(1, "s", b, new FixedLengthFramer(1));
        await session.OpenAsync();
        aggregator.Register(session);

        await aggregator.DisposeAsync();
        Assert.True(aggregator.Reader.Completion.IsCompleted);

        await a.WriteAsync(new byte[] { 9 });
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(0, aggregator.Reader.Count);

        await session.DisposeAsync();
    }
}
