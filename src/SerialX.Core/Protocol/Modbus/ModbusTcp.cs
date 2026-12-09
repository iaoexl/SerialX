using System.Buffers.Binary;

namespace SerialX.Core.Protocol.Modbus;

/// <summary>Modbus-TCP MBAP 头构造与响应校验纯函数。</summary>
public static class ModbusTcp
{
    private const ushort ProtocolId = 0;

    /// <summary>用指定事务 ID 构造完整 Modbus-TCP ADU。</summary>
    public static byte[] BuildFrame(
        ushort transactionId,
        ModbusFunctionCode function,
        byte slaveId,
        ushort address,
        ushort value,
        ReadOnlySpan<ushort> registers = default,
        ReadOnlySpan<byte> coilBytes = default)
    {
        byte[] request = ModbusRequest.BuildRequest(function, slaveId, address, value, registers, coilBytes);
        ReadOnlySpan<byte> pdu = request.AsSpan(1);

        var frame = new byte[7 + pdu.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(0, 2), transactionId);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2, 2), ProtocolId);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4, 2), (ushort)(pdu.Length + 1));
        frame[6] = slaveId;
        pdu.CopyTo(frame.AsSpan(7));
        return frame;
    }

    /// <summary>校验 MBAP 头、功能码、异常响应与数据长度。</summary>
    public static ModbusResponseResult ParseResponse(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 9)
        {
            return Invalid(0, null, $"响应帧过短：{frame.Length} 字节");
        }

        ushort protocolId = BinaryPrimitives.ReadUInt16BigEndian(frame[2..4]);
        if (protocolId != ProtocolId)
        {
            return Invalid(frame[6], null, FormattableString.Invariant($"协议 ID 错误：0x{protocolId:X4}"));
        }

        int declaredLength = BinaryPrimitives.ReadUInt16BigEndian(frame[4..6]);
        if (declaredLength != frame.Length - 6)
        {
            return Invalid(frame[6], null,
                FormattableString.Invariant($"MBAP 长度错误：声明 {declaredLength}，实际 {frame.Length - 6}"));
        }

        return ModbusResponseParser.ParseAdu(frame[6..]);
    }

    private static ModbusResponseResult Invalid(byte slaveId, ModbusFunctionCode? function, string message) =>
        new(ModbusValidationStatus.InvalidLength, slaveId, function, null, [], message);
}
