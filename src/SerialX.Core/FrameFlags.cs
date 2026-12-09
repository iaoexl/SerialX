namespace SerialX.Core;

/// <summary>
/// 帧标志位。数值与 <c>contracts/serialx.proto</c> 的 <c>FrameFlags</c> 及
/// <c>.sxcap</c> 记录头的 <c>flags</c> 字段一致，不得改动。
/// </summary>
[Flags]
public enum FrameFlags : byte
{
    /// <summary>无标志。</summary>
    None = 0,

    /// <summary>超过 maxFrame 被截断。</summary>
    Truncated = 1,

    /// <summary>校验失败。</summary>
    CrcError = 2,

    /// <summary>时间戳乱序。</summary>
    OutOfOrder = 4,
}
