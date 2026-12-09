using System;
using SerialX.Core.Framing;
using Xunit;

namespace SerialX.Core.Tests.Framing;

public sealed class FixedLengthFramerTests
{
    [Fact]
    public void Kind_IsFixedLength()
    {
        var framer = new FixedLengthFramer(4);
        Assert.Equal(FramerKind.FixedLength, framer.Kind);
    }

    [Fact]
    public void Append_LessThanLength_NoFrame()
    {
        var framer = new FixedLengthFramer(4);
        framer.Append([0x01, 0x02]);
        Assert.False(framer.TryReadFrame(out _));
    }

    [Fact]
    public void Append_ExactlyLength_ProducesOne()
    {
        var framer = new FixedLengthFramer(4);
        framer.Append([0x01, 0x02, 0x03, 0x04]);
        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal([0x01, 0x02, 0x03, 0x04], frame.ToArray());
    }

    [Fact]
    public void Append_TwiceLength_ProducesTwo()
    {
        var framer = new FixedLengthFramer(4);
        framer.Append([0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08]);
        Assert.True(framer.TryReadFrame(out var f1));
        byte[] first = f1.ToArray();
        Assert.True(framer.TryReadFrame(out var f2));
        byte[] second = f2.ToArray();
        Assert.Equal([0x01, 0x02, 0x03, 0x04], first);
        Assert.Equal([0x05, 0x06, 0x07, 0x08], second);
    }

    [Fact]
    public void Append_ThreeAndHalfFrames_ProducesTwoAndRemainder()
    {
        var framer = new FixedLengthFramer(4);
        byte[] data = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E];
        framer.Append(data);
        Assert.True(framer.TryReadFrame(out _));
        Assert.True(framer.TryReadFrame(out _));
        Assert.True(framer.TryReadFrame(out _));
        Assert.False(framer.TryReadFrame(out _));
        Assert.True(framer.TryFlushFrame(out var tail));
        Assert.Equal([0x0D, 0x0E], tail.ToArray());
    }

    [Fact]
    public void Append_InMultipleCalls_Accumulates()
    {
        var framer = new FixedLengthFramer(4);
        framer.Append([0x01]);
        framer.Append([0x02, 0x03]);
        framer.Append([0x04]);
        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal([0x01, 0x02, 0x03, 0x04], frame.ToArray());
    }

    [Fact]
    public void TryFlushFrame_NoData_ReturnsFalse()
    {
        var framer = new FixedLengthFramer(4);
        Assert.False(framer.TryFlushFrame(out _));
    }

    [Fact]
    public void TryFlushFrame_Residual_ReturnsPartial()
    {
        var framer = new FixedLengthFramer(4);
        framer.Append([0x01, 0x02]);
        Assert.True(framer.TryFlushFrame(out var frame));
        Assert.Equal([0x01, 0x02], frame.ToArray());
    }

    [Fact]
    public void Reset_DiscardsBuffer()
    {
        var framer = new FixedLengthFramer(4);
        framer.Append([0x01, 0x02, 0x03]);
        framer.Reset();
        Assert.False(framer.TryFlushFrame(out _));
        Assert.False(framer.TryReadFrame(out _));
    }

    [Fact]
    public void Constructor_InvalidLength_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FixedLengthFramer(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FixedLengthFramer(-1));
    }

    [Fact]
    public void LargeFrame_HundredKilobytes()
    {
        int len = 100 * 1024;
        var framer = new FixedLengthFramer(len);
        byte[] data = new byte[len];
        Array.Fill(data, (byte)0x7F);
        framer.Append(data);
        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal(len, frame.Length);
    }

    [Fact]
    public void Append_OverMaxFrame_DoesNotThrow_KeepsProducingFixedFrames()
    {
        var framer = new FixedLengthFramer(4);
        byte[] data = new byte[64];
        Array.Fill(data, (byte)0x5A);

        framer.Append(data);

        Assert.True(framer.TryReadFrame(out var first));
        Assert.Equal([0x5A, 0x5A, 0x5A, 0x5A], first.ToArray());
        Assert.True(framer.TryReadFrame(out var second));
        Assert.Equal([0x5A, 0x5A, 0x5A, 0x5A], second.ToArray());
    }

    [Fact]
    public void Append_OneMegabyte_ThenReset_ZeroesBuffer()
    {
        var framer = new FixedLengthFramer(1024 * 1024);
        byte[] data = new byte[1024 * 1024];
        new Random(98765).NextBytes(data);

        framer.Append(data);
        framer.Reset();

        Assert.False(framer.TryFlushFrame(out _));
        Assert.False(framer.TryReadFrame(out _));

        byte[] fresh = new byte[1024 * 1024];
        Array.Fill(fresh, (byte)0x3C);
        framer.Append(fresh);
        Assert.True(framer.TryReadFrame(out var afterReset));
        Assert.Equal(fresh, afterReset.ToArray());
    }
}
