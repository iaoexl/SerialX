using System.IO;

namespace SerialX.Core.Transport;

/// <summary>
/// 表示传输层的预期、可恢复超时（如 UDP 空闲读超时、TCP 连接超时）。
/// <para>
/// Session 读循环把本类型与带 <see cref="TimeoutMarkerKey"/> 标记的
/// <see cref="IOException"/> 都视为"可恢复超时"，两者等价，Transport 可任选一种信号方式。
/// </para>
/// </summary>
public sealed class TransportTimeoutException : IOException
{
    /// <summary>IOException.Data 中标记可恢复超时的键。</summary>
    public const string TimeoutMarkerKey = "SerialX.Transport.Timeout";

    public TransportTimeoutException(string message)
        : base(message)
    {
        Data[TimeoutMarkerKey] = true;
    }

    public TransportTimeoutException(string message, Exception innerException)
        : base(message, innerException)
    {
        Data[TimeoutMarkerKey] = true;
    }
}
