using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SerialX.App.Models;

namespace SerialX.App.Services;

/// <summary>
/// 接收区负载解码器：Plaintext / JSON / Base64 / Hex / CBOR / MsgPack。
/// 与 <see cref="PayloadEncoder"/> 的六种编码对应，把收到的字节渲染为可读文本。
/// </summary>
public static class PayloadDecoder
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Encoding StrictGbk = CreateStrictGbk();
    private static readonly JsonSerializerOptions JsonPrettyOptions = new() { WriteIndented = true };

    public static string Decode(SendEncoding encoding, ReadOnlySpan<byte> payload)
    {
        byte[] bytes = payload.ToArray();
        return encoding switch
        {
            SendEncoding.Plaintext => DecodeText(bytes),
            SendEncoding.Json => FormatJson(DecodeText(bytes)),
            SendEncoding.Base64 => Convert.ToBase64String(bytes),
            SendEncoding.Cbor => DecodeCbor(bytes),
            SendEncoding.MsgPack => DecodeMsgPack(bytes),
            _ => ToHex(bytes),
        };
    }

    public static string ToHex(ReadOnlySpan<byte> bytes) =>
        string.Join(' ', bytes.ToArray().Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

    private static Encoding CreateStrictGbk()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding("GBK", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    private static string DecodeText(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 尝试 GBK。
        }

        try
        {
            return StrictGbk.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 最后回退到可打印 ASCII。
        }

        return string.Concat(bytes.ToArray().Select(b => b is >= 0x20 and <= 0x7E ? ((char)b).ToString() : "."));
    }

    private static string FormatJson(string text)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            return JsonSerializer.Serialize(doc.RootElement, JsonPrettyOptions);
        }
        catch (JsonException)
        {
            return text;
        }
    }

    private static void AppendJsonString(StringBuilder sb, string value)
    {
        sb.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20)
                        sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    else
                        sb.Append(c);
                    break;
            }
        }

        sb.Append('"');
    }

    private static void AppendNumber(StringBuilder sb, double value)
    {
        if (double.IsFinite(value) && Math.Abs(value % 1) == 0 && Math.Abs(value) < 9_007_199_254_740_992d)
            sb.Append(((long)value).ToString(CultureInfo.InvariantCulture));
        else
            sb.Append(value.ToString("R", CultureInfo.InvariantCulture));
    }

    private static string DecodeCbor(byte[] bytes)
    {
        try
        {
            var sb = new StringBuilder();
            int pos = 0;
            if (!ReadCborValue(bytes, ref pos, sb, 0))
                return ToHex(bytes);
            return sb.ToString();
        }
        catch (Exception)
        {
            return ToHex(bytes);
        }
    }

    private static bool ReadCborValue(byte[] bytes, ref int pos, StringBuilder sb, int depth)
    {
        if (depth > 32 || pos >= bytes.Length)
            return false;

        byte head = bytes[pos++];
        int major = head >> 5;
        int additional = head & 0x1F;
        ulong value;
        switch (additional)
        {
            case <= 23: value = (ulong)additional; break;
            case 24:
                if (pos + 1 > bytes.Length) return false;
                value = bytes[pos++];
                break;
            case 25:
                if (pos + 2 > bytes.Length) return false;
                value = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(pos, 2));
                pos += 2;
                break;
            case 26:
                if (pos + 4 > bytes.Length) return false;
                value = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(pos, 4));
                pos += 4;
                break;
            case 27:
                if (pos + 8 > bytes.Length) return false;
                value = BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(pos, 8));
                pos += 8;
                break;
            case 31:
                if (major is 2 or 3 or 4 or 5)
                    return ReadCborIndefinite(bytes, ref pos, sb, depth, major);
                return false;
            default:
                return false;
        }

        switch (major)
        {
            case 0:
                sb.Append(value.ToString(CultureInfo.InvariantCulture));
                return true;
            case 1:
                sb.Append(((long)~value).ToString(CultureInfo.InvariantCulture));
                return true;
            case 2:
            case 3:
                if (value > (ulong)(bytes.Length - pos)) return false;
                string text = major == 3
                    ? DecodeText(bytes.AsSpan(pos, (int)value))
                    : ToHex(bytes.AsSpan(pos, (int)value));
                pos += (int)value;
                AppendJsonString(sb, text);
                return true;
            case 4:
                sb.Append('[');
                for (ulong i = 0; i < value; i++)
                {
                    if (i > 0) sb.Append(", ");
                    if (!ReadCborValue(bytes, ref pos, sb, depth + 1)) return false;
                }
                sb.Append(']');
                return true;
            case 5:
                sb.Append('{');
                for (ulong i = 0; i < value; i++)
                {
                    if (i > 0) sb.Append(", ");
                    if (pos >= bytes.Length) return false;
                    byte keyHead = bytes[pos];
                    int keyLen = keyHead >> 5 == 3 ? (keyHead & 0x1F) : -1;
                    if (keyLen is >= 0 and <= 23)
                    {
                        pos++;
                        if (keyLen > bytes.Length - pos) return false;
                        AppendJsonString(sb, DecodeText(bytes.AsSpan(pos, keyLen)));
                        pos += keyLen;
                    }
                    else if (!ReadCborValue(bytes, ref pos, sb, depth + 1))
                    {
                        return false;
                    }
                    sb.Append(": ");
                    if (!ReadCborValue(bytes, ref pos, sb, depth + 1)) return false;
                }
                sb.Append('}');
                return true;
            case 6:
                return ReadCborValue(bytes, ref pos, sb, depth + 1);
            case 7:
                switch (additional)
                {
                    case 20: sb.Append("false"); return true;
                    case 21: sb.Append("true"); return true;
                    case 22:
                    case 23: sb.Append("null"); return true;
                    case 25:
                        if (pos + 2 > bytes.Length) return false;
                        AppendNumber(sb, ReadHalf(bytes.AsSpan(pos, 2)));
                        pos += 2;
                        return true;
                    case 26:
                        if (pos + 4 > bytes.Length) return false;
                        AppendNumber(sb, BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(pos, 4)));
                        pos += 4;
                        return true;
                    case 27:
                        if (pos + 8 > bytes.Length) return false;
                        AppendNumber(sb, BinaryPrimitives.ReadDoubleBigEndian(bytes.AsSpan(pos, 8)));
                        pos += 8;
                        return true;
                    default:
                        sb.Append("null");
                        return true;
                }
            default:
                return false;
        }
    }

    private static bool ReadCborIndefinite(byte[] bytes, ref int pos, StringBuilder sb, int depth, int major)
    {
        if (major == 3)
        {
            sb.Append('"');
            while (pos < bytes.Length)
            {
                if (bytes[pos] == 0xFF) { pos++; sb.Append('"'); return true; }
                int posBefore = pos;
                var chunk = new StringBuilder();
                if (!ReadCborValue(bytes, ref pos, chunk, depth + 1) || pos == posBefore || chunk.Length < 2)
                    return false;
                sb.Append(chunk.ToString(1, chunk.Length - 2));
            }
            return false;
        }

        char open = major == 4 ? '[' : '{';
        char close = major == 4 ? ']' : '}';
        sb.Append(open);
        bool first = true;
        while (pos < bytes.Length)
        {
            if (bytes[pos] == 0xFF) { pos++; sb.Append(close); return true; }
            if (!first) sb.Append(", ");
            first = false;
            if (!ReadCborValue(bytes, ref pos, sb, depth + 1)) return false;
            if (major == 5)
            {
                sb.Append(": ");
                if (!ReadCborValue(bytes, ref pos, sb, depth + 1)) return false;
            }
        }
        return false;
    }

    private static double ReadHalf(ReadOnlySpan<byte> bytes)
    {
        ushort h = BinaryPrimitives.ReadUInt16BigEndian(bytes);
        int sign = (h & 0x8000) != 0 ? -1 : 1;
        int exp = (h >> 10) & 0x1F;
        int mant = h & 0x03FF;
        if (exp == 0)
            return sign * Math.ScaleB(mant, -24);
        if (exp == 31)
            return mant == 0 ? double.PositiveInfinity * sign : double.NaN;
        return sign * Math.ScaleB(mant + 1024, exp - 25);
    }

    private static string DecodeMsgPack(byte[] bytes)
    {
        try
        {
            var sb = new StringBuilder();
            int pos = 0;
            if (!ReadMsgPackValue(bytes, ref pos, sb, 0))
                return ToHex(bytes);
            return sb.ToString();
        }
        catch (Exception)
        {
            return ToHex(bytes);
        }
    }

    private static bool ReadMsgPackValue(byte[] bytes, ref int pos, StringBuilder sb, int depth)
    {
        if (depth > 32 || pos >= bytes.Length)
            return false;

        byte tag = bytes[pos++];
        if (tag <= 0x7F) { sb.Append(tag.ToString(CultureInfo.InvariantCulture)); return true; }
        if (tag >= 0xE0) { sb.Append(((sbyte)tag).ToString(CultureInfo.InvariantCulture)); return true; }
        if (tag >= 0xA0 && tag <= 0xBF) return AppendMsgPackString(bytes, ref pos, sb, tag & 0x1F, fixedLength: true);
        if (tag >= 0x90 && tag <= 0x9F) return ReadMsgPackArray(bytes, ref pos, sb, depth, tag & 0x0F);
        if (tag >= 0x80 && tag <= 0x8F) return ReadMsgPackMap(bytes, ref pos, sb, depth, tag & 0x0F);

        switch (tag)
        {
            case 0xC0: sb.Append("null"); return true;
            case 0xC2: sb.Append("false"); return true;
            case 0xC3: sb.Append("true"); return true;
            case 0xCA:
                if (pos + 4 > bytes.Length) return false;
                AppendNumber(sb, BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(pos, 4)));
                pos += 4;
                return true;
            case 0xCB:
                if (pos + 8 > bytes.Length) return false;
                AppendNumber(sb, BinaryPrimitives.ReadDoubleBigEndian(bytes.AsSpan(pos, 8)));
                pos += 8;
                return true;
            case 0xCC: return AppendInt(bytes, ref pos, sb, 1, false);
            case 0xCD: return AppendInt(bytes, ref pos, sb, 2, false);
            case 0xCE: return AppendInt(bytes, ref pos, sb, 4, false);
            case 0xCF: return AppendInt(bytes, ref pos, sb, 8, false);
            case 0xD0: return AppendInt(bytes, ref pos, sb, 1, true);
            case 0xD1: return AppendInt(bytes, ref pos, sb, 2, true);
            case 0xD2: return AppendInt(bytes, ref pos, sb, 4, true);
            case 0xD3: return AppendInt(bytes, ref pos, sb, 8, true);
            case 0xC4: return AppendMsgPackBin(bytes, ref pos, sb, 1);
            case 0xC5: return AppendMsgPackBin(bytes, ref pos, sb, 2);
            case 0xC6: return AppendMsgPackBin(bytes, ref pos, sb, 4);
            case 0xD9: return AppendMsgPackString(bytes, ref pos, sb, 1, fixedLength: false);
            case 0xDA: return AppendMsgPackString(bytes, ref pos, sb, 2, fixedLength: false);
            case 0xDB: return AppendMsgPackString(bytes, ref pos, sb, 4, fixedLength: false);
            case 0xDC: return ReadMsgPackArray(bytes, ref pos, sb, depth, 2);
            case 0xDD: return ReadMsgPackArray(bytes, ref pos, sb, depth, 4);
            case 0xDE: return ReadMsgPackMap(bytes, ref pos, sb, depth, 2);
            case 0xDF: return ReadMsgPackMap(bytes, ref pos, sb, depth, 4);
            default:
                return false;
        }
    }

    private static bool AppendInt(byte[] bytes, ref int pos, StringBuilder sb, int width, bool signed)
    {
        if (width > bytes.Length - pos) return false;
        ReadOnlySpan<byte> span = bytes.AsSpan(pos, width);
        pos += width;
        if (signed)
        {
            long value = width switch
            {
                1 => (sbyte)span[0],
                2 => BinaryPrimitives.ReadInt16BigEndian(span),
                4 => BinaryPrimitives.ReadInt32BigEndian(span),
                _ => BinaryPrimitives.ReadInt64BigEndian(span),
            };
            sb.Append(value.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            ulong value = width switch
            {
                1 => span[0],
                2 => BinaryPrimitives.ReadUInt16BigEndian(span),
                4 => BinaryPrimitives.ReadUInt32BigEndian(span),
                _ => BinaryPrimitives.ReadUInt64BigEndian(span),
            };
            sb.Append(value.ToString(CultureInfo.InvariantCulture));
        }
        return true;
    }

    private static bool ReadLength(byte[] bytes, ref int pos, int width, out int length)
    {
        length = 0;
        if (width > bytes.Length - pos) return false;
        ReadOnlySpan<byte> span = bytes.AsSpan(pos, width);
        pos += width;
        ulong value = width switch
        {
            1 => span[0],
            2 => BinaryPrimitives.ReadUInt16BigEndian(span),
            _ => BinaryPrimitives.ReadUInt32BigEndian(span),
        };
        if (value > int.MaxValue || value > (ulong)(bytes.Length - pos)) return false;
        length = (int)value;
        return true;
    }

    private static bool AppendMsgPackString(byte[] bytes, ref int pos, StringBuilder sb, int lengthOrWidth, bool fixedLength)
    {
        int length = fixedLength ? lengthOrWidth : 0;
        if (!fixedLength && !ReadLength(bytes, ref pos, lengthOrWidth, out length))
            return false;
        if (length > bytes.Length - pos)
            return false;

        AppendJsonString(sb, DecodeText(bytes.AsSpan(pos, length)));
        pos += length;
        return true;
    }

    private static bool AppendMsgPackBin(byte[] bytes, ref int pos, StringBuilder sb, int width)
    {
        if (!ReadLength(bytes, ref pos, width, out int length)) return false;
        AppendJsonString(sb, ToHex(bytes.AsSpan(pos, length)));
        pos += length;
        return true;
    }

    private static bool ReadMsgPackArray(byte[] bytes, ref int pos, StringBuilder sb, int depth, int countOrWidth)
    {
        int count;
        if (countOrWidth <= 15 && countOrWidth >= 0)
            count = countOrWidth;
        else if (!ReadLength(bytes, ref pos, countOrWidth, out count))
            return false;

        sb.Append('[');
        for (int i = 0; i < count; i++)
        {
            if (i > 0) sb.Append(", ");
            if (!ReadMsgPackValue(bytes, ref pos, sb, depth + 1)) return false;
        }
        sb.Append(']');
        return true;
    }

    private static bool ReadMsgPackMap(byte[] bytes, ref int pos, StringBuilder sb, int depth, int countOrWidth)
    {
        int count;
        if (countOrWidth <= 15 && countOrWidth >= 0)
            count = countOrWidth;
        else if (!ReadLength(bytes, ref pos, countOrWidth, out count))
            return false;

        sb.Append('{');
        for (int i = 0; i < count; i++)
        {
            if (i > 0) sb.Append(", ");
            if (!ReadMsgPackValue(bytes, ref pos, sb, depth + 1)) return false;
            sb.Append(": ");
            if (!ReadMsgPackValue(bytes, ref pos, sb, depth + 1)) return false;
        }
        sb.Append('}');
        return true;
    }
}
