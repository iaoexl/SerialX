namespace SerialX.Core;

/// <summary>
/// 数据方向。数值与 <c>contracts/serialx.proto</c> 的 <c>Direction</c> 及
/// <c>.sxcap</c> 记录头的 <c>dir</c> 字段一致，不得改动。
/// </summary>
public enum Direction : byte
{
    /// <summary>未指定，仅用于契约占位。</summary>
    Unspecified = 0,

    /// <summary>从链路收到的数据。</summary>
    Rx = 1,

    /// <summary>发往链路的数据。</summary>
    Tx = 2,

    /// <summary>引擎事件（连接建立、重连、错误等），无负载。</summary>
    Event = 3,
}
