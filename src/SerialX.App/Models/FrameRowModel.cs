using System.Globalization;
using SerialX.App.Services;

namespace SerialX.App.Models;

/// <summary>时间轴中的一行。不可变，便于虚拟列表安全复用。</summary>
public sealed class FrameRowModel
{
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
        DateTimeOffset? capturedAt = null,
        SendEncoding? displayEncoding = null)
    {
        Index = index;
        TsNs = tsNs;
        SessionId = sessionId;
        Direction = direction;
        Length = length;
        DeltaMs = deltaMs;
        Payload = payload;
        AsciiPreview = asciiPreview;
        DisplayEncoding = displayEncoding ?? (asciiPreview ? SendEncoding.Plaintext : SendEncoding.Hex);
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

    /// <summary>创建该行时选定的接收编码；历史行不随模式切换被改写。</summary>
    public SendEncoding DisplayEncoding { get; }

    /// <summary>创建该行时选定的换行方式。</summary>
    public bool AutoWrap { get; }

    /// <summary>完整内容预览：按创建该行时选定的接收编码解码，不再截断。</summary>
    public string Preview => PayloadDecoder.Decode(DisplayEncoding, Payload);

    public string AsciiText => PayloadDecoder.Decode(SendEncoding.Plaintext, Payload);

    public string PayloadHex => PayloadDecoder.ToHex(Payload);
}
