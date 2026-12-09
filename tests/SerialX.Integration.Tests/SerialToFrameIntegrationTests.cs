using System.Diagnostics;
using SerialX.Core;
using SerialX.Core.Framing;
using SerialX.Core.Transport;
using Xunit;

namespace SerialX.Integration.Tests;

/// <summary>
/// M1 出口联调证据：开串口 → 读字节 → 分帧 → 产出 Frame 对象。
/// 用注入的假串口句柄模拟字节流，无 COM 硬件依赖。
/// </summary>
public sealed class SerialToFrameIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OpenReadAppendFramer_ProducesFrame()
    {
        byte[] wire = [0x01, 0x03, 0x00, 0x00, 0x00, 0x01];
        var handle = new MemoryHandle(new MemoryStream(wire));
        await using var transport = new SerialTransport(
            new SerialTransportOptions { Port = "FAKE0", ReadTimeoutMs = 200 },
            () => handle);
        var framer = new IdleFramer(gapMs: 5000, maxFrame: 64);

        await transport.OpenAsync(Ct);
        Assert.Equal(TransportState.Open, transport.Status.State);

        byte[] buffer = new byte[64];
        int read = await transport.ReadAsync(buffer, Ct);
        Assert.Equal(wire.Length, read);

        framer.Append(buffer.AsSpan(0, read));
        Assert.True(framer.TryFlushFrame(out var payload));

        var frame = new Frame(
            TsNs: (ulong)Stopwatch.GetTimestamp(),
            SessionId: 1,
            Direction: Direction.Rx,
            Flags: framer.LastFrameTruncated ? FrameFlags.Truncated : FrameFlags.None,
            Payload: payload);

        Assert.Equal(wire, frame.Payload.ToArray());
        Assert.Equal(FrameFlags.None, frame.Flags);
        Assert.Equal(wire.Length, frame.Length);
    }

    [Fact]
    public async Task OpenReadAppendFramer_MultipleFrames_ProducesEach()
    {
        byte[] wire = [(byte)'A', (byte)'\n', (byte)'B', (byte)'\n'];
        var handle = new MemoryHandle(new MemoryStream(wire));
        await using var transport = new SerialTransport(
            new SerialTransportOptions { Port = "FAKE0", ReadTimeoutMs = 200 },
            () => handle);
        var framer = new DelimiterFramer([(byte)'\n']);

        await transport.OpenAsync(Ct);

        byte[] buffer = new byte[64];
        int read = await transport.ReadAsync(buffer, Ct);
        framer.Append(buffer.AsSpan(0, read));

        Assert.True(framer.TryReadFrame(out var first));
        Assert.Equal([(byte)'A'], first.ToArray());
        Assert.True(framer.TryReadFrame(out var second));
        Assert.Equal([(byte)'B'], second.ToArray());
        Assert.False(framer.TryReadFrame(out _));
    }

    private sealed class MemoryHandle : ISerialPortHandle
    {
        private readonly Stream _stream;

        public MemoryHandle(Stream stream) => _stream = stream;

        public Stream BaseStream => _stream;

        public void Configure(SerialTransportOptions options)
        {
        }

        public void Open()
        {
        }

        public void Dispose()
        {
        }
    }
}
