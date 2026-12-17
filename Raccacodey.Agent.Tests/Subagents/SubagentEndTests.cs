using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Subagents;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.Tests.Subagents;

/// <summary>How a subagent ends, and what the main model is told then. The integration tests of the same name have
/// the files it changed, a stop during a question about a write, and a stop of one that has ended.</summary>
public class SubagentEndTests : SubagentTests
{
    private const string Reminder =
        "You ended without calling subagent_result, so nothing was passed on. Call it now with your complete result.";

    public enum Waiting
    {
        Request,
        Tool,
        QuestionAboutTheLimit,
        QuestionAboutAnError,
    }

    // The result.

    [Test]
    public async Task Result_IsAllThatTheMainModelGets()
    {
        Sub.Enqueue(new([new LlmReasoningDelta("hm"), new LlmContentDelta("Let me look.")],
            [new LlmToolCallRequest("s1", "read_file", "{}")]));
        CallResult(" It is in\nsrc. ");

        await RunAsync();

        Assert.That(Card.State, Is.EqualTo(ToolCallState.Succeeded));
        Assert.That(Card.Result, Is.EqualTo("It is in\nsrc."));
        Assert.That(Describe(Main.Requests[1])[1..],
            Is.EqualTo(new[] { "User: hi", "Assistant: ", "Tool: It is in\nsrc." }));
        Assert.That(SubTurn.UserMessage, Is.EqualTo(Prompt));
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Completed));
        Assert.That(Describe(SubTurn), Is.EqualTo(new[]
        {
            "reasoning: hm", "text: Let me look.", "read_file Succeeded: read_file ok",
            "subagent_result Succeeded: The result was passed on.",
        }));
        Assert.That(Describe(Sub.Requests[0])[1..], Is.EqualTo(new[] { $"User: {Prompt}" }));
        Assert.That(Sub.Requests, Has.Count.EqualTo(2));
        Assert.That(Chats.ServersUsed, Has.Count.EqualTo(1));

        Chats.Reload();
        var loaded = (await Chats.OpenAsync(Chat.Id)).Turns.Single().Items.OfType<ToolCallItem>().Single();
        Assert.That(Describe(loaded.Subagent!), Is.EqualTo(Describe(SubTurn)));
        Assert.That(loaded.Subagent!.Status, Is.EqualTo(TurnStatus.Completed));
    }

    [TestCase("""{ "result": " \n" }""", "The result is empty")]
    [TestCase("{}", "Missing required argument 'result'")]
    public async Task BlankResult_IsAnErrorAndCanBeTriedAgain(string arguments, string error)
    {
        Sub.EnqueueToolCall("s1", "subagent_result", arguments);
        CallResult();

        await RunAsync();

        Assert.That(Card.Result, Is.EqualTo("It is there."));
        Assert.That(SubCalls[0].State, Is.EqualTo(ToolCallState.Failed));
        Assert.That(SubCalls[0].Result, Does.StartWith(error));
        Assert.That(Sub.Requests[1].Messages[^1].Content, Is.EqualTo(SubCalls[0].Result));
    }

    [Test]
    public async Task CallsAfterTheResult_AreNotRun()
    {
        Sub.EnqueueToolCalls(
            new LlmToolCallRequest("s1", "read_file", "{}"),
            new LlmToolCallRequest("s2", "subagent_result", """{ "result": "first" }"""),
            new LlmToolCallRequest("s3", "read_file", "{}"),
            new LlmToolCallRequest("s4", "subagent_result", """{ "result": "second" }"""));

        await RunAsync();

        Assert.That(Card.Result, Is.EqualTo("first"));
        Assert.That(Chats.Tool.Invocations, Has.Count.EqualTo(1));
        Assert.That(SubCalls.Select(call => call.CallId), Is.EqualTo(new[] { "s1", "s2" }));
        Assert.That(Sub.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task SecondSubagent_StartsAfresh()
    {
        CallResult("one");
        await RunAsync();
        CallResult("two");

        await RunAsync();

        Assert.That(Card.Result, Is.EqualTo("two"));
        Assert.That(Describe(Sub.Requests[1]), Is.EqualTo(Describe(Sub.Requests[0])));
        Assert.That(Chat.Turns.Select(turn => ((ToolCallItem)turn.Items[0]).Result), Is.EqualTo(new[] { "one", "two" }));
    }

    // Without a result.

    [Test]
    public async Task ReplyWithoutAResult_GetsAReminder()
    {
        Sub.EnqueueText("It is there.");
        CallResult("Here.");

        await RunAsync();

        Assert.That(Card.State, Is.EqualTo(ToolCallState.Succeeded));
        Assert.That(Card.Result, Is.EqualTo("Here."));
        Assert.That(Describe(Sub.Requests[1])[2..], Is.EqualTo(new[] { "Assistant: It is there.", $"User: {Reminder}" }));
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Completed));
    }

    [Test]
    public async Task SecondReplyWithoutAResult_IsPassedOnWhole()
    {
        var text = string.Join('\n', Enumerable.Repeat("It is there, or somewhere else.", 100));
        Sub.EnqueueText("one");
        Sub.EnqueueToolCall("s", "read_file", "{}");
        Sub.EnqueueText(text);

        await RunAsync();

        Assert.That(Card.State, Is.EqualTo(ToolCallState.Failed));
        Assert.That(Card.Result, Is.EqualTo(
            $"The subagent ended without calling subagent_result. Its last message was:\n{text}"));
        Assert.That(Sub.Requests, Has.Count.EqualTo(3));
        Assert.That(Sub.Requests[2].Messages.Count(message => message.Content == Reminder), Is.EqualTo(1));
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Completed));
    }

    [Test]
    public async Task BlankReplyAfterTheReminder_PassesOnTheOneBefore()
    {
        Sub.EnqueueText("It is there.").EnqueueText(" ");

        await RunAsync();

        Assert.That(Card.Result, Does.EndWith("Its last message was:\nIt is there."));
    }

    [Test]
    public async Task NoResultAndNoText_IsAnError()
    {
        Sub.EnqueueText("").EnqueueText("\n");

        await RunAsync();

        Assert.That(Card.State, Is.EqualTo(ToolCallState.Failed));
        Assert.That(Card.Result, Is.EqualTo("The subagent ended without calling subagent_result, and wrote no message."));
    }

    // The limit.

    [Test]
    public async Task Limit_AsksAndGoesOnForAsManyRoundTripsAgain()
    {
        Chats.Settings = Chats.Settings with { MaxRoundTrips = 2 };
        for (var i = 0; i < 4; i++) Sub.EnqueueToolCall("s", "read_file", "{}");
        CallResult();
        ScriptRun();
        var sending = Chat.SendAsync("hi");

        var first = await QuestionAsync<SubagentQuestion>();
        Assert.That(first.Error, Is.Null);
        Assert.That(first.ToolName, Is.EqualTo("run_subagent"));
        Assert.That(first.IsFromSubagent, Is.True);
        Assert.That(Sub.Requests, Has.Count.EqualTo(2));
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Running));
        Assert.That(SubTurn.Activity, Is.EqualTo(TurnActivity.WaitingForUser));
        first.GoOn();

        var second = await QuestionAsync<SubagentQuestion>(after: first);
        Assert.That(Sub.Requests, Has.Count.EqualTo(4));
        second.GoOn();
        await sending;

        Assert.That(Card.Result, Is.EqualTo("It is there."));
        Assert.That(Chat.Question, Is.Null);
        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.Completed));
    }

    [Test]
    public async Task Limit_StopIt_TellsTheMainModel()
    {
        Chats.Settings = Chats.Settings with { MaxRoundTrips = 2 };
        Sub.EnqueueToolCall("s", "read_file", "{}").EnqueueToolCall("s", "read_file", "{}");
        ScriptRun();
        var sending = Chat.SendAsync("hi");

        (await QuestionAsync<SubagentQuestion>()).Stop();
        await sending;

        Assert.That(Card.State, Is.EqualTo(ToolCallState.Failed));
        Assert.That(Card.Result, Is.EqualTo(StoppedResult));
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.Completed));
    }

    [Test]
    public async Task Reminder_DoesNotGiveMoreRoundTrips()
    {
        Chats.Settings = Chats.Settings with { MaxRoundTrips = 3 };
        Sub.EnqueueToolCall("s", "read_file", "{}").EnqueueText("done").EnqueueToolCall("s", "read_file", "{}");
        CallResult();
        ScriptRun();
        var sending = Chat.SendAsync("hi");

        var question = await QuestionAsync<SubagentQuestion>();
        Assert.That(Sub.Requests, Has.Count.EqualTo(3));
        question.GoOn();
        await sending;

        Assert.That(Card.Result, Is.EqualTo("It is there."));
    }

    // An error of the server.

    [Test]
    public async Task ServerError_TryAgain_RepeatsTheRequest()
    {
        // The failed request doesn't count, or the limit would come right after it.
        Chats.Settings = Chats.Settings with { MaxRoundTrips = 2 };
        Sub.EnqueueToolCall("s", "read_file", "{}")
            .EnqueueFailing(new HttpRequestException("gone"), new LlmContentDelta("Half a"));
        CallResult();
        ScriptRun();
        var sending = Chat.SendAsync("hi");

        var question = await QuestionAsync<SubagentQuestion>();
        Assert.That(question.Error, Is.EqualTo("gone"));
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Running));
        Assert.That(Describe(SubTurn), Is.EqualTo(new[] { "read_file Succeeded: read_file ok" }));
        question.GoOn();
        await sending;

        Assert.That(Card.Result, Is.EqualTo("It is there."));
        Assert.That(Describe(Sub.Requests[2]), Is.EqualTo(Describe(Sub.Requests[1])));
    }

    [Test]
    public async Task ServerError_StopIt_TellsTheMainModelTheLastError()
    {
        Sub.EnqueueFailing(new HttpRequestException("gone")).EnqueueFailing(new IOException("cut off"));
        ScriptRun();
        var sending = Chat.SendAsync("hi");

        var first = await QuestionAsync<SubagentQuestion>();
        first.GoOn();
        var second = await QuestionAsync<SubagentQuestion>(after: first);
        Assert.That(second.Error, Is.EqualTo("cut off"));
        second.Stop();
        await sending;

        Assert.That(Card.State, Is.EqualTo(ToolCallState.Failed));
        Assert.That(Card.Result, Is.EqualTo($"{StoppedResult}\nThe server had given this error: cut off"));
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Stopped));
    }

    [Test]
    public async Task ErrorThatWasOvercome_IsNotMentioned()
    {
        Sub.EnqueueFailing(new HttpRequestException("gone")).EnqueueToolCall("s", "read_file", "{}");
        MakeToolHang();
        ScriptRun();
        var sending = Chat.SendAsync("hi");

        (await QuestionAsync<SubagentQuestion>()).GoOn();
        await UntilAsync(() => Chats.Tool.Invocations.Count == 1);
        Chat.StopSubagent(SubTurn);
        await sending;

        Assert.That(Card.Result, Is.EqualTo(StoppedResult));
    }

    // Stop.

    [Test]
    public async Task StopOfTheSubagent_LetsTheMainModelGoOn([Values] Waiting waiting)
    {
        var sending = await StartAsync(waiting);

        Chat.StopSubagent(SubTurn);
        await sending;

        var error = waiting == Waiting.QuestionAboutAnError ? "\nThe server had given this error: gone" : "";
        Assert.That(Card.State, Is.EqualTo(ToolCallState.Failed));
        Assert.That(Card.Result, Is.EqualTo(StoppedResult + error));
        Assert.That(Main.Requests[1].Messages[^1].Content, Is.EqualTo(Card.Result));
        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.Completed));
        AssertStopped(waiting);
        Assert.That(await SendAsync("next"), Is.EqualTo("next"), "It knows already");
    }

    [Test]
    public async Task StopOfTheTurn_LeavesANoteForTheNextMessage([Values] Waiting waiting)
    {
        var sending = await StartAsync(waiting);

        Chat.Stop();
        await sending;

        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(Card.State, Is.EqualTo(ToolCallState.Failed));
        Assert.That(Main.Requests, Has.Count.EqualTo(1));
        AssertStopped(waiting);

        // Also after a restart.
        Chats.Reload();
        var loaded = await Chats.OpenAsync(Chat.Id);
        Assert.That(await SendAsync("next", loaded), Is.EqualTo($"{StoppedNote}\nnext"));
        Assert.That(await SendAsync("more", loaded), Is.EqualTo("more"));
    }

    [Test]
    public async Task DeletingTheChat_EndsTheSubagent()
    {
        var sending = await StartAsync(Waiting.Tool);

        await Chats.Manager.DeleteAsync(Chat.Id);

        Assert.That(sending.IsCompleted, Is.True);
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(Store.Deleted, Is.EqualTo(new[] { Chat.Id }));
        Assert.That(Store.SessionJson(Chat.Id), Is.Null);
        Assert.That(Store.ChatJson(Chat.Id), Is.Null);
    }

    // The app ends.

    [Test]
    public async Task SubagentThatHadNoResultsWhenTheAppEnded_IsStillThere()
    {
        await StartAsync(Waiting.Request);

        Chats.Reload();
        var loaded = await Chats.OpenAsync(Chat.Id);

        Assert.That(loaded.Turns[0].Items.OfType<ToolCallItem>().Single().Subagent!.UserMessage, Is.EqualTo(Prompt));
    }

    /// <summary>Sends a message, and waits until the subagent is waiting for this. What is already in its script
    /// comes first.</summary>
    private async Task<Task> StartAsync(Waiting waiting)
    {
        MakeToolHang();
        switch (waiting)
        {
            case Waiting.Request:
                Sub.EnqueueHanging(new LlmContentDelta("Let me"));
                break;
            case Waiting.Tool:
                Sub.EnqueueToolCall("s", "read_file", "{}");
                break;
            case Waiting.QuestionAboutTheLimit:
                Chats.Settings = Chats.Settings with { MaxRoundTrips = 1 };
                Sub.EnqueueToolCall("s", "unknown", "{}");
                break;
            case Waiting.QuestionAboutAnError:
                Sub.EnqueueFailing(new HttpRequestException("gone"));
                break;
        }
        ScriptRun();
        var sending = Chat.SendAsync("hi");
        await UntilAsync(() => waiting switch
        {
            Waiting.Request => Chat.Turns[0].Items.Count == 1 && Card.Subagent?.LastItem is AssistantTextItem { Text: "Let me" },
            Waiting.Tool => Chats.Tool.Invocations.Count == 1,
            _ => Chat.Question is not null,
        });
        // Or the chat would pause before its second request.
        if (waiting == Waiting.QuestionAboutTheLimit) Chats.Settings = Chats.Settings with { MaxRoundTrips = null };
        Assert.That(sending.IsCompleted, Is.False);
        return sending;
    }

    private void AssertStopped(Waiting waiting)
    {
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(SubTurn.Activity, Is.EqualTo(TurnActivity.Idle));
        Assert.That(SubCalls.Select(call => call.State), Has.None.EqualTo(ToolCallState.Pending));
        Assert.That(Sub.Requests, Has.Count.EqualTo(1));
        Assert.That(Chat.Question, Is.Null);
        Assert.That(Chat.IsRunning, Is.False);
        if (waiting == Waiting.Request) Assert.That(Describe(SubTurn), Is.EqualTo(new[] { "text: Let me" }));
    }
}
