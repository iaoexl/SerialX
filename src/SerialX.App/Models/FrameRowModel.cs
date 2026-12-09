using System.Globalization;
using System.Text;

namespace SerialX.App.Models;

/// <summary>时间轴中的一行。不可变，便于虚拟列表安全复用。</summary>
public sealed class FrameRowModel
{
    private const int MaxPreviewBytes = 32;
    private const int MaxPreviewChars = 64;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Encoding StrictGbk = CreateStrictGbk();

    public FrameRowModel(
        int index,
        ulong tsNs,
        ushort sessionId,
        string direction,
        int length,
        double deltaMs,
        byte[] payload,
        bool asciiPreview = false,
        bool autoWrap = true,
        DateTimeOffset? capturedAt = null)
    {
        Index = index;
        TsNs = tsNs;
        SessionId = sessionId;
        Direction = direction;
        Length = length;
        DeltaMs = deltaMs;
        Payload = payload;
        AsciiPreview = asciiPreview;
        AutoWrap = autoWrap;
        CapturedAt = capturedAt ?? DateTimeOffset.Now;
    }

    public int Index { get; }

    public ulong TsNs { get; }

    public ushort SessionId { get; }

    public string Direction { get; }

    public int Length { get; }

    /// <summary>与上一帧的时间间隔（毫秒），注入时间基准下的测量值。</summary>
    public double DeltaMs { get; }

    public byte[] Payload { get; }

    public DateTimeOffset CapturedAt { get; }

    public string TimeText => CapturedAt.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture);

    public string DeltaText => DeltaMs.ToString("F3", CultureInfo.InvariantCulture) + " ms";

    /// <summary>创建该行时选定的显示模式；历史行不随模式切换被改写。</summary>
    public bool AsciiPreview { get; }

    /// <summary>创建该行时选定的换行方式。</summary>
    public bool AutoWrap { get; }

    public string Preview
    {
        get
        {
            if (AsciiPreview)
            {
                string text = DecodeText(Payload);
                return text.Length > MaxPreviewChars
                    ? text[..MaxPreviewChars] + " …"
                    : text;
            }

            int count = Math.Min(Payload.Length, MaxPreviewBytes);
            string hex = string.Join(' ', Payload.AsSpan(0, count).ToArray()
                .Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
            return Payload.Length > count ? hex + " …" : hex;
        }
    }

    public string AsciiText => DecodeText(Payload);

    public string PayloadHex => string.Join(' ', Payload.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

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
            // 继续尝试 GBK。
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
}
