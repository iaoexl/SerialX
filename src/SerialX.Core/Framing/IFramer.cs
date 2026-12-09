namespace SerialX.Core.Framing;

/// <summary>
/// 分帧器：把无边界字节流切成帧。
/// </summary>
/// <remarks>
/// <para>
/// 生命周期约束：<b>一个实例只被一个读循环使用</b>，因此实现无需线程安全。
/// </para>
/// <para>
/// 所有权约束：<see cref="TryReadFrame"/> 产出的 <see cref="ReadOnlyMemory{T}"/> 指向分帧器内部缓冲，
/// 在调用下一次 <see cref="Append"/> 或 <see cref="TryReadFrame"/> 后即失效。
/// 调用方需要保留数据时必须复制（写入抓包、投递到显示队列）。
/// </para>
/// <para>
/// 分帧器<b>不做</b>协议语义判断：不校验 CRC、不解释功能码。那是 <c>Rules</c> 层的职责。
/// </para>
/// </remarks>
public interface IFramer
{
    /// <summary>分帧器种类标识，用于配置与界面展示。</summary>
    FramerKind Kind { get; }

    /// <summary>追加一段新读到的字节。</summary>
    void Append(ReadOnlySpan<byte> chunk);

    /// <summary>尝试取出一帧。返回 <see langword="false"/> 表示当前缓冲内没有完整帧。</summary>
    bool TryReadFrame(out ReadOnlyMemory<byte> frame);

    /// <summary>
    /// 在超时或链路关闭时，把残留的不完整数据作为最后一帧吐出。
    /// 返回 <see langword="false"/> 表示没有残留。
    /// </summary>
    bool TryFlushFrame(out ReadOnlyMemory<byte> frame);

    /// <summary>丢弃全部缓冲，回到初始状态。</summary>
    void Reset();
}
