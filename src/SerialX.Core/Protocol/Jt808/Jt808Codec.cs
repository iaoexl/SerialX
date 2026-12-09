using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace SerialX.Core.Protocol.Jt808;

/// <summary>JT/T 808-2013 封包/解包（ADR-0005）。仅支持不加密、不分包。</summary>
public static class Jt808Codec
{
    public const byte Flag = 0x7E;
    public const byte Escape = 0x7D;

    public static byte[] BuildFrame(ushort messageId, string phoneNumber, ushort serial, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (body.Length > 0x3FF)
            throw new ArgumentException("消息体超过 1023 字节。", nameof(body));

        var plain = new List<byte>(14 + body.Length)
        {
            (byte)(messageId >> 8), (byte)messageId,
            (byte)(Jt808Message.BuildAttributes(body.Length) >> 8),
            (byte)Jt808Message.BuildAttributes(body.Length),
        };
        plain.AddRange(EncodePhone(phoneNumber));
        plain.Add((byte)(serial >> 8));
        plain.Add((byte)serial);
        plain.AddRange(body);
        plain.Add(Xor(CollectionsMarshal.AsSpan(plain)));

        var escaped = new List<byte>(plain.Count + 2) { Flag };
        foreach (byte b in plain)
        {
            if (b == Flag)
            {
                escaped.Add(Escape);
                escaped.Add(0x02);
            }
            else if (b == Escape)
            {
                escaped.Add(Escape);
                escaped.Add(0x01);
            }
            else
            {
                escaped.Add(b);
            }
        }
        escaped.Add(Flag);
        return [.. escaped];
    }

    /// <summary>解析单个完整帧；输入必须是含首尾 0x7E 的一帧。</summary>
    public static bool TryParseFrame(ReadOnlySpan<byte> frame, out Jt808Message? message)
    {
        message = null;
        // 空消息体心跳帧：固定头 12B + 校验 1B + 首尾标志 2B = 15B。
        if (frame.Length < 15 || frame[0] != Flag || frame[^1] != Flag)
            return false;

        var plain = new List<byte>(frame.Length);
        for (int i = 1; i < frame.Length - 1; i++)
        {
            byte b = frame[i];
            if (b == Escape)
            {
                if (i + 1 >= frame.Length - 1)
                    return false;
                byte next = frame[++i];
                b = next switch { 0x01 => Escape, 0x02 => Flag, _ => b };
            }
            plain.Add(b);
        }

        if (plain.Count < 13)
            return false;

        byte checksum = Xor(CollectionsMarshal.AsSpan(plain)[..^1]);
        if (checksum != plain[^1])
            return false;

        ushort id = (ushort)((plain[0] << 8) | plain[1]);
        ushort attributes = (ushort)((plain[2] << 8) | plain[3]);
        int bodyLength = attributes & 0x3FF;
        if (plain.Count - 13 != bodyLength)
            return false;

        string phone = DecodePhone(plain.Skip(4).Take(6).ToArray());
        ushort serial = (ushort)((plain[10] << 8) | plain[11]);
        byte[] body = plain.Skip(12).Take(bodyLength).ToArray();
        message = new Jt808Message(id, attributes, phone, serial, body);
        return true;
    }

    /// <summary>从含多帧的字节流中按 0x7E 边界切出所有完整帧。</summary>
    public static IReadOnlyList<byte[]> SplitFrames(ReadOnlySpan<byte> data)
    {
        var frames = new List<byte[]>();
        int previous = -1;
        for (int i = 0; i < data.Length; i++)
        {
            if (data[i] != Flag)
                continue;

            if (previous >= 0 && i > previous + 1)
                frames.Add(data[previous..(i + 1)].ToArray());
            previous = i;
        }
        return frames;
    }

    public static bool TryParseLocation(Jt808Message message, out Jt808Location? location)
    {
        location = null;
        if (message.MessageId != 0x0200 || message.Body.Length < 28)
            return false;

        ReadOnlySpan<byte> b = message.Body;
        double longitude = ReadUInt32BE(b[8..12]) / 1_000_000.0;
        double latitude = ReadUInt32BE(b[12..16]) / 1_000_000.0;
        double speed = ReadUInt16BE(b[18..20]) / 10.0;
        // 标准 28 字节基本体的时间字段位于偏移 22，长消息体的扩展 TLV 从偏移 28 起。
        string time = DecodeBcdTime(b.Slice(22, 6));
        location = new Jt808Location(longitude, latitude, speed, time);
        return true;
    }

    private static string DecodeBcdTime(ReadOnlySpan<byte> bytes)
    {
        Span<char> digits = stackalloc char[12];
        for (int i = 0; i < bytes.Length; i++)
        {
            int high = bytes[i] >> 4;
            int low = bytes[i] & 0x0F;
            if (high > 9 || low > 9)
                return string.Empty;

            digits[i * 2] = (char)('0' + high);
            digits[i * 2 + 1] = (char)('0' + low);
        }

        return DateTime.TryParseExact(
            digits,
            "yyMMddHHmmss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateTime parsed)
            ? parsed.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            : string.Empty;
    }

    private static byte Xor(ReadOnlySpan<byte> bytes)
    {
        byte result = 0;
        foreach (byte b in bytes)
            result ^= b;
        return result;
    }

    private static byte[] EncodePhone(string phone)
    {
        string digits = new(phone.Where(char.IsDigit).Take(12).ToArray());
        if (digits.Length != 12)
            throw new ArgumentException("终端手机号必须是 12 位数字。", nameof(phone));

        var bytes = new byte[6];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)(((digits[i * 2] - '0') << 4) | (digits[i * 2 + 1] - '0'));
        return bytes;
    }

    private static string DecodePhone(byte[] bytes) =>
        string.Concat(bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

    private static uint ReadUInt32BE(ReadOnlySpan<byte> b) =>
        ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];

    private static ushort ReadUInt16BE(ReadOnlySpan<byte> b) =>
        (ushort)((b[0] << 8) | b[1]);

    public static string ToHex(ReadOnlySpan<byte> bytes) =>
        string.Join(' ', bytes.ToArray().Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
}
