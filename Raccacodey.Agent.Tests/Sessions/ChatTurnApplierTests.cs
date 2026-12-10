using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;

namespace Raccacodey.Agent.Tests.Sessions;

public class ChatTurnApplierTests
{
    private ChatTurn _turn = null!;

    [SetUp]
    public void SetUp() => _turn = new ChatTurn("hi");

    [Test]
    public void TextAndReasoningAreCollectedInOrder()
    {
        Apply(new ReasoningTokenEvent("hm"), new ReasoningTokenEvent("m"), ReasoningCompleteEvent.Instance,
            new AssistantTokenEvent("The "), new AssistantTokenEvent("answer"));

        Assert.That(Describe(), Is.EqualTo(new[] { "reasoning: hmm", "text (open): The answer" }));

        Apply(Message("The answer"), new TurnCompleteEvent(TurnCompletionReason.AssistantReply));

        Assert.That(Describe(), Is.EqualTo(new[] { "reasoning: hmm", "text: The answer" }));
        Assert.That(_turn.Status, Is.EqualTo(TurnStatus.Completed));
        Assert.That(_turn.CanContinue, Is.False);
    }

    [Test]
    public void ReasoningThatNeverGetsACloseEvent_EndsWithTheReply()
    {
        Apply(new ReasoningTokenEvent("hmm"), new AssistantTokenEvent("yes"), new ReasoningTokenEvent("wait"));
        Assert.That(Describe(), Is.EqualTo(new[] { "reasoning (open): hmm", "text (open): yes", "reasoning (open): wait" }));

        Apply(Message("yes"));

        Assert.That(Describe(), Is.EqualTo(new[] { "reasoning: hmm", "text: yes", "reasoning: wait" }));
    }

    [Test]
    public void IdUsedAgain_GivesTheResultToThePendingCard()
    {
        Apply(new ToolCallStartedEvent("call_0", "read_file", "{}"),
            new ToolCallResultEvent("call_0", "read_file", IsError: false, "first"),
            new ToolCallStartedEvent("call_0", "grep", "{}"),
            new ToolCallResultEvent("call_0", "grep", IsError: true, "second"));

        Assert.That(Describe(), Is.EqualTo(new[] { "read_file Succeeded: first", "grep Failed: second" }));
    }

    [Test]
    public void ActivityFollowsTheEvents()
    {
        ChatStreamEvent[] events =
        [
            ToolCallGenerationStartedEvent.Instance,
            Message("", new LlmToolCallRequest("c1", "grep", "{}")),
            new ToolCallStartedEvent("c1", "grep", "{}"),
            new ToolCallResultEvent("c1", "grep", IsError: false, "x"),
            ModelRequestStartedEvent.Instance,
            new AssistantTokenEvent("ok"),
        ];
        var seen = new List<TurnActivity> { _turn.Activity };
        foreach (var ev in events)
        {
            Apply(ev);
            seen.Add(_turn.Activity);
        }

        Assert.That(seen, Is.EqualTo(new[]
        {
            TurnActivity.ProcessingPrompt,
            TurnActivity.RunningTools, TurnActivity.RunningTools, TurnActivity.RunningTools, TurnActivity.RunningTools,
            TurnActivity.ProcessingPrompt, TurnActivity.Idle,
        }));
    }

    [Test]
    public void RoundTripLimit_CanBeContinued()
    {
        Apply(new TurnCompleteEvent(TurnCompletionReason.RoundTripLimitReached));

        Assert.That(_turn.Status, Is.EqualTo(TurnStatus.RoundTripLimitReached));
        Assert.That(_turn.CanContinue, Is.True);
    }

    [Test]
    public void Stopping_KeepsTheTextAndFailsThePendingCard()
    {
        Apply(new ToolCallStartedEvent("c1", "grep", "{}"), new ReasoningTokenEvent("hmm"), new AssistantTokenEvent("The ans"));

        _turn.Stop();

        Assert.Multiple(() =>
        {
            Assert.That(Describe(), Is.EqualTo(new[]
            {
                "grep Failed: Stopped by the user before this finished.", "reasoning: hmm", "text: The ans",
            }));
            Assert.That(_turn.Status, Is.EqualTo(TurnStatus.Stopped));
            Assert.That(_turn.Error, Is.Null);
            Assert.That(_turn.CanContinue, Is.False);
            Assert.That(_turn.Activity, Is.EqualTo(TurnActivity.Idle));
        });
    }

    [Test]
    public void Failing_RemovesOnlyTheTextOfTheUnfinishedReply()
    {
        // The first reply has text on both sides of reasoning, so more than one item to complete.
        Apply(new AssistantTokenEvent("Let me"), new ReasoningTokenEvent("hmm"), new AssistantTokenEvent(" look."),
            Message("Let me look.", new LlmToolCallRequest("c1", "grep", "{}")),
            new ToolCallStartedEvent("c1", "grep", "{}"), new ToolCallResultEvent("c1", "grep", IsError: false, "x"),
            ModelRequestStartedEvent.Instance, new ReasoningTokenEvent("so"), new AssistantTokenEvent("The ans"));

        _turn.Fail("server went away");

        Assert.Multiple(() =>
        {
            Assert.That(Describe(), Is.EqualTo(new[]
            {
                "text: Let me", "reasoning: hmm", "text:  look.", "grep Succeeded: x", "reasoning: so",
            }));
            Assert.That(_turn.Status, Is.EqualTo(TurnStatus.Failed));
            Assert.That(_turn.Error, Is.EqualTo("server went away"));
            Assert.That(_turn.CanContinue, Is.True);
        });
    }

    private void Apply(params ChatStreamEvent[] events)
    {
        foreach (var ev in events) ChatTurnApplier.Apply(_turn, ev);
    }

    private static AssistantMessageEvent Message(string content, params LlmToolCallRequest[] calls) => new(content, calls);

    private string[] Describe() => TestChats.Describe(_turn);
}
