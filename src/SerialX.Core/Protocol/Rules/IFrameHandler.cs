namespace SerialX.Core.Protocol.Rules;

/// <summary>
/// 帧到达后的处理钩子。返回需要自动发出的帧列表；无回复时返回空列表。
/// </summary>
public interface IFrameHandler
{
    ValueTask<IReadOnlyList<Frame>> HandleAsync(
        Frame frame,
        CancellationToken cancellationToken = default);
}
