using System.Diagnostics;
using System.Text;
using SerialX.Core.Protocol;
using Xunit;

namespace SerialX.Core.Tests.Protocol;

public sealed class CrcTests
{
    private static readonly byte[] ModbusRequest = [0x01, 0x03, 0x00, 0x00, 0x00, 0x01];
    private static readonly byte[] Digits = Encoding.ASCII.GetBytes("123456789");

    [Fact]
    public void Crc16Modbus_MatchesPublishedVectorAndWireByteOrder()
    {
        var result = Crc.Crc16Modbus.Compute(ModbusRequest);

        Assert.Equal(0x0A84, result);
        Assert.Equal((byte)0x84, (byte)result);
        Assert.Equal((byte)0x0A, (byte)(result >> 8));
    }

    [Fact]
    public void Crc16CcittFalse_MatchesPublishedVector()
    {
        Assert.Equal(0x29B1, Crc.Crc16CcittFalse.Compute(Digits));
    }

    [Fact]
    public void Add8AndXor8_MatchPublishedVectors()
    {
        Assert.Equal(0xDD, Crc.Add8(Digits));
        Assert.Equal(0x31, Crc.Xor8(Digits));
        Assert.Equal(0, Crc.Add8(ReadOnlySpan<byte>.Empty));
        Assert.Equal(0, Crc.Xor8(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void ParameterizedCrc_MatchesPresetAndSupportsXorOut()
    {
        var modbus = new Crc(CrcParameters.Crc16Modbus);
        var x25 = new Crc(new CrcParameters(
            Polynomial: 0x1021,
            InitialValue: 0xFFFF,
            ReflectInput: true,
            ReflectOutput: true,
            XorOut: 0xFFFF));

        Assert.Equal(Crc.Crc16Modbus.Compute(ModbusRequest), modbus.Compute(ModbusRequest));
        Assert.Equal(0x906E, x25.Compute(Digits));
    }

    [Theory]
    [InlineData(false, false, 0x4626)]
    [InlineData(false, true, 0x7C7A)]
    [InlineData(true, false, 0xE661)]
    [InlineData(true, true, 0x9E7F)]
    public void ParameterizedCrc_RespectsReflectionFlagsAndInitialValue(
        bool reflectInput,
        bool reflectOutput,
        ushort expected)
    {
        var crc = new Crc(new CrcParameters(
            Polynomial: 0x1021,
            InitialValue: 0x1234,
            ReflectInput: reflectInput,
            ReflectOutput: reflectOutput,
            XorOut: 0xABCD));

        Assert.Equal(expected, crc.Compute(Digits));
    }

    [Fact]
    public void Compute_ProcessesOneMegabyteInUnderTwentyMilliseconds()
    {
        var crc = Crc.Crc16Modbus;
        var data = new byte[1024 * 1024];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (byte)i;
        }

        _ = crc.Compute(data);
        var bestElapsed = TimeSpan.MaxValue;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var stopwatch = Stopwatch.StartNew();
            var result = crc.Compute(data);
            stopwatch.Stop();
            GC.KeepAlive(result);
            if (stopwatch.Elapsed < bestElapsed)
            {
                bestElapsed = stopwatch.Elapsed;
            }
        }

        Assert.True(bestElapsed < TimeSpan.FromMilliseconds(20), $"Best 1 MiB CRC time was {bestElapsed.TotalMilliseconds:F2} ms.");
    }
}
