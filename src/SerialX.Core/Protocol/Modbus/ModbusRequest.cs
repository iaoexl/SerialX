using System.Buffers.Binary;

namespace SerialX.Core.Protocol.Modbus;

/// <summary>构造 Modbus-RTU 请求 PDU（不含 CRC），CRC 由 <see cref="ModbusRtu.AppendCrc"/> 注入。</summary>
public static class ModbusRequest
{
    public static byte[] ReadCoils(byte slaveId, ushort startAddress, ushort quantity)
    {
        ValidateSlave(slaveId);
        if (quantity is < 1 or > 2000)
            throw new ArgumentOutOfRangeException(nameof(quantity), "线圈数量必须在 1~2000 之间。");

        return Build(slaveId, ModbusFunctionCode.ReadCoils, startAddress, quantity);
    }

    public static byte[] ReadDiscreteInputs(byte slaveId, ushort startAddress, ushort quantity)
    {
        ValidateSlave(slaveId);
        if (quantity is < 1 or > 2000)
            throw new ArgumentOutOfRangeException(nameof(quantity), "离散量输入数量必须在 1~2000 之间。");

        return Build(slaveId, ModbusFunctionCode.ReadDiscreteInputs, startAddress, quantity);
    }

    public static byte[] ReadHoldingRegisters(byte slaveId, ushort startAddress, ushort quantity)
    {
        ValidateSlave(slaveId);
        if (quantity is < 1 or > 125)
            throw new ArgumentOutOfRangeException(nameof(quantity), "寄存器数量必须在 1~125 之间。");

        return Build(slaveId, ModbusFunctionCode.ReadHoldingRegisters, startAddress, quantity);
    }

    public static byte[] ReadInputRegisters(byte slaveId, ushort startAddress, ushort quantity)
    {
        ValidateSlave(slaveId);
        if (quantity is < 1 or > 125)
            throw new ArgumentOutOfRangeException(nameof(quantity), "寄存器数量必须在 1~125 之间。");

        return Build(slaveId, ModbusFunctionCode.ReadInputRegisters, startAddress, quantity);
    }

    public static byte[] WriteSingleCoil(byte slaveId, ushort address, bool on)
    {
        ValidateSlave(slaveId);
        return Build(slaveId, ModbusFunctionCode.WriteSingleCoil, address, on ? (ushort)0xFF00 : (ushort)0x0000);
    }

    public static byte[] WriteSingleRegister(byte slaveId, ushort address, ushort value)
    {
        ValidateSlave(slaveId);
        return Build(slaveId, ModbusFunctionCode.WriteSingleRegister, address, value);
    }

    public static byte[] WriteMultipleCoils(byte slaveId, ushort address, ushort quantity, ReadOnlySpan<byte> coilBytes)
    {
        ValidateSlave(slaveId);
        if (quantity is < 1 or > 1968)
            throw new ArgumentOutOfRangeException(nameof(quantity), "线圈数量必须在 1~1968 之间。");

        int byteCount = (quantity + 7) / 8;
        if (coilBytes.Length < byteCount)
            throw new ArgumentException($"写 {quantity} 个线圈至少需要 {byteCount} 字节数据。", nameof(coilBytes));

        var pdu = new byte[7 + byteCount];
        pdu[0] = slaveId;
        pdu[1] = (byte)ModbusFunctionCode.WriteMultipleCoils;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(2, 2), address);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(4, 2), quantity);
        pdu[6] = (byte)byteCount;
        coilBytes[..byteCount].CopyTo(pdu.AsSpan(7));
        return pdu;
    }

    public static byte[] WriteMultipleRegisters(byte slaveId, ushort address, ReadOnlySpan<ushort> values)
    {
        ValidateSlave(slaveId);
        if (values.Length is < 1 or > 123)
            throw new ArgumentOutOfRangeException(nameof(values), "一次最多写入 123 个寄存器。");

        var pdu = new byte[7 + values.Length * 2];
        pdu[0] = slaveId;
        pdu[1] = (byte)ModbusFunctionCode.WriteMultipleRegisters;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(2, 2), address);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(4, 2), (ushort)values.Length);
        pdu[6] = (byte)(values.Length * 2);
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(7 + i * 2, 2), values[i]);
        }

        return pdu;
    }

    /// <summary>按功能码构造请求 PDU；WriteMultipleRegisters 使用 <paramref name="registers"/>。</summary>
    public static byte[] BuildRequest(
        ModbusFunctionCode function,
        byte slaveId,
        ushort address,
        ushort value,
        ReadOnlySpan<ushort> registers = default,
        ReadOnlySpan<byte> coilBytes = default) => function switch
        {
            ModbusFunctionCode.ReadCoils => ReadCoils(slaveId, address, value),
            ModbusFunctionCode.ReadDiscreteInputs => ReadDiscreteInputs(slaveId, address, value),
            ModbusFunctionCode.ReadHoldingRegisters => ReadHoldingRegisters(slaveId, address, value),
            ModbusFunctionCode.ReadInputRegisters => ReadInputRegisters(slaveId, address, value),
            ModbusFunctionCode.WriteSingleCoil => WriteSingleCoil(slaveId, address, value == 0xFF00),
            ModbusFunctionCode.WriteSingleRegister => WriteSingleRegister(slaveId, address, value),
            ModbusFunctionCode.WriteMultipleCoils => WriteMultipleCoils(slaveId, address, value, coilBytes),
            ModbusFunctionCode.WriteMultipleRegisters => WriteMultipleRegisters(slaveId, address, registers),
            _ => throw new ArgumentOutOfRangeException(nameof(function)),
        };

    private static byte[] Build(byte slaveId, ModbusFunctionCode function, ushort address, ushort value)
    {
        var pdu = new byte[6];
        pdu[0] = slaveId;
        pdu[1] = (byte)function;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(2, 2), address);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(4, 2), value);
        return pdu;
    }

    private static void ValidateSlave(byte slaveId)
    {
        if (slaveId > 247)
            throw new ArgumentOutOfRangeException(nameof(slaveId), "Modbus 从站地址必须在 0~247 之间。");
    }
}
