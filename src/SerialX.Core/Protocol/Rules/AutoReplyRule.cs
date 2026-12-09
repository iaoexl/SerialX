namespace SerialX.Core.Protocol.Rules;

/// <summary>命中后自动生成一帧 TX 回复的规则。</summary>
public sealed record AutoReplyRule
{
    public AutoReplyRule(
        string name,
        Func<Frame, bool> match,
        Func<Frame, byte[]> buildReply,
        ushort? replySessionId = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("规则名不能为空。", nameof(name));

        Name = name;
        Match = match ?? throw new ArgumentNullException(nameof(match));
        BuildReply = buildReply ?? throw new ArgumentNullException(nameof(buildReply));
        ReplySessionId = replySessionId;
    }

    public string Name { get; }

    public Func<Frame, bool> Match { get; }

    public Func<Frame, byte[]> BuildReply { get; }

    public ushort? ReplySessionId { get; }

    /// <summary>以源帧时间戳递增生成 TX 帧；负载由规则委托提供。</summary>
    public Frame CreateReply(Frame source) => new(
        source.TsNs + 1,
        ReplySessionId ?? source.SessionId,
        Direction.Tx,
        FrameFlags.None,
        BuildReply(source));
}
