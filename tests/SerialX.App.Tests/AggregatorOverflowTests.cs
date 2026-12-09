using SerialX.Core;
using SerialX.Core.Framing;
using SerialX.Core.Transport;
using Xunit;

#pragma warning disable xUnit1051

namespace SerialX.App.Tests;

public sealed class AggregatorOverflowTests
{
    [Fact]
    public async Task AggregatorOverflow_WithBoundedChannel_DropsAreCounted()
    {
        await using var aggregator = new SessionTimelineAggregator(capacity: 2);

        var (a, b) = VirtualLoopbackTransport.CreatePair("overflow");
        await a.OpenAsync();
        await b.OpenAsync();
        var session = new Session(1, "overflow", b, new FixedLengthFramer(1));
        await session.OpenAsync();
        aggregator.Register(session);

        try
        {
            for (int i = 0; i < 10; i++)
                await a.WriteAsync(new byte[] { (byte)i });

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (session.GetStatsSnapshot().CapturedCount < 10 && !timeout.IsCancellationRequested)
                await Task.Delay(10, timeout.Token);

            Assert.Equal(10, session.GetStatsSnapshot().CapturedCount);
            Assert.True(aggregator.DroppedCount >= 8,
                $"容量 2、写入 10 帧应至少丢弃 8 帧，实际 {aggregator.DroppedCount}");
            Assert.Equal(2, aggregator.Reader.Count);
        }
        finally
        {
            await session.DisposeAsync();
            await a.DisposeAsync();
        }
    }
}
