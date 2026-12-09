using SerialX.Core.Framing;
using Xunit;

namespace SerialX.Core.Tests.Framing;

public sealed class LengthFieldFramerTests
{
    private const string GoldenPath = "tests/golden/lengthfield_modbus_tcp.bin";

    [Fact]
    public void Kind_IsLengthField()
    {
        Assert.Equal(FramerKind.LengthField, Simple().Kind);
    }

    [Fact]
    public void ModbusTcpGolden_ProducesFullFrame()
    {
        byte[] golden = File.ReadAllBytes(FindRepoFile(GoldenPath));
        var framer = LengthFieldFramer.CreateModbusTcp();

        framer.Append(golden);

        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal(golden, frame.ToArray());
        Assert.False(framer.TryReadFrame(out _));
    }

    [Fact]
    public void HeaderMismatch_SlidesByteByByte()
    {
        var framer = Simple();

        framer.Append([0x01, 0x02, 0xAA, 0x02, 0xBB, 0xCC]);

        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal([0xAA, 0x02, 0xBB, 0xCC], frame.ToArray());
    }

    [Fact]
    public void EmptyFrame_SkippedAndNextFrameProduced()
    {
        var framer = Simple();

        framer.Append([0xAA, 0x00]);
        Assert.False(framer.TryReadFrame(out _));

        framer.Append([0xAA, 0x02, 0xBB, 0xCC]);
        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal([0xAA, 0x02, 0xBB, 0xCC], frame.ToArray());
    }

    [Fact]
    public void EmptyFrame_Disabled_ProducesPreambleAsFrame()
    {
        var framer = Simple(skipEmptyFrames: false);

        framer.Append([0xAA, 0x00]);

        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal([0xAA, 0x00], frame.ToArray());
    }

    [Fact]
    public void OverLength_DiscardsAndResetsWithoutThrow()
    {
        var framer = Simple(maxFrame: 8);

        framer.Append([0xAA, 0x0A, 0x01, 0x02]);
        Assert.False(framer.TryReadFrame(out _));

        framer.Append([0xAA, 0x02, 0xBB, 0xCC]);
        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal([0xAA, 0x02, 0xBB, 0xCC], frame.ToArray());
    }

    [Fact]
    public void SplitAcrossAppends_Accumulates()
    {
        var framer = Simple();

        framer.Append([0xAA]);
        framer.Append([0x02]);
        framer.Append([0xBB]);
        Assert.False(framer.TryReadFrame(out _));
        framer.Append([0xCC]);

        Assert.True(framer.TryReadFrame(out var frame));
        Assert.Equal([0xAA, 0x02, 0xBB, 0xCC], frame.ToArray());
    }

    [Fact]
    public void TwoFramesInOneBuffer_AreBothProduced()
    {
        var framer = Simple();

        framer.Append([0xAA, 0x01, 0x11, 0xAA, 0x02, 0x22, 0x33]);

        Assert.True(framer.TryReadFrame(out var first));
        Assert.Equal([0xAA, 0x01, 0x11], first.ToArray());
        Assert.True(framer.TryReadFrame(out var second));
        Assert.Equal([0xAA, 0x02, 0x22, 0x33], second.ToArray());
        Assert.False(framer.TryReadFrame(out _));
    }

    [Fact]
    public void TryFlushFrame_ReturnsResidual()
    {
        var framer = Simple();

        framer.Append([0xAA, 0x02, 0xBB]);

        Assert.True(framer.TryFlushFrame(out var frame));
        Assert.Equal([0xAA, 0x02, 0xBB], frame.ToArray());
    }

    [Fact]
    public void Reset_DiscardsBuffer()
    {
        var framer = Simple();

        framer.Append([0xAA, 0x02, 0xBB, 0xCC]);
        framer.Reset();

        Assert.False(framer.TryReadFrame(out _));
        Assert.False(framer.TryFlushFrame(out _));
    }

    [Fact]
    public void Constructor_InvalidArguments_Throw()
    {
        Assert.Throws<ArgumentException>(() => new LengthFieldFramer(ReadOnlyMemory<byte>.Empty, 1, 1, false, false, 64));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LengthFieldFramer(new byte[] { 0xAA }, 0, 1, false, false, 64));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LengthFieldFramer(new byte[] { 0xAA }, 1, 3, false, false, 64));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LengthFieldFramer(new byte[] { 0xAA }, 1, 1, false, false, 0));
    }

    private static LengthFieldFramer Simple(int maxFrame = 64, bool skipEmptyFrames = true) =>
        new(new byte[] { 0xAA }, 1, 1, bigEndian: false, lengthIncludesHeader: false, maxFrame, skipEmptyFrames);

    private static string FindRepoFile(string relativePath)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SerialX.sln")))
            {
                string path = Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(path), $"仓库文件缺失：{relativePath}");
                return path;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("未能从测试输出目录向上找到 SerialX.sln");
    }
}
