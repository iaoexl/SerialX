using SerialX.Core.Protocol;
using SerialX.Core.Protocol.Modbus;
using Xunit;

namespace SerialX.Core.Tests.Protocol;

public sealed class ModbusTests
{
    [Fact]
    public void BuildFrame_ReadHoldingRegisters_MatchesPublicVector()
    {
        byte[] frame = ModbusRtu.BuildFrame(ModbusFunctionCode.ReadHoldingRegisters, 1, 0x0000, 0x0001);

        Assert.Equal("010300000001840A", Convert.ToHexString(frame));
        Assert.True(ModbusRtu.ValidateCrc(frame));
    }

    [Fact]
    public void BuildFrame_AllFiveFunctions_HaveExpectedPduAndCrc()
    {
        AssertPdu(
            ModbusRtu.BuildFrame(ModbusFunctionCode.ReadCoils, 1, 0x0013, 0x0025),
            "010100130025");
        AssertPdu(
            ModbusRtu.BuildFrame(ModbusFunctionCode.WriteSingleCoil, 1, 0x00AC, 0xFF00),
            "010500ACFF00");
        AssertPdu(
            ModbusRtu.BuildFrame(ModbusFunctionCode.WriteSingleRegister, 1, 0x0001, 0x0064),
            "010600010064");
        AssertPdu(
            ModbusRtu.BuildFrame(
                ModbusFunctionCode.WriteMultipleRegisters,
                1,
                0x0001,
                0,
                new ushort[] { 0x000A, 0x000B }),
            "01100001000204000A000B");
    }

    [Fact]
    public void ParseResponse_ValidRead_HasDataAndFunction()
    {
        byte[] frame = ModbusRtu.AppendCrc([0x01, 0x03, 0x04, 0x00, 0x01, 0x00, 0x02]);

        ModbusResponseResult result = ModbusRtu.ParseResponse(frame);

        Assert.True(result.IsValid);
        Assert.Equal(ModbusValidationStatus.Valid, result.Status);
        Assert.Equal(ModbusFunctionCode.ReadHoldingRegisters, result.FunctionCode);
        Assert.Equal("00010002", Convert.ToHexString(result.Data));
        Assert.Equal(1, result.SlaveId);
    }

    [Fact]
    public void ParseResponse_ExceptionResponse_IsRecognized()
    {
        byte[] frame = ModbusRtu.AppendCrc([0x01, 0x83, 0x02]);

        ModbusResponseResult result = ModbusRtu.ParseResponse(frame);

        Assert.Equal(ModbusValidationStatus.ExceptionResponse, result.Status);
        Assert.Equal(ModbusFunctionCode.ReadHoldingRegisters, result.FunctionCode);
        Assert.Equal((byte)2, result.ExceptionCode!.Value);
        Assert.Contains("0x02", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseResponse_BadCrc_ReturnsInvalidCrc()
    {
        byte[] frame = ModbusRtu.AppendCrc([0x01, 0x03, 0x02, 0x00, 0x64]);
        frame[^1] ^= 0xFF;

        ModbusResponseResult result = ModbusRtu.ParseResponse(frame);

        Assert.Equal(ModbusValidationStatus.InvalidCrc, result.Status);
        Assert.Contains("CRC", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseResponse_ShortFrame_ReturnsInvalidLength()
    {
        ModbusResponseResult result = ModbusRtu.ParseResponse([0x01, 0x03, 0x00]);

        Assert.Equal(ModbusValidationStatus.InvalidLength, result.Status);
    }

    [Fact]
    public void ParseResponse_UnknownFunction_ReturnsUnknownFunction()
    {
        byte[] frame = ModbusRtu.AppendCrc([0x01, 0x07, 0x00]);

        ModbusResponseResult result = ModbusRtu.ParseResponse(frame);

        Assert.Equal(ModbusValidationStatus.UnknownFunction, result.Status);
        Assert.Contains("未知功能码", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseResponse_WriteEcho_ReturnsFourDataBytes()
    {
        byte[] frame = ModbusRtu.AppendCrc([0x01, 0x06, 0x00, 0x01, 0x00, 0x64]);

        ModbusResponseResult result = ModbusRtu.ParseResponse(frame);

        Assert.True(result.IsValid);
        Assert.Equal(ModbusFunctionCode.WriteSingleRegister, result.FunctionCode);
        Assert.Equal("00010064", Convert.ToHexString(result.Data));
    }

    [Fact]
    public void Builders_RejectOutOfRangeArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ModbusRequest.ReadCoils(1, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ModbusRequest.ReadHoldingRegisters(1, 0, 126));
        Assert.Throws<ArgumentOutOfRangeException>(() => ModbusRequest.WriteMultipleRegisters(1, 0, new ushort[124]));
        Assert.Throws<ArgumentOutOfRangeException>(() => ModbusRequest.ReadHoldingRegisters(248, 0, 1));
    }

    [Fact]
    public void ModbusTcp_BuildFrame_HasMbapHeader()
    {
        byte[] frame = ModbusTcp.BuildFrame(0x1234, ModbusFunctionCode.ReadHoldingRegisters, 1, 0x0000, 0x0001);

        Assert.Equal("123400000006010300000001", Convert.ToHexString(frame));
    }

    [Fact]
    public void ModbusTcp_ParseResponse_ValidAndException()
    {
        ModbusResponseResult valid = ModbusTcp.ParseResponse(
            Convert.FromHexString("000100000005010302000A"));
        Assert.True(valid.IsValid);
        Assert.Equal(ModbusFunctionCode.ReadHoldingRegisters, valid.FunctionCode);
        Assert.Equal("000A", Convert.ToHexString(valid.Data));

        ModbusResponseResult exception = ModbusTcp.ParseResponse(
            Convert.FromHexString("000200000003018302"));
        Assert.Equal(ModbusValidationStatus.ExceptionResponse, exception.Status);
        Assert.Equal((byte)2, exception.ExceptionCode!.Value);
    }

    [Fact]
    public void ModbusTcp_ParseResponse_RejectsWrongProtocolIdAndLength()
    {
        ModbusResponseResult wrongProtocol = ModbusTcp.ParseResponse(
            Convert.FromHexString("000100010005010302000A"));
        Assert.Equal(ModbusValidationStatus.InvalidLength, wrongProtocol.Status);

        ModbusResponseResult wrongLength = ModbusTcp.ParseResponse(
            Convert.FromHexString("000100000004010302000A"));
        Assert.Equal(ModbusValidationStatus.InvalidLength, wrongLength.Status);
    }

    [Fact]
    public void ModbusAscii_BuildFrame_UsesColonHexLrcAndCrlf()
    {
        byte[] frame = ModbusAscii.BuildFrame(ModbusFunctionCode.ReadHoldingRegisters, 1, 0x0000, 0x0001);

        Assert.Equal(":010300000001FB\r\n", System.Text.Encoding.ASCII.GetString(frame));
    }

    [Fact]
    public void ModbusAscii_ParseResponse_ValidatesLrc()
    {
        ModbusResponseResult valid = ModbusAscii.ParseResponse(
            System.Text.Encoding.ASCII.GetBytes(":010302000AF0\r\n"));
        Assert.True(valid.IsValid);
        Assert.Equal("000A", Convert.ToHexString(valid.Data));

        ModbusResponseResult badLrc = ModbusAscii.ParseResponse(
            System.Text.Encoding.ASCII.GetBytes(":010302000AF1\r\n"));
        Assert.Equal(ModbusValidationStatus.InvalidCrc, badLrc.Status);
    }

    [Fact]
    public void NewFunctionCodes_BuildAndParse()
    {
        byte[] discrete = ModbusRtu.BuildFrame(ModbusFunctionCode.ReadDiscreteInputs, 1, 0, 1);
        Assert.Equal((byte)0x02, discrete[1]);
        Assert.True(ModbusRtu.ValidateCrc(discrete));

        byte[] inputRegisters = ModbusRtu.BuildFrame(ModbusFunctionCode.ReadInputRegisters, 1, 0, 1);
        Assert.Equal((byte)0x04, inputRegisters[1]);

        byte[] multipleCoils = ModbusRequest.WriteMultipleCoils(1, 0, 8, [0x0A]);
        Assert.Equal("010F00000008010A", Convert.ToHexString(multipleCoils));

        ModbusResponseResult coilResponse = ModbusRtu.ParseResponse(
            ModbusRtu.AppendCrc(Convert.FromHexString("010F00000008")));
        Assert.True(coilResponse.IsValid);
        Assert.Equal("00000008", Convert.ToHexString(coilResponse.Data));
    }

    private static void AssertPdu(byte[] frame, string expectedPduHex)
    {
        Assert.Equal(expectedPduHex, Convert.ToHexString(frame.AsSpan(..^2)));
        Assert.True(ModbusRtu.ValidateCrc(frame));
        Assert.Equal(Crc.Crc16Modbus.Compute(frame.AsSpan(..^2)),
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(^2)));
    }
}
