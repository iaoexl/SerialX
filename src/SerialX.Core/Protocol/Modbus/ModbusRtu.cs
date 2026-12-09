using System.Buffers.Binary;

namespace SerialX.Core.Protocol.Modbus;

/// <summary>响应校验结果类别。</summary>
public enum ModbusValidationStatus
{
    Valid,
    InvalidCrc,
    InvalidLength,
    ExceptionResponse,
    UnknownFunction,
}

/// <summary>校验后的 Modbus 响应；任何异常都以结果返回，不向调用方抛协议异常。</summary>
public sealed record ModbusResponseResult(
    ModbusValidationStatus Status,
    byte SlaveId,
    ModbusFunctionCode? FunctionCode,
    byte? ExceptionCode,
    byte[] Data,
    string Message)
{
    public bool IsValid => Status == ModbusValidationStatus.Valid;
}

/// <summary>Modbus-RTU CRC 注入与响应校验纯函数。</summary>
public static class ModbusRtu
{
    /// <summary>在 PDU 后追加 CRC16-Modbus，低字节在前。</summary>
    public static byte[] AppendCrc(ReadOnlySpan<byte> pdu)
    {
        ushort crc = Crc.Crc16Modbus.Compute(pdu);
        byte[] frame = new byte[pdu.Length + 2];
        pdu.CopyTo(frame);
        frame[^2] = (byte)crc;
        frame[^1] = (byte)(crc >> 8);
        return frame;
    }

    /// <summary>校验整帧 CRC。</summary>
    public static bool ValidateCrc(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 4)
            return false;

        ushort expected = BinaryPrimitives.ReadUInt16LittleEndian(frame[^2..]);
        return expected == Crc.Crc16Modbus.Compute(frame[..^2]);
    }

    /// <summary>构造带 CRC 的完整请求帧。</summary>
    public static byte[] BuildFrame(
        ModbusFunctionCode function,
        byte slaveId,
        ushort address,
        ushort value,
        ReadOnlySpan<ushort> registers = default,
        ReadOnlySpan<byte> coilBytes = default) =>
        AppendCrc(ModbusRequest.BuildRequest(function, slaveId, address, value, registers, coilBytes));

    /// <summary>先校验 CRC，再解析功能码、数据或异常码。</summary>
    public static ModbusResponseResult ParseResponse(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 5)
        {
            return new ModbusResponseResult(
                ModbusValidationStatus.InvalidLength,
                0,
                null,
                null,
                [],
                $"响应帧过短：{frame.Length} 字节");
        }

        ushort expected = BinaryPrimitives.ReadUInt16LittleEndian(frame[^2..]);
        ushort actual = Crc.Crc16Modbus.Compute(frame[..^2]);
        if (expected != actual)
        {
            return new ModbusResponseResult(
                ModbusValidationStatus.InvalidCrc,
                frame[0],
                null,
                null,
                [],
                FormattableString.Invariant($"CRC 不匹配：期望 {expected:X4}，实际 {actual:X4}"));
        }

        return ModbusResponseParser.ParseAdu(frame[..^2]);
    }
}
