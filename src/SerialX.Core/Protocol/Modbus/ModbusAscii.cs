using System.Globalization;
using System.Text;

namespace SerialX.Core.Protocol.Modbus;

/// <summary>Modbus-ASCII 帧构造与 LRC 校验纯函数。</summary>
public static class ModbusAscii
{
    /// <summary>构造完整 ASCII 帧：冒号 + HEX ADU + LRC + CRLF。</summary>
    public static byte[] BuildFrame(
        ModbusFunctionCode function,
        byte slaveId,
        ushort address,
        ushort value,
        ReadOnlySpan<ushort> registers = default,
        ReadOnlySpan<byte> coilBytes = default)
    {
        byte[] adu = ModbusRequest.BuildRequest(function, slaveId, address, value, registers, coilBytes);
        byte lrc = ComputeLrc(adu);
        string payload = Convert.ToHexString(adu) + lrc.ToString("X2", CultureInfo.InvariantCulture);
        return Encoding.ASCII.GetBytes($":{payload}\r\n");
    }

    /// <summary>LRC 为 ADU 字节和按 8 位取负。</summary>
    public static byte ComputeLrc(ReadOnlySpan<byte> adu)
    {
        int sum = 0;
        foreach (byte value in adu)
            sum += value;

        return (byte)(0x100 - (sum & 0xFF));
    }

    /// <summary>校验 ASCII 帧格式、LRC 与 ADU 内容。</summary>
    public static ModbusResponseResult ParseResponse(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 6 || frame[0] != (byte)':' || frame[^2] != (byte)'\r' || frame[^1] != (byte)'\n')
        {
            return ModbusResponseParser.Invalid(0, null, "ASCII 帧必须以 ':' 开头、以 CRLF 结尾");
        }

        string hex = Encoding.ASCII.GetString(frame[1..^2]);
        if (hex.Length == 0 || (hex.Length & 1) != 0)
        {
            return ModbusResponseParser.Invalid(0, null, "ASCII 帧 HEX 长度必须为偶数且非空");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return ModbusResponseParser.Invalid(0, null, "ASCII 帧含非法 HEX 字符");
        }

        if (bytes.Length < 2)
        {
            return ModbusResponseParser.Invalid(0, null, "ASCII 帧缺少 LRC");
        }

        if (!ValidateLrc(bytes))
        {
            return new ModbusResponseResult(
                ModbusValidationStatus.InvalidCrc,
                bytes[0],
                null,
                null,
                [],
                FormattableString.Invariant($"LRC 不匹配：期望 {bytes[^1]:X2}"));
        }

        return ModbusResponseParser.ParseAdu(bytes.AsSpan(..^1));
    }

    /// <summary>校验包含 LRC 在内的整段字节和是否为 0。</summary>
    public static bool ValidateLrc(ReadOnlySpan<byte> frameWithLrc)
    {
        if (frameWithLrc.Length == 0)
            return false;

        int sum = 0;
        foreach (byte value in frameWithLrc)
            sum += value;

        return (sum & 0xFF) == 0;
    }
}
