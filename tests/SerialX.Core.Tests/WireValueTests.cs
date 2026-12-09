using Xunit;

namespace SerialX.Core.Tests;

/// <summary>
/// 枚举数值的契约测试。这些数值会写进 <c>.sxcap</c> 文件，
/// 改动即意味着历史抓包文件无法读取，因此必须锁死。
/// </summary>
public sealed class WireValueTests
{
    [Theory]
    [InlineData(Direction.Unspecified, 0)]
    [InlineData(Direction.Rx, 1)]
    [InlineData(Direction.Tx, 2)]
    [InlineData(Direction.Event, 3)]
    public void Direction_MatchesContractNumbers(Direction value, byte expected)
    {
        Assert.Equal(expected, (byte)value);
    }

    [Fact]
    public void FrameFlags_AreDistinctPowersOfTwo()
    {
        Assert.Equal(0, (byte)FrameFlags.None);
        Assert.Equal(1, (byte)FrameFlags.Truncated);
        Assert.Equal(2, (byte)FrameFlags.CrcError);
        Assert.Equal(4, (byte)FrameFlags.OutOfOrder);
    }

    [Fact]
    public void Frame_ReportsLengthAndEventFlag()
    {
        var payload = new byte[] { 0x01, 0x03, 0x02, 0x00, 0x64 };
        var frame = new Frame(123, 1, Direction.Rx, FrameFlags.None, payload);

        Assert.Equal(5, frame.Length);
        Assert.False(frame.IsEvent);

        var evt = frame with { Direction = Direction.Event, Payload = ReadOnlyMemory<byte>.Empty };
        Assert.True(evt.IsEvent);
        Assert.Equal(0, evt.Length);
    }
}
