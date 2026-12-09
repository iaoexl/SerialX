namespace SerialX.Core;

/// <summary>
/// 一帧数据。热路径对象，必须是值类型以避免装箱与额外分配。
/// </summary>
/// <param name="TsNs">单调时钟纳秒。基准与 <c>epochUtcNs</c> 的关系见 <c>contracts/capture-spec.md</c> 第 2 节。</param>
/// <param name="SessionId">会话序号，与 <see cref="ISession.Id"/> 的数值部分对应。</param>
/// <param name="Direction">数据方向。</param>
/// <param name="Flags">标志位，见 <see cref="FrameFlags"/>。</param>
/// <param name="Payload">
/// 负载。<b>仅在下一个帧被产出之前有效</b>——它指向分帧器的内部缓冲，调用方若需保留必须自行复制。
/// </param>
public readonly record struct Frame(
    ulong TsNs,
    ushort SessionId,
    Direction Direction,
    FrameFlags Flags,
    ReadOnlyMemory<byte> Payload)
{
    /// <summary>负载字节数。</summary>
    public int Length => Payload.Length;

    /// <summary>是否为引擎事件帧（无负载）。</summary>
    public bool IsEvent => Direction == Direction.Event;
}
