namespace SerialX.Core.Protocol.Rules;

/// <summary>
/// 按顺序执行触发器并生成自动回复。纯 Core 实现；脚本 hook 由外部委托注入，
/// 引擎本身不引用 Automation，也不启动进程。
/// </summary>
public sealed class RuleEngine : IFrameHandler
{
    private readonly List<AutoReplyRule> _replies = [];
    private readonly List<FrameTrigger> _triggers = [];
    private readonly Func<string, CancellationToken, ValueTask>? _scriptHook;

    public RuleEngine(Func<string, CancellationToken, ValueTask>? scriptHook = null)
    {
        _scriptHook = scriptHook;
    }

    public IReadOnlyList<AutoReplyRule> Replies => _replies;

    public IReadOnlyList<FrameTrigger> Triggers => _triggers;

    /// <summary>最近一次处理的上下文，供调用方读取时间与变量。</summary>
    public TriggerContext? LastContext { get; private set; }

    public void AddReply(AutoReplyRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        _replies.Add(rule);
    }

    public void AddTrigger(FrameTrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        _triggers.Add(trigger);
    }

    public async ValueTask<IReadOnlyList<Frame>> HandleAsync(
        Frame frame,
        CancellationToken cancellationToken = default)
    {
        var context = new TriggerContext(_scriptHook);
        LastContext = context;

        for (int i = 0; i < _triggers.Count; i++)
        {
            FrameTrigger trigger = _triggers[i];
            if (trigger.Match(frame))
            {
                await trigger.OnTriggered(frame, context, cancellationToken).ConfigureAwait(false);
            }
        }

        var replies = new List<Frame>();
        for (int i = 0; i < _replies.Count; i++)
        {
            AutoReplyRule rule = _replies[i];
            if (rule.Match(frame))
            {
                replies.Add(rule.CreateReply(frame));
            }
        }

        return replies;
    }
}
