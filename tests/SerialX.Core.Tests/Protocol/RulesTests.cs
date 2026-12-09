using System.Text;
using SerialX.Core.Protocol.Rules;
using Xunit;

#pragma warning disable xUnit1051

namespace SerialX.Core.Tests.Protocol;

public sealed class RulesTests
{
    [Fact]
    public async Task AutoReply_Heartbeat_ReturnsTxFrame()
    {
        var engine = new RuleEngine();
        engine.AddReply(new AutoReplyRule(
            "heartbeat",
            frame => Text(frame) == "PING",
            _ => Encoding.ASCII.GetBytes("PONG")));

        IReadOnlyList<Frame> replies = await engine.HandleAsync(MakeFrame("PING"));

        Frame reply = Assert.Single(replies);
        Assert.Equal(Direction.Tx, reply.Direction);
        Assert.Equal((ushort)1, reply.SessionId);
        Assert.Equal(101UL, reply.TsNs);
        Assert.Equal("PONG", Text(reply));
    }

    [Fact]
    public async Task NoMatch_ReturnsEmptyReplies()
    {
        var engine = new RuleEngine();
        engine.AddReply(new AutoReplyRule("heartbeat", frame => Text(frame) == "PING", _ => []));

        IReadOnlyList<Frame> replies = await engine.HandleAsync(MakeFrame("NOPE"));

        Assert.Empty(replies);
        Assert.NotNull(engine.LastContext);
    }

    [Fact]
    public async Task MultipleRules_AllMatchesReturned()
    {
        var engine = new RuleEngine();
        engine.AddReply(new AutoReplyRule("a", _ => true, _ => [0x01]));
        engine.AddReply(new AutoReplyRule("b", _ => true, _ => [0x02]));

        IReadOnlyList<Frame> replies = await engine.HandleAsync(MakeFrame("X"));

        Assert.Equal(2, replies.Count);
        Assert.Equal("01", Convert.ToHexString(replies[0].Payload.Span));
        Assert.Equal("02", Convert.ToHexString(replies[1].Payload.Span));
    }

    [Fact]
    public async Task Trigger_RecordsTimeAndVariable()
    {
        var engine = new RuleEngine();
        engine.AddTrigger(new FrameTrigger(
            "record",
            _ => true,
            (frame, context, _) =>
            {
                context.SetVariable("payload", Text(frame));
                return ValueTask.CompletedTask;
            }));

        await engine.HandleAsync(MakeFrame("ABC"));

        TriggerContext context = engine.LastContext!;
        Assert.Equal("ABC", context.Variables["payload"]);
        Assert.InRange(context.TriggeredAtUtc, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
    }

    [Fact]
    public async Task Trigger_CanInvokeInjectedScriptHook()
    {
        var scripts = new List<string>();
        var engine = new RuleEngine((name, _) =>
        {
            scripts.Add(name);
            return ValueTask.CompletedTask;
        });
        engine.AddTrigger(new FrameTrigger(
            "hook",
            _ => true,
            (_, context, token) => context.RunScriptAsync("heartbeat.py", token)));

        await engine.HandleAsync(MakeFrame("X"));

        Assert.Equal(["heartbeat.py"], scripts);
    }

    [Fact]
    public async Task ReplySessionId_CanBeOverridden()
    {
        var engine = new RuleEngine();
        engine.AddReply(new AutoReplyRule("forward", _ => true, _ => [0x01], replySessionId: 7));

        IReadOnlyList<Frame> replies = await engine.HandleAsync(MakeFrame("X", 3));

        Assert.Equal((ushort)7, Assert.Single(replies).SessionId);
    }

    [Fact]
    public void InvalidRuleArguments_Throw()
    {
        Assert.Throws<ArgumentException>(() => new AutoReplyRule(" ", _ => true, _ => []));
        Assert.Throws<ArgumentNullException>(() => new AutoReplyRule("a", null!, _ => []));
        Assert.Throws<ArgumentException>(() => new FrameTrigger(" ", _ => true, (_, _, _) => default));
    }

    private static Frame MakeFrame(string text, ushort sessionId = 1) =>
        new(100, sessionId, Direction.Rx, FrameFlags.None, Encoding.ASCII.GetBytes(text));

    private static string Text(Frame frame) => Encoding.ASCII.GetString(frame.Payload.Span);
}
