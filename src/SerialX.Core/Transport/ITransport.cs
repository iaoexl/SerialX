namespace SerialX.Core.Transport;

/// <summary>
/// 一条数据链路的抽象。实现者只负责字节的进出，<b>不解析内容、不分帧</b>。
/// </summary>
/// <remarks>
/// 实现约定：
/// <list type="bullet">
/// <item>所有方法必须是异步且不阻塞调用线程。</item>
/// <item><see cref="ReadAsync"/> 在链路断开时应返回 0 或抛出 <see cref="IOException"/>，
/// 由会话层决定是否重连；实现方不得自行吞掉错误。</item>
/// <item>实现方不得持有 UI 类型，也不得引用 <c>SerialX.Core.Framing</c> 之上的任何东西。</item>
/// </list>
/// </remarks>
public interface ITransport : IAsyncDisposable
{
    /// <summary>链路描述，如 <c>COM3</c>、<c>tcp://192.168.1.10:8080</c>。创建后不变。</summary>
    string Id { get; }

    /// <summary>当前状态快照。</summary>
    TransportStatus Status { get; }

    /// <summary>打开链路。重复调用应幂等。</summary>
    ValueTask OpenAsync(CancellationToken cancellationToken = default);

    /// <summary>关闭链路。已关闭时幂等。</summary>
    ValueTask CloseAsync();

    /// <summary>写入全部数据，返回实际写入字节数。</summary>
    ValueTask<int> WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default);

    /// <summary>
    /// 读取若干字节。<paramref name="buffer"/> 由调用方从池中租借，实现方不得保留其引用。
    /// 返回 0 表示对端已关闭。
    /// </summary>
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default);

    /// <summary>
    /// 传输是否自带消息边界（如 MQTT）。为 true 时 <see cref="SerialX.Core.Session"/>
    /// 跳过分帧器，每次 <see cref="ReadAsync"/> 返回的内容即为一帧，避免空闲分帧引入延迟与粘包。
    /// </summary>
    bool PreserveMessageBoundary => false;
}
