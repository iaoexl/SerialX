using SerialX.Core.Framing;
using Xunit;

namespace SerialX.Core.Tests.Framing;

public sealed class DelimiterFramerTests
{
    [Fact]
    public void Kind_IsDelimiter()
    {
        var framer = new DelimiterFramer([(byte)'\r', (byte)'\n']);
        Assert.Equal(FramerKind.Delimiter, framer.Kind);
    }

    [Fact]
    public void TryReadFrame_NoDelimiter_ReturnsFalse()
    {
        var framer = new DelimiterFramer([(byte)'\n']);
        framer.Append([0x48, 0x65, 0x6C, 0x6C, 0x6F]);
        Assert.False(framer.TryReadFrame(out _));
    }

    [Fact]
    public void TryReadFrame_WithDelimiter_ExcludesDelimiter()
    {
        var framer = new DelimiterFramer([(byte)'\n'], includeDelimiter: false);
        framer.Append([0x48, 0x65, 0x6C, 0x6C, 0x6F, (byte)'\n']);
        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal([0x48, 0x65, 0x6C, 0x6C, 0x6F], frame.ToArray());
    }

    [Fact]
    public void TryReadFrame_WithDelimiter_IncludesDelimiter()
    {
        var framer = new DelimiterFramer([(byte)'\n'], includeDelimiter: true);
        framer.Append([0x48, 0x65, 0x6C, 0x6C, 0x6F, (byte)'\n']);
        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal([0x48, 0x65, 0x6C, 0x6C, 0x6F, (byte)'\n'], frame.ToArray());
    }

    [Fact]
    public void TryReadFrame_TwoFramesInOneChunk_ProducesBoth()
    {
        var framer = new DelimiterFramer([(byte)'\n']);
        framer.Append([(byte)'A', (byte)'\n', (byte)'B', (byte)'\n']);
        Assert.True(framer.TryReadFrame(out var first));
        Assert.Equal([(byte)'A'], first.ToArray());
        Assert.True(framer.TryReadFrame(out var second));
        Assert.Equal([(byte)'B'], second.ToArray());
    }

    [Fact]
    public void TryReadFrame_PartialThenDelimiter_ProducesFrame()
    {
        var framer = new DelimiterFramer([(byte)'\n']);
        framer.Append([0x48, 0x65, 0x6C]);
        framer.Append([0x6C, 0x6F, (byte)'\n']);
        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal([0x48, 0x65, 0x6C, 0x6C, 0x6F], frame.ToArray());
    }

    [Fact]
    public void TryReadFrame_ReachesMaxFrame_ForcesOutput()
    {
        var framer = new DelimiterFramer([(byte)'\n'], maxFrame: 8);
        framer.Append([0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08]);
        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal(8, frame.Length);
        framer.Append([0x11, 0x22, (byte)'\n']);
        Assert.True(framer.TryReadFrame(out var next));
        Assert.Equal([0x11, 0x22], next.ToArray());
    }

    [Fact]
    public void TryFlushFrame_ProducesResidual()
    {
        var framer = new DelimiterFramer([(byte)'\n']);
        framer.Append([0x48, 0x65, 0x6C]);
        Assert.True(framer.TryFlushFrame(out var frame));
        Assert.Equal([0x48, 0x65, 0x6C], frame.ToArray());
    }

    [Fact]
    public void Reset_DiscardsBuffer()
    {
        var framer = new DelimiterFramer([(byte)'\n']);
        framer.Append([0x48, 0x65, 0x6C]);
        framer.Reset();
        Assert.False(framer.TryFlushFrame(out _));
    }

    [Fact]
    public void Constructor_EmptyDelimiter_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new DelimiterFramer(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void CrlfDelimiter_Multibyte()
    {
        var framer = new DelimiterFramer([(byte)'\r', (byte)'\n'], includeDelimiter: true);
        framer.Append([(byte)'A', (byte)'B', (byte)'\r', (byte)'\n', (byte)'C']);
        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal([(byte)'A', (byte)'B', (byte)'\r', (byte)'\n'], frame.ToArray());
        Assert.True(framer.TryFlushFrame(out var tail));
        Assert.Equal([(byte)'C'], tail.ToArray());
    }

    [Fact]
    public void OverMaxFrame_NoDelimiter_Truncates_ThenResyncs()
    {
        var framer = new DelimiterFramer([(byte)'\n'], maxFrame: 8);
        byte[] oversized = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09,
                            0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10, 0x11, 0x12];

        framer.Append(oversized);

        Assert.True(framer.TryReadFrame(out var truncated));
        Assert.Equal(8, truncated.Length);
        Assert.Equal(oversized[..8], truncated.ToArray());
        Assert.True(framer.LastFrameTruncated);

        framer.Append([0x21, 0x22, (byte)'\n']);
        Assert.True(framer.TryReadFrame(out var next));
        Assert.Equal([0x21, 0x22], next.ToArray());
        Assert.False(framer.LastFrameTruncated);
    }

    [Fact]
    public void Append_OneMegabyte_ThenReset_ZeroesBuffer()
    {
        var framer = new DelimiterFramer([(byte)'\n'], maxFrame: 2 * 1024 * 1024);
        byte[] data = new byte[1024 * 1024];
        new Random(54321).NextBytes(data);

        framer.Append(data);
        framer.Reset();

        Assert.False(framer.TryFlushFrame(out _));
        Assert.False(framer.TryReadFrame(out _));

        byte[] fresh = [(byte)'A', (byte)'B', (byte)'\n'];
        framer.Append(fresh);
        Assert.True(framer.TryReadFrame(out var afterReset));
        Assert.Equal([(byte)'A', (byte)'B'], afterReset.ToArray());
    }
}
