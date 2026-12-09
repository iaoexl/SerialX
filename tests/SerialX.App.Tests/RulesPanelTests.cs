using SerialX.App.Models;
using SerialX.App.ViewModels;
using SerialX.Core;
using SerialX.Core.Framing;
using Xunit;

#pragma warning disable xUnit1051

namespace SerialX.App.Tests;

public sealed class RulesPanelTests
{
    [Fact]
    public async Task AutoReplyRule_OnRxFrame_SendsConfiguredReply()
    {
        var manager = new SessionManager(_ => { }, _ => { });
        using var timeline = new TimelineViewModel();
        var rules = new RulesViewModel();
        rules.Attach(manager, timeline);

        var handle = await manager.CreateAsync(new SessionConfigModel
        {
            Kind = ConnectionKind.Loopback,
            Name = "rules",
            FramerKind = FramerKind.FixedLength,
            FrameLength = 4,
        });

        rules.Rules.Add(new RuleItem
        {
            Name = "ping-reply",
            Kind = RuleItemKind.AutoReply,
            MatchHex = "01",
            ReplyHex = "02",
        });
        rules.ApplyRules();

        var sent = new List<byte[]>();
        manager.FrameSent += frame => sent.Add(frame.Payload.ToArray());

        timeline.PushFrame(new Frame(1, handle.Id, Direction.Rx, FrameFlags.None, new byte[] { 0x01 }));

        await WaitUntilAsync(() => sent.Count == 1, TimeSpan.FromSeconds(2));
        Assert.Equal(new byte[] { 0x02 }, sent[0]);

        await manager.DisposeAsync();
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!predicate() && DateTime.UtcNow < deadline)
            await Task.Delay(10);

        Assert.True(predicate());
    }
}
