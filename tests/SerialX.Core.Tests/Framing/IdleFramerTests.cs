using System;
using System.Linq;
using System.Threading;
using SerialX.Core.Framing;
using Xunit;

namespace SerialX.Core.Tests.Framing;

public sealed class IdleFramerTests
{
    [Fact]
    public void Kind_IsIdle()
    {
        var framer = new IdleFramer();
        Assert.Equal(FramerKind.Idle, framer.Kind);
    }

    [Fact]
    public void Append_HalfPacket_NoFrameUntilFlush()
    {
        var framer = new IdleFramer(gapMs: 20, maxFrame: 128);
        framer.Append([0x01, 0x03]);
        Assert.False(framer.TryReadFrame(out _));
        Assert.True(framer.TryFlushFrame(out var half));
        Assert.Equal([0x01, 0x03], half.ToArray());
    }

    [Fact]
    public void Append_TwoChunks_Merges()
    {
        var framer = new IdleFramer(gapMs: 20, maxFrame: 128);
        framer.Append([0x01, 0x03]);
        framer.Append([0x00, 0x00]);
        Assert.True(framer.TryFlushFrame(out var frame));
        Assert.Equal([0x01, 0x03, 0x00, 0x00], frame.ToArray());
    }

    [Fact]
    public void TryReadFrame_IdleTimeout_ProducesFrame()
    {
        var framer = new IdleFramer(gapMs: 5, maxFrame: 64);
        framer.Append([0x01, 0x02, 0x03]);
        Assert.False(framer.TryReadFrame(out _));
        Thread.Sleep(15);
        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal([0x01, 0x02, 0x03], frame.ToArray());
    }

    [Fact]
    public void TryReadFrame_ReachesMaxFrame_ProducesImmediately()
    {
        var framer = new IdleFramer(gapMs: 5000, maxFrame: 16);
        framer.Append([.. Enumerable.Repeat((byte)0x11, 16)]);
        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal(16, frame.Length);
    }

    [Fact]
    public void Reset_DiscardsBuffer()
    {
        var framer = new IdleFramer(gapMs: 5000, maxFrame: 128);
        framer.Append([0x01, 0x02, 0x03]);
        framer.Reset();
        Assert.False(framer.TryFlushFrame(out _));
        Assert.False(framer.TryReadFrame(out _));
    }

    [Fact]
    public void Append_EmptySpan_NoEffect()
    {
        var framer = new IdleFramer(gapMs: 5000, maxFrame: 64);
        framer.Append(ReadOnlySpan<byte>.Empty);
        Assert.False(framer.TryFlushFrame(out _));
    }

    [Fact]
    public void TryFlushFrame_Twice_NoThrow()
    {
        var framer = new IdleFramer(gapMs: 5000, maxFrame: 64);
        framer.Append([0x01]);
        Assert.True(framer.TryFlushFrame(out _));
        Assert.False(framer.TryFlushFrame(out _));
    }

    [Fact]
    public void Constructor_InvalidMaxFrame_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new IdleFramer(gapMs: 20, maxFrame: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new IdleFramer(gapMs: 20, maxFrame: -1));
    }

    [Fact]
    public void Append_OverMaxFrame_DoesNotThrow_TruncatesToMaxFrame_AndSignals()
    {
        var framer = new IdleFramer(gapMs: 5000, maxFrame: 16);
        byte[] data = Enumerable.Range(0, 20).Select(i => (byte)(0x11 + i)).ToArray();

        framer.Append(data);

        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal(16, frame.Length);
        Assert.Equal(data[..16], frame.ToArray());
        Assert.True(framer.LastFrameTruncated);
    }

    [Fact]
    public void TruncatedFlag_ClearedAfterFrame()
    {
        var framer = new IdleFramer(gapMs: 5000, maxFrame: 16);
        framer.Append([.. Enumerable.Repeat((byte)0x11, 20)]);
        Assert.True(framer.TryReadFrame(out _));
        Assert.True(framer.LastFrameTruncated);

        framer.Append([0x22, 0x22]);
        Assert.True(framer.TryFlushFrame(out var next));
        Assert.Equal([0x22, 0x22], next.ToArray());
        Assert.False(framer.LastFrameTruncated);
    }

    [Fact]
    public void Append_OneMegabyte_ThenReset_ZeroesBuffer()
    {
        var framer = new IdleFramer(gapMs: 5000, maxFrame: 2 * 1024 * 1024);
        byte[] data = new byte[1024 * 1024];
        new Random(12345).NextBytes(data);

        framer.Append(data);
        framer.Reset();

        Assert.False(framer.TryFlushFrame(out _));
        Assert.False(framer.TryReadFrame(out _));

        byte[] fresh = [0xAA, 0xBB, 0xCC];
        framer.Append(fresh);
        Assert.True(framer.TryFlushFrame(out var afterReset));
        Assert.Equal(fresh, afterReset.ToArray());
    }
}
