using System.Globalization;
using System.Text;

namespace SerialX.App.Models;

public enum IntegerWidth
{
    Bits8 = 8,
    Bits16 = 16,
    Bits32 = 32,
    Bits64 = 64,
}

public enum Endianness
{
    Little,
    Big,
}

/// <summary>数据转换的纯函数集合。无副作用，便于与 .NET 标准 API 对拍。</summary>
public static class ConversionModels
{
    static ConversionModels()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static byte[] ParseHex(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string withoutWhitespace = string.Concat(text.Where(static c => !char.IsWhiteSpace(c)));
        string cleaned = withoutWhitespace.Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase);

        if (cleaned.Length == 0 || cleaned.Length % 2 != 0)
        {
            throw new FormatException("HEX 输入必须是偶数长度的十六进制字符串。");
        }

        var bytes = new byte[cleaned.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = byte.Parse(cleaned.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        return bytes;
    }

    public static string ToHex(ReadOnlySpan<byte> data, bool upperCase = true)
    {
        string format = upperCase ? "X2" : "x2";
        var sb = new StringBuilder(data.Length * 3);
        for (int i = 0; i < data.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(data[i].ToString(format, CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    public static string BytesToAscii(ReadOnlySpan<byte> data) => BytesToText(data, "GBK");

    public static byte[] AsciiToBytes(string text) => TextToBytes(text, "GBK");

    public static string BytesToText(ReadOnlySpan<byte> data, string encodingName) =>
        GetTextEncoding(encodingName).GetString(data);

    public static byte[] TextToBytes(string text, string encodingName)
    {
        ArgumentNullException.ThrowIfNull(text);
        return GetTextEncoding(encodingName).GetBytes(text);
    }

    private static Encoding GetTextEncoding(string encodingName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(encodingName);
        return Encoding.GetEncoding(encodingName);
    }

    public static string BytesToUtf8(ReadOnlySpan<byte> data) => Encoding.UTF8.GetString(data);

    public static byte[] Utf8ToBytes(string text) => Encoding.UTF8.GetBytes(text);

    public static string ConvertEncoding(ReadOnlySpan<byte> data, string fromEncoding, string toEncoding)
    {
        Encoding from = Encoding.GetEncoding(fromEncoding);
        Encoding to = Encoding.GetEncoding(toEncoding);
        string text = from.GetString(data);
        return to.GetString(to.GetBytes(text));
    }

    public static string IntegerToRadix(string decimalText, int radix, IntegerWidth width, bool isSigned)
    {
        ArgumentNullException.ThrowIfNull(decimalText);
        if (radix is not (2 or 10 or 16))
        {
            throw new ArgumentOutOfRangeException(nameof(radix), "进制必须是 2、10 或 16。");
        }

        ulong bits = isSigned
            ? unchecked((ulong)ParseSigned(decimalText, width))
            : ParseUnsigned(decimalText, width);

        return radix switch
        {
            2 => Convert.ToString((long)bits, 2).PadLeft((int)width, '0'),
            16 => bits.ToString("X", CultureInfo.InvariantCulture)
                .PadLeft((int)width / 4, '0'),
            _ => isSigned
                ? ((long)bits).ToString(CultureInfo.InvariantCulture)
                : bits.ToString(CultureInfo.InvariantCulture),
        };
    }

    public static string RadixToInteger(string value, int radix, IntegerWidth width, bool isSigned)
    {
        ArgumentNullException.ThrowIfNull(value);
        ulong bits = radix switch
        {
            2 => Convert.ToUInt64(value, 2),
            10 => ParseDecimalAsBits(value, isSigned),
            16 => ulong.Parse(value.Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase),
                NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            _ => throw new ArgumentOutOfRangeException(nameof(radix)),
        };

        int bitCount = (int)width;
        if (width != IntegerWidth.Bits64)
        {
            bits &= (1UL << bitCount) - 1;
        }

        return isSigned && (bits & (1UL << (bitCount - 1))) != 0
            ? SignExtend(bits, bitCount).ToString(CultureInfo.InvariantCulture)
            : bits.ToString(CultureInfo.InvariantCulture);
    }

    public static byte[] IntegerToBytes(string decimalText, IntegerWidth width, bool isSigned, Endianness endian)
    {
        ulong bits = isSigned
            ? unchecked((ulong)ParseSigned(decimalText, width))
            : ParseUnsigned(decimalText, width);

        int byteCount = (int)width / 8;
        var bytes = new byte[byteCount];
        for (int i = 0; i < byteCount; i++)
        {
            bytes[i] = (byte)(bits >> (i * 8));
        }

        if (endian == Endianness.Big)
        {
            Array.Reverse(bytes);
        }

        return bytes;
    }

    public static string BytesToInteger(ReadOnlySpan<byte> bytes, IntegerWidth width, bool isSigned, Endianness endian)
    {
        int byteCount = (int)width / 8;
        if (bytes.Length < byteCount)
        {
            throw new ArgumentException($"需要至少 {byteCount} 字节。", nameof(bytes));
        }

        Span<byte> copy = stackalloc byte[byteCount];
        bytes[..byteCount].CopyTo(copy);
        if (endian == Endianness.Big)
        {
            copy.Reverse();
        }

        ulong bits = 0;
        for (int i = 0; i < byteCount; i++)
        {
            bits |= (ulong)copy[i] << (i * 8);
        }

        return isSigned && (bits & (1UL << (byteCount * 8 - 1))) != 0
            ? SignExtend(bits, byteCount * 8).ToString(CultureInfo.InvariantCulture)
            : bits.ToString(CultureInfo.InvariantCulture);
    }

    public static byte[] FloatToBytes(string value, bool isDouble, Endianness endian)
    {
        byte[] bytes = isDouble
            ? BitConverter.GetBytes(double.Parse(value, CultureInfo.InvariantCulture))
            : BitConverter.GetBytes(float.Parse(value, CultureInfo.InvariantCulture));

        if (endian == Endianness.Big)
        {
            Array.Reverse(bytes);
        }

        return bytes;
    }

    public static string BytesToFloat(ReadOnlySpan<byte> bytes, bool isDouble, Endianness endian)
    {
        int expected = isDouble ? 8 : 4;
        if (bytes.Length < expected)
        {
            throw new ArgumentException($"需要至少 {expected} 字节。", nameof(bytes));
        }

        Span<byte> copy = stackalloc byte[expected];
        bytes[..expected].CopyTo(copy);
        if (endian == Endianness.Big)
        {
            copy.Reverse();
        }

        return isDouble
            ? BitConverter.ToDouble(copy).ToString("R", CultureInfo.InvariantCulture)
            : BitConverter.ToSingle(copy).ToString("R", CultureInfo.InvariantCulture);
    }

    public static string Base64Encode(ReadOnlySpan<byte> data) => Convert.ToBase64String(data);

    public static byte[] Base64Decode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Convert.FromBase64String(text);
    }

    private static ulong ParseUnsigned(string text, IntegerWidth width)
    {
        ulong value = ulong.Parse(text.Trim(), CultureInfo.InvariantCulture);
        int bitCount = (int)width;
        if (width != IntegerWidth.Bits64 && value > (1UL << bitCount) - 1)
        {
            throw new ArgumentOutOfRangeException(nameof(text), "数值超出位宽范围。");
        }

        return value;
    }

    private static long ParseSigned(string text, IntegerWidth width)
    {
        long value = long.Parse(text.Trim(), CultureInfo.InvariantCulture);
        return value switch
        {
            _ when width == IntegerWidth.Bits8 && value is < -128 or > 127 => throw new ArgumentOutOfRangeException(nameof(text)),
            _ when width == IntegerWidth.Bits16 && value is < -32768 or > 32767 => throw new ArgumentOutOfRangeException(nameof(text)),
            _ when width == IntegerWidth.Bits32 && value is < int.MinValue or > int.MaxValue => throw new ArgumentOutOfRangeException(nameof(text)),
            _ => value,
        };
    }

    private static ulong ParseDecimalAsBits(string text, bool isSigned) =>
        isSigned
            ? unchecked((ulong)long.Parse(text.Trim(), CultureInfo.InvariantCulture))
            : ulong.Parse(text.Trim(), CultureInfo.InvariantCulture);

    private static long SignExtend(ulong bits, int bitCount)
    {
        if (bitCount == 64)
        {
            return unchecked((long)bits);
        }

        ulong signBit = 1UL << (bitCount - 1);
        ulong mask = (1UL << bitCount) - 1;
        return (long)((bits & mask) ^ signBit) - (long)signBit;
    }
}
