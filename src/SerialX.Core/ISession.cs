namespace SerialX.Core;

/// <summary>
/// 一个会话：一条传输 + 一个分帧器 + 一组规则 + 一个抓包写入器。
/// UI 与脚本只与这个接口交互，不接触具体传输实现。
/// </summary>
public interface ISession : IAsyncDisposable
{
    /// <summary>会话 ID，与 <see cref="Frame.SessionId"/> 一致。</summary>
    ushort Id { get; }

    /// <summary>用户可见的会话名。</summary>
    string Name { get; }

    /// <summary>当前传输状态。</summary>
    Transport.TransportStatus Status { get; }

    /// <summary>发送一帧。若分帧器配置了帧尾校验，由规则层在发送前附加。</summary>
    ValueTask SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default);

    /// <summary>
    /// 等待一帧符合条件的响应。超时抛 <see cref="TimeoutException"/>。
    /// </summary>
    ValueTask<Frame> ExpectAsync(ExpectOptions options, CancellationToken cancellationToken = default);

    /// <summary>订阅到达的帧。返回的对象 Dispose 后取消订阅。</summary>
    IDisposable OnFrame(Action<Frame> handler);
}
