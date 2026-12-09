namespace SerialX.Core.Protocol.Modbus;

/// <summary>RTU / ASCII / TCP 共用的 ADU（从站 + PDU）响应解析。</summary>
internal static class ModbusResponseParser
{
    internal static bool IsReadFunction(ModbusFunctionCode function) =>
        function is ModbusFunctionCode.ReadCoils
            or ModbusFunctionCode.ReadDiscreteInputs
            or ModbusFunctionCode.ReadHoldingRegisters
            or ModbusFunctionCode.ReadInputRegisters;

    internal static ModbusResponseResult ParseAdu(ReadOnlySpan<byte> adu)
    {
        if (adu.Length < 2)
        {
            return Invalid(0, null, $"响应 ADU 过短：{adu.Length} 字节");
        }

        byte slaveId = adu[0];
        byte rawFunction = adu[1];
        if ((rawFunction & 0x80) != 0)
        {
            var function = (ModbusFunctionCode)(rawFunction & 0x7F);
            if (adu.Length != 3)
            {
                return Invalid(slaveId, function, FormattableString.Invariant($"异常响应长度错误：{adu.Length} 字节"));
            }

            return new ModbusResponseResult(
                ModbusValidationStatus.ExceptionResponse,
                slaveId,
                function,
                adu[2],
                [],
                FormattableString.Invariant($"从站返回异常码 0x{adu[2]:X2}"));
        }

        if (!Enum.IsDefined(typeof(ModbusFunctionCode), rawFunction))
        {
            return new ModbusResponseResult(
                ModbusValidationStatus.UnknownFunction,
                slaveId,
                null,
                null,
                [],
                FormattableString.Invariant($"未知功能码 0x{rawFunction:X2}"));
        }

        var parsed = (ModbusFunctionCode)rawFunction;
        int expectedLength = IsReadFunction(parsed) ? 3 + adu[2] : 6;
        if (adu.Length != expectedLength)
        {
            return Invalid(slaveId, parsed,
                FormattableString.Invariant($"响应长度错误：期望 {expectedLength} 字节，实际 {adu.Length} 字节"));
        }

        int dataLength = IsReadFunction(parsed) ? adu[2] : 4;
        int dataOffset = IsReadFunction(parsed) ? 3 : 2;
        return new ModbusResponseResult(
            ModbusValidationStatus.Valid,
            slaveId,
            parsed,
            null,
            adu.Slice(dataOffset, dataLength).ToArray(),
            "响应有效");
    }

    internal static ModbusResponseResult Invalid(byte slaveId, ModbusFunctionCode? function, string message) =>
        new(ModbusValidationStatus.InvalidLength, slaveId, function, null, [], message);
}
