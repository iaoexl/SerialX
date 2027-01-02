using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SerialX.App.Models;

namespace SerialX.App.Services;

/// <summary>
/// 发送区负载编码器：Plaintext / JSON / Base64 / Hex / CBOR / MsgPack。
/// CBOR（RFC 8949）与 MessagePack 由 JSON 输入转换而来，无需外部 NuGet 依赖。
/// </summary>
public static class PayloadEncoder
{
    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static byte[]? Encode(SendEncoding encoding, string input, out string? error)
    {
        error = null;
        switch (encoding)
        {
            case SendEncoding.Plaintext:
                return Encoding.UTF8.GetBytes(input);

            case SendEncoding.Json:
                if (!TryParseJson(input, out JsonDocument? jsonDoc, out error))
                    return null;
                using (jsonDoc)
                    return Encoding.UTF8.GetBytes(input);

            case SendEncoding.Base64:
                try
                {
                    string cleaned = RemoveWhitespace(input);
                    return Convert.FromBase64String(cleaned);
                }
                catch (FormatException)
                {
                    error = "Base64 输入包含非法字符或长度不正确。";
                    return null;
                }

            case SendEncoding.Hex:
                return TryParseHex(input, out byte[]? hex, out error) ? hex : null;

            case SendEncoding.Cbor:
                if (!TryParseJson(input, out JsonDocument? cborDoc, out error))
                    return null;
                using (cborDoc)
                {
                    var writer = new CborWriter();
                    writer.WriteValue(cborDoc!.RootElement);
                    return writer.ToArray();
                }

            case SendEncoding.MsgPack:
                if (!TryParseJson(input, out JsonDocument? packDoc, out error))
                    return null;
                using (packDoc)
                {
                    var writer = new MessagePackWriter();
                    writer.WriteValue(packDoc!.RootElement);
                    return writer.ToArray();
                }

            default:
                error = $"不支持的发送编码：{encoding}";
                return null;
        }
    }

    private static bool TryParseJson(string input, out JsonDocument? document, out string? error)
    {
        document = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = "JSON 输入不能为空。";
            return false;
        }

        try
        {
            document = JsonDocument.Parse(input, JsonOptions);
            error = null;
            return true;
        }
        catch (JsonException ex)
        {
            error = $"JSON 格式无效：{ex.Message}";
            return false;
        }
    }

    private static string RemoveWhitespace(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (!char.IsWhiteSpace(c))
                sb.Append(c);
        }

        return sb.ToString();
    }

    private static bool TryParseHex(string input, out byte[]? bytes, out string? error)
    {
        bytes = null;
        string cleaned = RemoveWhitespace(input);
        if (cleaned.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[2..];
        if (cleaned.Length == 0 || cleaned.Length % 2 != 0)
        {
            error = "HEX 输入必须是偶数长度的十六进制字符串。";
            return false;
        }

        try
        {
            var parsed = new byte[cleaned.Length / 2];
            for (int i = 0; i < parsed.Length; i++)
                parsed[i] = byte.Parse(cleaned.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            bytes = parsed;
            error = null;
            return true;
        }
        catch (FormatException)
        {
            error = "HEX 输入包含非法字符。";
            return false;
        }
    }

    private static void WriteHead(this List<byte> output, int major, ulong value)
    {
        byte prefix = (byte)(major << 5);
        if (value < 24)
        {
            output.Add((byte)(prefix | value));
        }
        else if (value <= byte.MaxValue)
        {
            output.Add((byte)(prefix | 24));
            output.Add((byte)value);
        }
        else if (value <= ushort.MaxValue)
        {
            output.Add((byte)(prefix | 25));
            Span<byte> buf = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(buf, (ushort)value);
            output.AddRange(buf.ToArray());
        }
        else if (value <= uint.MaxValue)
        {
            output.Add((byte)(prefix | 26));
            Span<byte> buf = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(buf, (uint)value);
            output.AddRange(buf.ToArray());
        }
        else
        {
            output.Add((byte)(prefix | 27));
            Span<byte> buf = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(buf, value);
            output.AddRange(buf.ToArray());
        }
    }

    private static void WriteUInt16Big(this List<byte> output, ushort value)
    {
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buf, value);
        output.AddRange(buf.ToArray());
    }

    private static void WriteUInt32Big(this List<byte> output, uint value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, value);
        output.AddRange(buf.ToArray());
    }

    private static void WriteDoubleBig(this List<byte> output, double value)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(buf, value);
        output.AddRange(buf.ToArray());
    }

    private static (bool IsInteger, long Signed, ulong Unsigned, double Double) ReadJsonNumber(JsonElement element)
    {
        if (element.TryGetInt64(out long signed))
            return (true, signed, 0, signed);
        if (element.TryGetUInt64(out ulong unsigned))
            return (true, 0, unsigned, unsigned);
        return (false, 0, 0, element.GetDouble());
    }

    private sealed class CborWriter
    {
        private readonly List<byte> _output = new();

        public byte[] ToArray() => _output.ToArray();

        public void WriteValue(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Null:
                    _output.Add(0xF6);
                    break;
                case JsonValueKind.False:
                    _output.Add(0xF4);
                    break;
                case JsonValueKind.True:
                    _output.Add(0xF5);
                    break;
                case JsonValueKind.String:
                    byte[] text = Encoding.UTF8.GetBytes(element.GetString()!);
                    _output.WriteHead(3, (ulong)text.Length);
                    _output.AddRange(text);
                    break;
                case JsonValueKind.Number:
                    WriteNumber(element);
                    break;
                case JsonValueKind.Array:
                    int count = element.GetArrayLength();
                    _output.WriteHead(4, (ulong)count);
                    foreach (JsonElement item in element.EnumerateArray())
                        WriteValue(item);
                    break;
                case JsonValueKind.Object:
                    int fields = 0;
                    foreach (JsonProperty _ in element.EnumerateObject())
                        fields++;
                    _output.WriteHead(5, (ulong)fields);
                    foreach (JsonProperty property in element.EnumerateObject())
                    {
                        byte[] name = Encoding.UTF8.GetBytes(property.Name);
                        _output.WriteHead(3, (ulong)name.Length);
                        _output.AddRange(name);
                        WriteValue(property.Value);
                    }
                    break;
                default:
                    _output.Add(0xF6);
                    break;
            }
        }

        private void WriteNumber(JsonElement element)
        {
            (bool isInteger, long signed, ulong unsigned, double number) = ReadJsonNumber(element);
            if (isInteger)
            {
                if (signed >= 0)
                    _output.WriteHead(0, (ulong)signed);
                else
                    _output.WriteHead(1, unchecked((ulong)(-1 - signed)));
                return;
            }

            _output.Add(0xFB);
            _output.WriteDoubleBig(number);
        }
    }

    private sealed class MessagePackWriter
    {
        private readonly List<byte> _output = new();

        public byte[] ToArray() => _output.ToArray();

        public void WriteValue(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Null:
                    _output.Add(0xC0);
                    break;
                case JsonValueKind.False:
                    _output.Add(0xC2);
                    break;
                case JsonValueKind.True:
                    _output.Add(0xC3);
                    break;
                case JsonValueKind.String:
                    WriteString(element.GetString()!);
                    break;
                case JsonValueKind.Number:
                    WriteNumber(element);
                    break;
                case JsonValueKind.Array:
                    WriteArrayHeader(element.GetArrayLength());
                    foreach (JsonElement item in element.EnumerateArray())
                        WriteValue(item);
                    break;
                case JsonValueKind.Object:
                    int count = 0;
                    foreach (JsonProperty _ in element.EnumerateObject())
                        count++;
                    WriteMapHeader(count);
                    foreach (JsonProperty property in element.EnumerateObject())
                    {
                        WriteString(property.Name);
                        WriteValue(property.Value);
                    }
                    break;
                default:
                    _output.Add(0xC0);
                    break;
            }
        }

        private void WriteString(string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            int length = bytes.Length;
            if (length <= 31)
                _output.Add((byte)(0xA0 | length));
            else if (length <= byte.MaxValue)
            {
                _output.Add(0xD9);
                _output.Add((byte)length);
            }
            else if (length <= ushort.MaxValue)
            {
                _output.Add(0xDA);
                _output.WriteUInt16Big((ushort)length);
            }
            else
            {
                _output.Add(0xDB);
                _output.WriteUInt32Big((uint)length);
            }

            _output.AddRange(bytes);
        }

        private void WriteArrayHeader(int count)
        {
            if (count <= 15)
                _output.Add((byte)(0x90 | count));
            else if (count <= ushort.MaxValue)
            {
                _output.Add(0xDC);
                _output.WriteUInt16Big((ushort)count);
            }
            else
            {
                _output.Add(0xDD);
                _output.WriteUInt32Big((uint)count);
            }
        }

        private void WriteMapHeader(int count)
        {
            if (count <= 15)
                _output.Add((byte)(0x80 | count));
            else if (count <= ushort.MaxValue)
            {
                _output.Add(0xDE);
                _output.WriteUInt16Big((ushort)count);
            }
            else
            {
                _output.Add(0xDF);
                _output.WriteUInt32Big((uint)count);
            }
        }

        private void WriteNumber(JsonElement element)
        {
            (bool isInteger, long signed, ulong unsigned, double number) = ReadJsonNumber(element);
            if (!isInteger)
            {
                _output.Add(0xCB);
                _output.WriteDoubleBig(number);
                return;
            }

            if (signed >= 0)
            {
                if (signed <= 0x7F)
                {
                    _output.Add((byte)signed);
                }
                else if (signed <= byte.MaxValue)
                {
                    _output.Add(0xCC);
                    _output.Add((byte)signed);
                }
                else if (signed <= ushort.MaxValue)
                {
                    _output.Add(0xCD);
                    _output.WriteUInt16Big((ushort)signed);
                }
                else if (signed <= uint.MaxValue)
                {
                    _output.Add(0xCE);
                    _output.WriteUInt32Big((uint)signed);
                }
                else
                {
                    _output.Add(0xCF);
                    Span<byte> buf = stackalloc byte[8];
                    BinaryPrimitives.WriteUInt64BigEndian(buf, (ulong)signed);
                    _output.AddRange(buf.ToArray());
                }
            }
            else if (signed >= -32)
            {
                _output.Add(unchecked((byte)(0xE0 | (signed & 0x1F))));
            }
            else if (signed >= sbyte.MinValue)
            {
                _output.Add(0xD0);
                _output.Add(unchecked((byte)signed));
            }
            else if (signed >= short.MinValue)
            {
                _output.Add(0xD1);
                _output.WriteUInt16Big(unchecked((ushort)signed));
            }
            else if (signed >= int.MinValue)
            {
                _output.Add(0xD2);
                _output.WriteUInt32Big(unchecked((uint)signed));
            }
            else
            {
                _output.Add(0xD3);
                Span<byte> buf = stackalloc byte[8];
                BinaryPrimitives.WriteInt64BigEndian(buf, signed);
                _output.AddRange(buf.ToArray());
            }

            _ = unsigned;
        }
    }
}
