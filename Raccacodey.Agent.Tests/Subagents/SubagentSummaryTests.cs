using System.Text.Json;
using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Subagents;
using Raccacodey.Agent.Tests.Chat;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.Tests.Subagents;

/// <summary>Subagents that are summarized, and the main model while one is paused.</summary>
public class SubagentSummaryTests : SubagentTests
{
    // As in ChatSummaryTests: a summary starts above 3,000 tokens, the short form is used at once above 3,600, and Big
    // is 2,900. The tools of the subagent here are only the stub and subagent_result, so Big is right for it too.
    private const int Size = 4000;
    private static readonly string Big = new('x', 11_600);

    private const string PausedFact =
        "- A subagent is paused. It goes on by itself once you have finished your reply. Use stop_subagent if the user "
        + "wants it to stop.";

    [SetUp]
    public void SetUp() =>
        Chats.Settings = Chats.Settings with { Server = Chats.Settings.Server! with { ContextSize = Size } };

    [Test]
    public async Task Summary_KeepsTheTask_AndTheReminderStillWorks()
    {
        ScriptBigCall();
        Sub.EnqueueText("The summary").EnqueueToolCall("s2", "read_file", "{}").EnqueueText("Done.");
        CallResult();

        await RunAsync();

        var after = Sub.Requests[2].Messages;
        Assert.Multiple(() =>
        {
            // The request before it, with the reply and the result after it.
            Assert.That(Sub.Requests[1].Messages.Take(Sub.Requests[0].Messages.Count),
                Is.EqualTo(Sub.Requests[0].Messages));
            Assert.That(Sub.Requests[1].Messages[^1].Content, Does.EndWith(ContextSummarizer.Request));
            Assert.That(Sub.Requests[1].Tools, Is.Not.Empty);
            Assert.That(after, Has.Count.EqualTo(2));
            Assert.That(after[1].Content, Does.StartWith(HistoryCut.SummaryHeading)
                .And.EndWith($"]\n\n{HistoryCut.TurnMessageHeading}\n\n{Prompt}"));
            Assert.That(after[1].Content, Does.Not.Contain("subagent is paused"));
            Assert.That(Describe(SubTurn), Is.EqualTo(new[]
            {
                $"text: {Big}", "read_file Succeeded: read_file ok", "summary: The summary",
                "read_file Succeeded: read_file ok", "text: Done.", "subagent_result Succeeded: The result was passed on.",
            }));
            Assert.That(Card.Result, Is.EqualTo("It is there."));
            // The subagent's messages aren't the main model's.
            Assert.That(Main.Requests.SelectMany(request => request.Messages), Has.None.Matches<ChatMessage>(
                message => message.Content.StartsWith(HistoryCut.SummaryHeading, StringComparison.Ordinal)));
        });

        // The card has the summary after a restart too.
        Chats.Reload();
        var loaded = await Chats.OpenAsync(Chat.Id);
        var card = loaded.Turns[0].Items.OfType<ToolCallItem>().Single();
        Assert.That(Describe(card.Subagent!), Is.EqualTo(Describe(SubTurn)));
    }

    [Test]
    public async Task Subagent_AndItsSummary_UseTheReasoningEffortOfTheRun()
    {
        Chat.SetReasoningEffort("low");
        // The subagent only starts after this.
        Chat.Changed += () =>
        {
            if (Main.Requests.Count == 1 && Chat.ReasoningEffort == "low") Chat.SetReasoningEffort("high");
        };
        ScriptBigCall();
        Sub.EnqueueText("The summary");
        CallResult();

        await RunAsync();

        Assert.That(Sub.Requests, Has.Count.EqualTo(3));
        Assert.That(Chat.ReasoningEffort, Is.EqualTo("high"));
        // The one client that made every request.
        Assert.That(Chats.ServersUsed.Select(server => server.ReasoningEffort), Is.EqualTo(new[] { "low" }));
    }

    [Test]
    public async Task InterruptionDuringASummary_DropsItAndAsksForItAgain()
    {
        ScriptBigCall();
        Sub.EnqueueHanging(new LlmContentDelta("The ")).EnqueueText("The summary");
        CallResult();
        Call(Main, "run_subagent", new { prompt = Prompt });
        Main.EnqueueText("Two").EnqueueText("ok");
        var sending = Chat.SendAsync("hi");
        await UntilAsync(() => Sub.Requests.Count == 2 && SubTurn.LastItem is SummaryItem { Text: "The " });

        Assert.That(Chat.Interrupt("How far?"), Is.True);

        await sending;
        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.Completed), Chat.Turns[0].Error);
        Assert.Multiple(() =>
        {
            Assert.That(Describe(Sub.Requests[2]), Is.EqualTo(Describe(Sub.Requests[1])));
            Assert.That(Sub.Requests[3].Messages[1].Content, Does.StartWith(HistoryCut.SummaryHeading));
            Assert.That(Describe(SubTurn).Count(item => item.StartsWith("summary")), Is.EqualTo(1));
            Assert.That(Describe(SubTurn), Does.Contain("summary: The summary"));
            Assert.That(Card.Result, Is.EqualTo("It is there."));
        });
    }

    [Test]
    public async Task MainModelWhileTheSubagentIsPaused_IsSummarized_AndTheSubagentGoesOn()
    {
        // In one reply, so that the context is only full once the user's message has paused the subagent.
        Main.Enqueue(new ScriptedReply(
            [new LlmContentDelta(Big)],
            [new LlmToolCallRequest("c", "run_subagent", JsonSerializer.Serialize(new { prompt = Prompt }))]));
        Sub.EnqueueHanging();
        CallResult();
        var sending = Chat.SendAsync("hi");
        await UntilAsync(() => Sub.Requests.Count == 1);
        Main.EnqueueText("The summary").EnqueueText("Two").EnqueueText("ok");

        Assert.That(Chat.Interrupt("How far?"), Is.True);

        await sending;
        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.Completed), Chat.Turns[0].Error);
        var after = Main.Requests[2].Messages;
        Assert.Multiple(() =>
        {
            // Joined to the result of run_subagent, which has the message that paused it.
            Assert.That(Main.Requests[1].Messages[^1].Content,
                Does.Contain("How far?").And.EndWith(ContextSummarizer.Request));
            Assert.That(after, Has.Count.EqualTo(2));
            Assert.That(after[1].Content, Does.EndWith($"\n{PausedFact}]\n\n{HistoryCut.TurnMessageHeading}\n\nhi"));
            Assert.That(Describe(Chat.Turns[0]), Is.EqualTo(new[]
            {
                $"text: {Big}", "run_subagent Succeeded: It is there.", "user: How far?", "summary: The summary",
                "text: Two", "text: ok",
            }));
            Assert.That(Main.Requests[^1].Messages[^1].Content,
                Is.EqualTo($"[Note: {SubagentEnd.FinishedNote}]\n\nIt is there."));
        });

        // Once the subagent has ended, it isn't paused any more.
        Main.EnqueueText("The summary");
        Assert.That(await Chat.SummarizeAsync(), Is.Null);
        Assert.That(Chats.Store.ReadChat(Chat.Id).Messages[1].Content, Does.Not.Contain(PausedFact));
    }

    [Test]
    public async Task Limit_DoesNotCountTheSummary_AlsoAfterAFailedOne()
    {
        Chats.Settings = Chats.Settings with { MaxRoundTrips = 3 };
        ScriptBigCall();
        Sub.EnqueueToolCall("x1", "read_file", "{}").EnqueueToolCall("x2", "read_file", "{}")
            .EnqueueText("The summary").EnqueueToolCall("s2", "read_file", "{}").EnqueueToolCall("s3", "read_file", "{}");
        ScriptRun();
        var sending = Chat.SendAsync("hi");

        var failed = await QuestionAsync<SubagentQuestion>();
        Assert.That(failed.Error, Is.EqualTo(
            $"{SummaryFailedException.Heading} The model called a tool instead of writing it."));
        Assert.That(SubTurn.IsSummarizing, Is.False);
        failed.GoOn();
        var limit = await QuestionAsync<SubagentQuestion>(after: failed);

        // The third request reaches the limit, so neither the summaries nor the failure counted.
        Assert.That(limit.Error, Is.Null);
        Assert.That(Sub.Requests, Has.Count.EqualTo(6));
        Assert.That(Chats.Tool.Invocations, Has.Count.EqualTo(3));
        limit.Stop();
        await sending;
    }

    [Test]
    public async Task Limit_OfTheMainModel_DoesNotCountARequestThatWasSentOnceMore()
    {
        Chats.Settings = Chats.Settings with { MaxRoundTrips = 3 };
        Sub.EnqueueHanging();
        CallResult();
        Call(Main, "run_subagent", new { prompt = Prompt });
        var sending = Chat.SendAsync("hi");
        await UntilAsync(() => Sub.Requests.Count == 1);
        Main.EnqueueFailing(new ContextFullException("full")).EnqueueText("The summary").EnqueueText("Two");
        Call(Main, "read_file", new { });
        Main.EnqueueText("ok");

        Assert.That(Chat.Interrupt("How far?"), Is.True);
        await sending;

        // Three requests, the one that was refused, and the summary.
        Assert.That(Main.Requests, Has.Count.EqualTo(5));
        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.RoundTripLimitReached));
    }

    [Test]
    public async Task FullContextWithTheSwitchOff_SaysOnlyThatItIsFull()
    {
        Chats.Settings = Chats.Settings with { SummarizesLongChats = false };
        Sub.EnqueueFailing(new ContextFullException("Too long."));
        ScriptRun();
        var sending = Chat.SendAsync("hi");

        var question = await QuestionAsync<SubagentQuestion>();

        Assert.That(question.Error, Is.EqualTo($"{ErrorText.ContextFull} Too long."));
        question.Stop();
        await sending;
    }

    /// <summary>Has the subagent reply with Big and a call, in one reply.</summary>
    private void ScriptBigCall() =>
        Sub.Enqueue(new ScriptedReply([new LlmContentDelta(Big)], [new LlmToolCallRequest("b1", "read_file", "{}")]));
}
