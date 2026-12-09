namespace SerialX.Core.Transport;

/// <summary>传输层会话状态。与 <c>contracts/serialx.proto</c> 的 <c>SessionState</c> 对应。</summary>
public enum TransportState
{
    /// <summary>未打开。</summary>
    Closed = 0,

    /// <summary>正在打开。</summary>
    Opening = 1,

    /// <summary>已打开，可收发。</summary>
    Open = 2,

    /// <summary>已断开，正在按策略重连。</summary>
    Reconnecting = 3,

    /// <summary>打开失败或不可恢复的错误。</summary>
    Failed = 4,
}
