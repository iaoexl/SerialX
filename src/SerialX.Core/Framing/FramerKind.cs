namespace SerialX.Core.Framing;

/// <summary>分帧策略种类。对应 <c>contracts/schemas/session.schema.json</c> 的 <c>framer.type</c>。</summary>
public enum FramerKind
{
    /// <summary>按空闲超时切帧，通用串口默认策略。</summary>
    Idle,

    /// <summary>按分隔符切帧，适合 AT 指令等文本协议。</summary>
    Delimiter,

    /// <summary>按固定长度切帧。</summary>
    FixedLength,

    /// <summary>按帧头 + 长度字段切帧，适合二进制协议。</summary>
    LengthField,
}
