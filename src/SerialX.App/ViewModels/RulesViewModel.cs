using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.Core;
using SerialX.Core.Protocol.Rules;

namespace SerialX.App.ViewModels;

public enum RuleItemKind
{
    AutoReply,
    Trigger,
}

public sealed partial class RuleItem : ObservableObject
{
    [ObservableProperty] private RuleItemKind _kind = RuleItemKind.AutoReply;
    [ObservableProperty] private string _name = "新规则";
    [ObservableProperty] private string _matchHex = string.Empty;
    [ObservableProperty] private string _replyHex = string.Empty;
    [ObservableProperty] private string _scriptName = string.Empty;
    [ObservableProperty] private bool _enabled = true;

    public AutoReplyRule? ToAutoReplyRule()
    {
        if (!Enabled || Kind != RuleItemKind.AutoReply)
            return null;

        byte[] match = ParseHex(MatchHex, Name);
        byte[] reply = ParseHex(ReplyHex, Name);
        if (reply.Length == 0)
            return null;

        return new AutoReplyRule(
            Name,
            frame => frame.Payload.Span.StartsWith(match),
            _ => reply);
    }

    public FrameTrigger? ToFrameTrigger()
    {
        if (!Enabled || Kind != RuleItemKind.Trigger)
            return null;

        byte[] match = ParseHex(MatchHex, Name);
        string script = ScriptName.Trim();
        return new FrameTrigger(
            Name,
            frame => frame.Payload.Span.StartsWith(match),
            (_, context, cancellationToken) =>
            {
                context.SetVariable("lastFrameSession", string.Empty);
                return script.Length == 0
                    ? ValueTask.CompletedTask
                    : context.RunScriptAsync(script, cancellationToken);
            });
    }

    private static byte[] ParseHex(string text, string ruleName)
    {
        string clean = text.Replace(" ", string.Empty).Replace(",", string.Empty)
            .Replace("\t", string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty)
            .Replace("0x", string.Empty).Replace("0X", string.Empty);
        if (clean.Length == 0)
            return [];
        if ((clean.Length & 1) != 0)
            throw new FormatException($"{ruleName} 的 HEX 必须是偶数长度。");

        return Convert.FromHexString(clean);
    }
}

/// <summary>把 Core 规则引擎接到时间轴 RX 帧与会话 TX 发送。</summary>
public sealed partial class RulesViewModel : ObservableObject
{
    private readonly Func<string, CancellationToken, ValueTask>? _scriptHook;
    private readonly IReadOnlyList<RuleItemKind> _kinds = Enum.GetValues<RuleItemKind>();
    private SessionManager? _manager;

    [ObservableProperty] private string _lastAction = "未应用规则";

    public RulesViewModel(Func<string, CancellationToken, ValueTask>? scriptHook = null)
    {
        _scriptHook = scriptHook;
        ApplyRules();
    }

    public ObservableCollection<RuleItem> Rules { get; } = [];

    public IReadOnlyList<RuleItemKind> Kinds => _kinds;

    public RuleEngine Engine { get; private set; } = new();

    public void Attach(SessionManager manager, TimelineViewModel timeline)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(timeline);
        _manager = manager;
        timeline.FramePublished += OnFramePublished;
    }

    [RelayCommand]
    private void AddRule()
    {
        Rules.Add(new RuleItem());
        ApplyRules();
    }

    [RelayCommand]
    private void RemoveRule(RuleItem? item)
    {
        if (item is not null)
            Rules.Remove(item);
        ApplyRules();
    }

    [RelayCommand]
    private void Apply()
    {
        ApplyRules();
    }

    public void ApplyRules()
    {
        Engine = new RuleEngine(_scriptHook);
        try
        {
            int replies = 0;
            int triggers = 0;
            foreach (RuleItem item in Rules)
            {
                AutoReplyRule? reply = item.ToAutoReplyRule();
                if (reply is not null)
                {
                    Engine.AddReply(reply);
                    replies++;
                }

                FrameTrigger? trigger = item.ToFrameTrigger();
                if (trigger is not null)
                {
                    Engine.AddTrigger(trigger);
                    triggers++;
                }
            }

            LastAction = $"已应用 {replies} 条自动应答、{triggers} 条触发器";
        }
        catch (Exception ex)
        {
            LastAction = $"规则应用失败：{ex.Message}";
        }
    }

    private async void OnFramePublished(Frame frame)
    {
        if (frame.Direction != Direction.Rx || _manager is null)
            return;

        IReadOnlyList<Frame> replies = await Engine.HandleAsync(frame);
        for (int i = 0; i < replies.Count; i++)
        {
            Frame reply = replies[i];
            await _manager.SendAsync(reply.SessionId, reply.Payload.ToArray());
        }

        if (replies.Count > 0)
            LastAction = $"自动回复 {replies.Count} 帧";
    }
}
