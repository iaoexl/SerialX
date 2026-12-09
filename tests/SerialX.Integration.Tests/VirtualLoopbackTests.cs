using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SerialX.Core.Transport;
using Xunit;

#pragma warning disable xUnit1051

namespace SerialX.Integration.Tests;

public sealed class VirtualLoopbackTests : IAsyncDisposable
{
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Basic_SendRecv_Verbatim()
    {
        var (a, b) = VirtualLoopbackTransport.CreatePair();

        await using (a)
        await using (b)
        {
            await a.OpenAsync();
            await b.OpenAsync();

            var payload = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 };
            var written = await a.WriteAsync(payload.AsMemory());

            Assert.Equal(5, written);

            var buffer = new byte[64];
            var n = await b.ReadAsync(buffer.AsMemory());

            Assert.Equal(5, n);
            Assert.Equal(payload, buffer.AsSpan(0, n).ToArray());
        }
    }

    [Fact]
    public async Task Bidirectional_Simultaneously()
    {
        var (a, b) = VirtualLoopbackTransport.CreatePair();

        await using (a)
        await using (b)
        {
            await a.OpenAsync();
            await b.OpenAsync();

            var payloadA = Encoding.UTF8.GetBytes("From A");
            var payloadB = Encoding.UTF8.GetBytes("From B");

            var writeA = a.WriteAsync(payloadA.AsMemory()).AsTask();
            var writeB = b.WriteAsync(payloadB.AsMemory()).AsTask();
            await Task.WhenAll(writeA, writeB);

            var bufA = new byte[64];
            var bufB = new byte[64];

            var readA = a.ReadAsync(bufA.AsMemory()).AsTask();
            var readB = b.ReadAsync(bufB.AsMemory()).AsTask();
            await Task.WhenAll(readA, readB);

            Assert.Equal("From B", Encoding.UTF8.GetString(bufA, 0, readA.Result));
            Assert.Equal("From A", Encoding.UTF8.GetString(bufB, 0, readB.Result));
        }
    }

    [Fact]
    public async Task Ordering_PreservedForManyWrites()
    {
        var (a, b) = VirtualLoopbackTransport.CreatePair();

        await using (a)
        await using (b)
        {
            await a.OpenAsync();
            await b.OpenAsync();

            int count = 100;
            for (int i = 0; i < count; i++)
            {
                var msg = Encoding.UTF8.GetBytes($"msg#{i:D3}");
                await a.WriteAsync(msg.AsMemory());
            }

            var buffer = new byte[64];
            for (int i = 0; i < count; i++)
            {
                var n = await b.ReadAsync(buffer.AsMemory());
                var received = Encoding.UTF8.GetString(buffer, 0, n);
                Assert.Equal($"msg#{i:D3}", received);
            }
        }
    }

    [Fact]
    public async Task EightPairs_Independent_NoCrossTalk()
    {
        var pairs = new List<(LoopbackTransport A, LoopbackTransport B)>();
        try
        {
            for (int i = 0; i < 8; i++)
            {
                pairs.Add(VirtualLoopbackTransport.CreatePair($"pair_{i}"));
            }

            foreach (var (a, b) in pairs)
            {
                await a.OpenAsync();
                await b.OpenAsync();
            }

            var tasks = new List<Task>();
            for (int i = 0; i < 8; i++)
            {
                int idx = i;
                var t = Task.Run(async () =>
                {
                    var (a, b) = pairs[idx];
                    var marker = Encoding.UTF8.GetBytes($"PAIR-{idx}-MARKER");
                    await a.WriteAsync(marker.AsMemory());

                    var buffer = new byte[256];
                    var n = await b.ReadAsync(buffer.AsMemory());
                    var received = Encoding.UTF8.GetString(buffer, 0, n);

                    Assert.Equal($"PAIR-{idx}-MARKER", received);
                });
                tasks.Add(t);
            }

            await Task.WhenAll(tasks);
        }
        finally
        {
            foreach (var (a, b) in pairs)
            {
                try { await a.DisposeAsync(); } catch { }
                try { await b.DisposeAsync(); } catch { }
            }
        }
    }

    [Fact]
    public async Task CloseAsync_OwnReadReturnsZero()
    {
        var (a, b) = VirtualLoopbackTransport.CreatePair();

        await a.OpenAsync();
        await b.OpenAsync();

        var readTask = a.ReadAsync(new byte[64].AsMemory()).AsTask();

        await a.CloseAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        int result = await readTask.WaitAsync(cts.Token);

        Assert.Equal(0, result);
        Assert.Equal(TransportState.Closed, a.Status.State);

        await b.CloseAsync();
    }

    [Fact]
    public async Task CloseAsync_IsIdempotent()
    {
        var (a, b) = VirtualLoopbackTransport.CreatePair();

        await a.OpenAsync();
        await b.OpenAsync();

        await a.CloseAsync();
        await a.CloseAsync();

        Assert.Equal(TransportState.Closed, a.Status.State);

        await b.CloseAsync();
    }

    [Fact]
    public async Task OpenAsync_Idempotent()
    {
        var (a, b) = VirtualLoopbackTransport.CreatePair();

        await using (a)
        await using (b)
        {
            await a.OpenAsync();
            await a.OpenAsync();

            Assert.Equal(TransportState.Open, a.Status.State);
        }
    }

    [Fact]
    public async Task ReadAsync_TimeoutWhenNoData()
    {
        var (a, b) = VirtualLoopbackTransport.CreatePair();

        await using (a)
        await using (b)
        {
            await a.OpenAsync();
            await b.OpenAsync();

            var buffer = new byte[64];
            using var cts = new CancellationTokenSource(500);

            var sw = Stopwatch.StartNew();
            int result = await a.ReadAsync(buffer.AsMemory(), cts.Token);
            sw.Stop();

            Assert.Equal(0, result);
            Assert.True(sw.ElapsedMilliseconds >= 400);
        }
    }

    [Fact]
    public async Task ZeroLengthWrite_ReturnsZero()
    {
        var (a, b) = VirtualLoopbackTransport.CreatePair();

        await using (a)
        await using (b)
        {
            await a.OpenAsync();
            await b.OpenAsync();

            var written = await a.WriteAsync(ReadOnlyMemory<byte>.Empty);
            Assert.Equal(0, written);
        }
    }

    [Fact]
    public async Task WriteAsync_WhenNotOpen_Throws()
    {
        var (a, b) = VirtualLoopbackTransport.CreatePair();

        await using (a)
        await using (b)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => a.WriteAsync(new byte[] { 1 }.AsMemory()).AsTask());
        }
    }

    [Fact]
    public async Task ZeroLengthWrite_WhenClosed_Throws()
    {
        var (a, b) = VirtualLoopbackTransport.CreatePair();

        await using (a)
        await using (b)
        {
            await a.OpenAsync();
            await b.OpenAsync();
            await a.CloseAsync();

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => a.WriteAsync(ReadOnlyMemory<byte>.Empty).AsTask());
        }
    }

    [Fact]
    public async Task LargePayload_TransferComplete()
    {
        var (a, b) = VirtualLoopbackTransport.CreatePair();

        await using (a)
        await using (b)
        {
            await a.OpenAsync();
            await b.OpenAsync();

            var expected = new byte[256 * 1024];
            Random.Shared.NextBytes(expected);

            var written = await a.WriteAsync(expected.AsMemory());
            Assert.Equal(expected.Length, written);

            var received = new byte[expected.Length];
            var offset = 0;
            while (offset < expected.Length)
            {
                var n = await b.ReadAsync(received.AsMemory(offset, expected.Length - offset));
                if (n == 0) throw new IOException($"peer closed at {offset}");
                offset += n;
            }

            Assert.Equal(expected, received);
        }
    }
}
