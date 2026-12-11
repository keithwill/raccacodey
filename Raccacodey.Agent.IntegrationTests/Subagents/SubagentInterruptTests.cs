using System.Collections.Concurrent;
using System.Text.Json;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Subagents;
using Raccacodey.Agent.Tests.Chat;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.IntegrationTests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Subagents;

/// <summary>Messages of the user while a subagent works, and what the main model does before it goes on.</summary>
public class SubagentInterruptTests : SubagentTests
{
    private const string Paused = "The subagent is paused, because the user sent this message:\n\n";

    private const string WhatToDo =
        "\n\nAnswer it. The subagent goes on by itself once you have finished your reply, and you get its result then.\n"
        + "Use stop_subagent if the user wants it to stop.";

    private const string PausedNote =
        "[Note: The subagent is paused. It goes on by itself once you have finished your reply, and you get its result "
        + "then. Use stop_subagent if the user wants it to stop.]\n\n";

    private const string FinishedNote = "[Note: The subagent has finished. Its result follows.]\n\n";
    private const string StoppedText = "The subagent was stopped before it had finished.";
    private const string ChangedLine = "[The subagent changed these files: a.txt]";

    /// <summary>What the reply of <see cref="HoldMain"/> waits for.</summary>
    private TaskCompletionSource _main = null!;

    /// <summary>What the tool waits for after <see cref="HoldTool"/> or <see cref="WriteInTheTool"/>.</summary>
    private TaskCompletionSource _tool = null!;

    /// <summary>Set once the tool of <see cref="WriteInTheTool"/> has its file, or waits to ask about it.</summary>
    private TaskCompletionSource _isOpening = null!;

    [SetUp]
    public void SetUp()
    {
        _main = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tool = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _isOpening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // The pause.

    [TestCase("nothing")]
    [TestCase("reasoning")]
    [TestCase("text")]
    public async Task PauseDuringARequest_DropsTheReplyAndAsksForItAgain(string streamed)
    {
        LlmStreamEvent[] events = streamed switch
        {
            "nothing" => [],
            "reasoning" => [new LlmReasoningDelta("hm")],
            _ => [new LlmReasoningDelta("hm"), LlmReasoningClose.Instance, new LlmContentDelta("Let me")],
        };
        // The text of an earlier reply stays.
        Sub.EnqueueText("Done.").EnqueueHanging(events);
        CallResult();
        var sending = Start();
        await UntilAsync(() => Sub.Requests.Count == 2 && streamed switch
        {
            "nothing" => true,
            "reasoning" => SubTurn.LastItem is ReasoningItem { Text: "hm" },
            _ => SubTurn.LastItem is AssistantTextItem { Text: "Let me" },
        });
        HoldMain("Two");
        Assert.That(Chat.CanInterrupt, Is.True);

        Assert.That(Chat.Interrupt("How far?"), Is.True);

        Assert.That(SubTurn.IsPaused, Is.True);
        Assert.That(Chat.CanInterrupt, Is.False);
        Assert.That(Chat.Interrupt("And now?"), Is.False);
        await UntilMainWritesAsync("Two");
        await UntilAsync(() => SubTurn.Items.Count == 1);
        Assert.That(Describe(SubTurn), Is.EqualTo(new[] { "text: Done." }));
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Running));
        Assert.That(Card.State, Is.EqualTo(ToolCallState.Pending));
        Assert.That(Describe(Main.Requests[1])[1..],
            Is.EqualTo(new[] { "User: hi", "Assistant: ", $"Tool: {Paused}How far?{WhatToDo}" }));
        Assert.That(Sub.Requests, Has.Count.EqualTo(2));
        _main.SetResult();
        await EndAsync(sending);

        Assert.That(Describe(Sub.Requests[2]), Is.EqualTo(Describe(Sub.Requests[1])));
        Assert.That(Describe(SubTurn),
            Is.EqualTo(new[] { "text: Done.", "subagent_result Succeeded: The result was passed on." }));
        Assert.That(SubTurn.IsPaused, Is.False);
        Assert.That(Describe(Chat.Turns.Single()), Is.EqualTo(new[]
        {
            "run_subagent Succeeded: It is there.", "user: How far?", "text: Two", "text: ok",
        }));
        Assert.That(Describe(Main.Requests[2])[4..],
            Is.EqualTo(new[] { "Assistant: Two", $"User: {FinishedNote}It is there." }));
        Assert.That(await SendAsync("next"), Is.EqualTo("next"));
    }

    [Test]
    public async Task PauseDuringATool_LetsItEndAndThenWaits()
    {
        HoldTool();
        Sub.EnqueueToolCalls(
            new LlmToolCallRequest("s1", "read_file", "{}"), new LlmToolCallRequest("s2", "read_file", "{}"));
        CallResult();
        var sending = Start();
        await UntilAsync(() => Chats.Tool.Invocations.Count == 1);
        HoldMain("Two");

        Assert.That(Chat.Interrupt("How far?"), Is.True);
        await UntilMainWritesAsync("Two");
        Assert.That(SubCalls.Single().State, Is.EqualTo(ToolCallState.Pending));
        // Raised after the save.
        var ended = ChangedAsync(() => SubCalls[0].State == ToolCallState.Succeeded);
        _tool.SetResult();
        await ended;

        // Without what the main model is writing, because the messages don't have that yet.
        var saved = Chats.Store.ReadChat(Chat.Id).Turns[0].Items;
        Assert.That(saved.Select(item => item.GetType()), Is.EqualTo(new[] { typeof(SavedToolCall), typeof(SavedUserMessage) }));
        Assert.That(((SavedToolCall)saved[0]).Subagent!.Items.Cast<SavedToolCall>().Single().State,
            Is.EqualTo(ToolCallState.Succeeded));
        Assert.That(Chats.Tool.Invocations, Has.Count.EqualTo(1));
        Assert.That(Sub.Requests, Has.Count.EqualTo(1));
        _main.SetResult();
        await EndAsync(sending);

        Assert.That(Chats.Tool.Invocations, Has.Count.EqualTo(2));
        Assert.That(Sub.Requests, Has.Count.EqualTo(2));
        Assert.That(Card.Result, Is.EqualTo("It is there."));
    }

    [Test]
    public async Task PauseDuringAQuestion_ClosesItAndAsksAgain()
    {
        Write(Sub, Path.Combine(Outside.Path, "a.txt"));
        CallResult();
        var sending = Start();
        var first = await QuestionAsync<WriteQuestion>();
        HoldMain("Two");

        Assert.That(Chat.Interrupt("Why?"), Is.True);

        Assert.That(Chat.Question, Is.Null);
        await UntilMainWritesAsync("Two");
        await UntilAsync(() => SubTurn.Activity != TurnActivity.WaitingForUser);
        Assert.That(Chat.Question, Is.Null);
        // Too late.
        first.AllowOnce(first.SuggestedFolder);
        _main.SetResult();

        var second = await QuestionAsync<WriteQuestion>(after: first);
        Assert.That(second.IsFromSubagent, Is.True);
        Assert.That(second.Path, Is.EqualTo(first.Path));
        Assert.That(SubCalls, Has.Count.EqualTo(1));
        second.Refuse();
        await EndAsync(sending, second);

        Assert.That(SubCalls[0].Result, Does.Contain("the user didn't allow it"));
        Assert.That(File.Exists(Path.Combine(Outside.Path, "a.txt")), Is.False);
    }

    [Test]
    public async Task PauseDuringACommandQuestion_AsksAgainUnlessItIsAllowedByThen([Values] bool isAllowed)
    {
        Call(Sub, "run_command", new { command = "mkdir a", prefixes = new[] { "mkdir" } });
        CallResult();
        var sending = Start();
        var first = await QuestionAsync<CommandQuestion>();
        HoldMain("Two");

        Assert.That(Chat.Interrupt("Why?"), Is.True);
        await UntilMainWritesAsync("Two");
        if (isAllowed) AllowCommands();
        _main.SetResult();
        CommandQuestion? second = null;
        if (!isAllowed)
        {
            second = await QuestionAsync<CommandQuestion>(after: first);
            second.RunOnce();
        }
        await EndAsync(sending, second);

        Assert.That(Directory.Exists(Path.Combine(Work.Path, "a")), Is.True);
        Assert.That(SubCalls[0].Result, Does.StartWith("Exit code: 0"));
    }

    [Test]
    public async Task PauseDuringAQuestionAboutGoingOn_AsksAgain([Values] bool isLimit)
    {
        if (isLimit)
        {
            Chats.Settings = Chats.Settings with { MaxRoundTrips = 3 };
            for (var i = 0; i < 3; i++) Sub.EnqueueToolCall("s", "read_file", "{}");
        }
        else
        {
            Sub.EnqueueFailing(new HttpRequestException("gone"));
        }
        CallResult();
        var sending = Start();
        var first = await QuestionAsync<SubagentQuestion>();
        Main.EnqueueText("Two").EnqueueText("ok");

        Assert.That(Chat.Interrupt("Why?"), Is.True);

        var second = await QuestionAsync<SubagentQuestion>(after: first);
        Assert.That(second.Error, Is.EqualTo(isLimit ? null : "gone"));
        second.GoOn();
        await EndAsync(sending, second);
        Assert.That(Card.Result, Is.EqualTo("It is there."));
    }

    [Test]
    public async Task PauseBeforeAQuestion_LetsItWaitBehindThatOfTheMainModel()
    {
        WriteInTheTool(Path.Combine(Outside.Path, "sub.txt"), "new");
        Sub.EnqueueToolCall("s", "read_file", "{}");
        CallResult();
        var sending = Start();
        await UntilAsync(() => Chats.Tool.Invocations.Count == 1);
        Write(Main, Path.Combine(Outside.Path, "main.txt"));
        HoldMain("Two");
        var asked = new ConcurrentQueue<UserQuestion?>();
        Chat.Changed += () => asked.Enqueue(Chat.Question);

        Assert.That(Chat.Interrupt("Why?"), Is.True);
        var ofMain = await QuestionAsync<WriteQuestion>();
        Assert.That(ofMain.IsFromSubagent, Is.False);
        _tool.SetResult();
        await _isOpening.Task;
        Assert.That(Chat.Question, Is.SameAs(ofMain));
        ofMain.Refuse();
        await UntilMainWritesAsync("Two");
        Assert.That(Chat.Question, Is.Null);
        Assert.That(asked.OfType<UserQuestion>().Distinct(), Is.EqualTo(new[] { ofMain }));
        _main.SetResult();

        var ofSubagent = await QuestionAsync<WriteQuestion>(after: ofMain);
        Assert.That(ofSubagent.IsFromSubagent, Is.True);
        Assert.That(Path.GetFileName(ofSubagent.Path), Is.EqualTo("sub.txt"));
        ofSubagent.AllowOnce(ofSubagent.SuggestedFolder);
        await EndAsync(sending, ofSubagent);
        Assert.That(Directory.GetFiles(Outside.Path).Select(Path.GetFileName), Is.EqualTo(new[] { "sub.txt" }));
    }

    [Test]
    public async Task FolderThatIsAllowedForTheMainModelDuringThePause_IsNotAskedAboutAgain()
    {
        Write(Sub, Path.Combine(Outside.Path, "sub.txt"));
        CallResult();
        var sending = Start();
        var first = await QuestionAsync<WriteQuestion>();
        Write(Main, Path.Combine(Outside.Path, "main.txt"));
        Main.EnqueueText("Two").EnqueueText("ok");

        Assert.That(Chat.Interrupt("Why?"), Is.True);
        var ofMain = await QuestionAsync<WriteQuestion>(after: first);
        Assert.That(ofMain.IsFromSubagent, Is.False);
        ofMain.AllowOnce(ofMain.SuggestedFolder);
        await EndAsync(sending, ofMain);

        Assert.That(Directory.GetFiles(Outside.Path), Has.Length.EqualTo(2));
    }

    [Test]
    public async Task WhatTheUserAllows_CanBeUsedByTwoThreads()
    {
        var allowance = new TurnAllowance();
        using var start = new Barrier(2);

        await Task.WhenAll(Task.Run(Use), Task.Run(Use));

        Assert.That(allowance.Folders, Has.Count.EqualTo(4_000));

        void Use()
        {
            start.SignalAndWait();
            for (var i = 0; i < 2_000; i++)
            {
                allowance.AddFolder("x");
                // Fails if the list changes meanwhile.
                foreach (var folder in allowance.Folders) ArgumentNullException.ThrowIfNull(folder);
            }
        }
    }

    // The main model.

    [Test]
    public async Task MainModel_CanUseItsToolsBeforeTheSubagentGoesOn()
    {
        Work.WriteFile("a.txt", "old");
        Sub.EnqueueHanging();
        CallResult();
        var sending = Start();
        await UntilAsync(() => Sub.Requests.Count == 1);
        Write(Main, "a.txt");
        Call(Main, "read_file", new { });
        Main.EnqueueText("Two").EnqueueText("ok");

        Assert.That(Chat.Interrupt("Change a.txt"), Is.True);
        await EndAsync(sending);

        Assert.That(File.ReadAllText(Path.Combine(Work.Path, "a.txt")), Is.EqualTo("new"));
        Assert.That(Main.Requests, Has.Count.EqualTo(5));
        // All calls of the main model have the same id here, and each result is still on its own card.
        Assert.That(Describe(Chat.Turns[0]).Select(item => item.Split(':')[0]), Is.EqualTo(new[]
        {
            "run_subagent Succeeded", "user", "write_file Succeeded", "read_file Succeeded", "text", "text",
        }));
        Assert.That(Card.Result, Is.EqualTo("It is there."));
        Assert.That(Sub.Requests, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task StopSubagent_StopsItAndSaysWhatItDid([Values] bool hasTool)
    {
        HoldTool();
        var sending = await StartAfterAChangeAsync(hasTool);
        Call(Main, "stop_subagent", new { });
        Main.EnqueueText("ok");

        Assert.That(Chat.Interrupt("Stop it"), Is.True);
        await EndAsync(sending);

        const string told = $"{StoppedText}\n{ChangedLine}";
        Assert.That(Main.Requests, Has.Count.EqualTo(3));
        Assert.That(Main.Requests[2].Messages[^1].Content, Is.EqualTo(told));
        Assert.That(Describe(Chat.Turns[0]), Is.EqualTo(new[]
        {
            $"run_subagent Failed: {told}", "user: Stop it", $"stop_subagent Succeeded: {told}", "text: ok",
        }));
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(SubTurn.IsPaused, Is.False);
        Assert.That(await SendAsync("next"), Is.EqualTo("next"), "It knows already");
    }

    [Test]
    public async Task StopSubagent_NamesTheProcessesThatAreLeft()
    {
        AllowCommands();
        var wait = OperatingSystem.IsWindows() ? "findstr x" : "grep x";
        Call(Sub, "start_process", new { name = "web", command = wait, prefixes = Array.Empty<string>() });
        Sub.EnqueueHanging();
        var sending = Start();
        await UntilAsync(() => Sub.Requests.Count == 2);
        Call(Main, "stop_subagent", new { });
        Main.EnqueueText("ok");

        Assert.That(Chat.Interrupt("Stop it"), Is.True);
        await EndAsync(sending);

        Assert.That(Main.Requests[2].Messages[^1].Content, Is.EqualTo(
            $"{StoppedText}\n[The subagent started these background processes, which are still running: web]"));
    }

    [Test]
    public async Task StopSubagent_AfterItHasEndedDuringThePause_PassesOnTheResult()
    {
        var sending = await EndDuringThePauseAsync(new LlmToolCallRequest("c", "stop_subagent", "{}"));
        _main.SetResult();
        await EndAsync(sending);

        Assert.That(Main.Requests, Has.Count.EqualTo(3));
        Assert.That(Main.Requests[2].Messages[^1].Content,
            Is.EqualTo("The subagent has finished. Its result follows.\n\nIt is there."));
        Assert.That(Card.Result, Is.EqualTo("It is there."));
    }

    [Test]
    public async Task StopSubagent_WithoutOne_IsAnError()
    {
        Call(Main, "stop_subagent", new { });
        CallResult();
        Call(Main, "run_subagent", new { prompt = Prompt });
        Call(Main, "stop_subagent", new { });
        Main.EnqueueText("ok");

        await Chat.SendAsync("hi");

        Assert.That(Describe(Chat.Turns[0]), Is.EqualTo(new[]
        {
            "stop_subagent Failed: There is no subagent to stop.", "run_subagent Succeeded: It is there.",
            "stop_subagent Failed: There is no subagent to stop.", "text: ok",
        }));
    }

    [Test]
    public async Task StopSubagent_IsNotAToolOfTheSubagent()
    {
        Call(Sub, "stop_subagent", new { });
        CallResult();

        await RunAsync();

        Assert.That(Sub.Requests[0].Tools.Select(tool => tool.Name),
            Has.None.EqualTo("run_subagent").And.None.EqualTo("stop_subagent"));
        Assert.That(SubCalls[0].Result, Is.EqualTo("Unknown tool 'stop_subagent'."));
        Assert.That(Main.Requests[0].Tools.Select(tool => tool.Name), Has.Member("stop_subagent"));
    }

    [Test]
    public async Task RunSubagentDuringAPause_IsAnErrorUntilTheFirstIsStopped()
    {
        Sub.EnqueueHanging();
        var sending = Start();
        await UntilAsync(() => Sub.Requests.Count == 1);
        Call(Chats.For("Other"), "subagent_result", new { result = "other" });
        Call(Main, "run_subagent", new { prompt = "Other" });
        Call(Main, "stop_subagent", new { });
        Call(Main, "run_subagent", new { prompt = "Other" });
        Main.EnqueueText("ok");

        Assert.That(Chat.Interrupt("Do the other one"), Is.True);
        await EndAsync(sending);

        var calls = Chat.Turns[0].Items.OfType<ToolCallItem>().ToList();
        Assert.That(calls.Select(call => call.State), Is.EqualTo(new[]
        {
            ToolCallState.Failed, ToolCallState.Failed, ToolCallState.Succeeded, ToolCallState.Succeeded,
        }));
        Assert.That(calls[1].Result, Does.StartWith("There is already a subagent, which is paused."));
        Assert.That(calls[1].Subagent, Is.Null);
        Assert.That(calls[3].Result, Is.EqualTo("other"));
    }

    [Test]
    public async Task OtherCallsInTheInterruptedReply_AreNotRun()
    {
        Sub.EnqueueHanging();
        CallResult();
        Main.EnqueueToolCalls(
            new LlmToolCallRequest("c1", "run_subagent", JsonSerializer.Serialize(new { prompt = Prompt })),
            new LlmToolCallRequest("c2", "read_file", "{}"),
            new LlmToolCallRequest("c3", "run_subagent", JsonSerializer.Serialize(new { prompt = "Other" })));
        Main.EnqueueText("Two").EnqueueText("ok");
        var sending = Chat.SendAsync("hi");
        await UntilAsync(() => Sub.Requests.Count == 1);

        Assert.That(Chat.Interrupt("How far?"), Is.True);
        await EndAsync(sending);

        const string notRun = "This wasn't run, because the user sent a message. Call it again if it is still needed.";
        Assert.That(Describe(Main.Requests[1])[^3..],
            Is.EqualTo(new[] { $"Tool: {Paused}How far?{WhatToDo}", $"Tool: {notRun}", $"Tool: {notRun}" }));
        Assert.That(Describe(Chat.Turns[0]), Is.EqualTo(new[]
        {
            "run_subagent Succeeded: It is there.", "user: How far?", $"read_file Failed: {notRun}",
            $"run_subagent Failed: {notRun}", "text: Two", "text: ok",
        }));
        Assert.That(Chats.Tool.Invocations, Is.Empty);
    }

    [Test]
    public async Task SecondInterruption_IsAUserMessageAfterTheReply()
    {
        Sub.EnqueueHanging().EnqueueHanging(new LlmContentDelta("Let me"));
        CallResult();
        var sending = Start();
        await UntilAsync(() => Sub.Requests.Count == 1);
        Main.EnqueueText("Two");
        HoldMain("Three");
        Assert.That(Chat.Interrupt("How far?"), Is.True);
        await UntilAsync(() => Sub.Requests.Count == 2);
        Assert.That(Chat.Turns[0].Activity, Is.EqualTo(TurnActivity.RunningTools));
        Assert.That(SubTurn.IsPaused, Is.False);

        Assert.That(Chat.Interrupt("And now?"), Is.True);

        await UntilMainWritesAsync("Three");
        Assert.That(SubTurn.IsPaused, Is.True);
        Assert.That(Describe(Main.Requests[2])[4..],
            Is.EqualTo(new[] { "Assistant: Two", $"User: {PausedNote}And now?" }));
        _main.SetResult();
        await EndAsync(sending);

        Assert.That(Describe(Main.Requests[3])[6..],
            Is.EqualTo(new[] { "Assistant: Three", $"User: {FinishedNote}It is there." }));
        string[] items =
        [
            "run_subagent Succeeded: It is there.", "user: How far?", "text: Two", "user: And now?", "text: Three",
            "text: ok",
        ];
        Assert.That(Describe(Chat.Turns.Single()), Is.EqualTo(items));
        Chats.Reload();
        Assert.That(Describe((await Chats.OpenAsync(Chat.Id)).Turns.Single()), Is.EqualTo(items));
    }

    [Test]
    public async Task WaitingNotes_GoBeforeTheMessageOnce([Values] bool isSecond)
    {
        Sub.EnqueueHanging();
        if (isSecond) Sub.EnqueueHanging();
        CallResult();
        var sending = Start();
        await UntilAsync(() => Sub.Requests.Count == 1);
        if (isSecond) Main.EnqueueText("Two");
        HoldMain("Three");
        if (isSecond)
        {
            Assert.That(Chat.Interrupt("How far?"), Is.True);
            await UntilAsync(() => Sub.Requests.Count == 2);
        }
        Chat.AddFolder(Outside.Path);
        Assert.That(Chats.Store.ReadSession(Chat.Id).Notes, Has.Count.EqualTo(1));

        Assert.That(Chat.Interrupt("And now?"), Is.True);

        await UntilMainWritesAsync("Three");
        var note = $"[Note: The user added the folder {Slashes(Outside.Path)}. You can write there too.]\n";
        Assert.That(Main.Requests[^1].Messages[^1].Content, Is.EqualTo(isSecond
            ? $"{note}{PausedNote}And now?"
            : $"{Paused}{note}\nAnd now?{WhatToDo}"));
        // Dropped together with the save that has the message.
        Assert.That(Chats.Store.ReadSession(Chat.Id).Notes, Is.Null);
        Assert.That(Chats.Store.ReadChat(Chat.Id).Messages[^1].Content, Does.Contain(note));
        _main.SetResult();
        await EndAsync(sending);
        Assert.That(await SendAsync("next"), Is.EqualTo("next"));
    }

    [Test]
    public async Task Limit_CountsTheWholeTurnOfTheMainModel()
    {
        Chats.Settings = Chats.Settings with { MaxRoundTrips = 3 };
        Sub.EnqueueHanging();
        CallResult();
        var sending = Start();
        await UntilAsync(() => Sub.Requests.Count == 1);
        Main.EnqueueText("Two");
        Call(Main, "read_file", new { });
        Main.EnqueueText("ok");

        Assert.That(Chat.Interrupt("How far?"), Is.True);
        await sending;

        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.RoundTripLimitReached));
        Assert.That(Main.Requests, Has.Count.EqualTo(3));
        await Chat.ContinueAsync();
        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.Completed));
    }

    // The ends.

    [Test]
    public async Task SubagentThatEndsDuringThePause_PassesOnItsResultAfterTheReply()
    {
        var sending = await EndDuringThePauseAsync();
        Assert.That(Main.Requests, Has.Count.EqualTo(2));
        Assert.That(Chat.CanInterrupt, Is.False);
        Assert.That(Chat.Interrupt("More"), Is.False);
        _main.SetResult();
        await EndAsync(sending);

        Assert.That(Describe(Main.Requests[2])[4..],
            Is.EqualTo(new[] { "Assistant: Two", $"User: {FinishedNote}It is there." }));
    }

    [Test]
    public async Task StopOnTheCardWhileTheMainModelAnswers_IsToldAfterTheReply()
    {
        var sending = await StartAfterAChangeAsync();
        HoldMain("Two");
        Assert.That(Chat.Interrupt("How far?"), Is.True);
        await UntilMainWritesAsync("Two");

        Chat.StopSubagent(SubTurn);

        const string told = $"{StoppedResult}\n{ChangedLine}";
        await UntilAsync(() => Card.State == ToolCallState.Failed);
        Assert.That(Card.Result, Is.EqualTo(told));
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.Running));
        _main.SetResult();
        await EndAsync(sending);

        Assert.That(Main.Requests[2].Messages[^1].Content, Is.EqualTo(FinishedNote + told));
        Assert.That(await SendAsync("next"), Is.EqualTo("next"));
    }

    [Test]
    public async Task StopOfTheTurnDuringAPause_LeavesANote([Values] bool hasTool)
    {
        HoldTool();
        var sending = await StartAfterAChangeAsync(hasTool);
        HoldMain("Two");
        Assert.That(Chat.Interrupt("How far?"), Is.True);
        await UntilMainWritesAsync("Two");

        Chat.Stop();
        await sending;

        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.Stopped));
        await AssertEndedWithTheTurnAsync();
    }

    [Test]
    public async Task StopOfTheTurnAfterTheSubagentHasGoneOn_LeavesANote()
    {
        Write(Sub, "a.txt");
        Sub.EnqueueHanging().EnqueueHanging();
        var sending = Start();
        await UntilAsync(() => Sub.Requests.Count == 2);
        Main.EnqueueText("Two");
        Assert.That(Chat.Interrupt("How far?"), Is.True);
        await UntilAsync(() => Sub.Requests.Count == 3);

        Chat.Stop();
        Assert.That(Chat.Interrupt("More"), Is.False);
        await sending;

        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.Stopped));
        await AssertEndedWithTheTurnAsync();
    }

    [Test]
    public async Task StopOfTheTurnRightAfterTheMessage_KeepsTheMessage()
    {
        var sending = await StartAfterAChangeAsync();

        Assert.That(Chat.Interrupt("How far?"), Is.True);
        Chat.Stop();
        await sending;

        Assert.That(Chat.Turns[0].Items[1], Is.InstanceOf<UserMessageItem>());
        await AssertEndedWithTheTurnAsync();
        Assert.That(Main.Requests[^1].Messages.Select(message => message.Content),
            Has.Exactly(1).EqualTo($"{Paused}How far?{WhatToDo}"));
    }

    [Test]
    public async Task FailedRequestOfTheMainModelDuringAPause_StopsTheSubagent()
    {
        var sending = await StartAfterAChangeAsync();
        Main.EnqueueFailing(new HttpRequestException("gone"), new LlmContentDelta("Tw"));

        Assert.That(Chat.Interrupt("How far?"), Is.True);
        await sending;

        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.Failed));
        Assert.That(Chat.Turns[0].Error, Is.EqualTo("gone"));
        // Trying again answers the message.
        Main.EnqueueText("Two");
        await Chat.ContinueAsync();
        Assert.That(Describe(Main.Requests[2]), Is.EqualTo(Describe(Main.Requests[1])));
        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.Completed));
        await AssertEndedWithTheTurnAsync();
    }

    [Test]
    public async Task LimitOfTheMainModelDuringAPause_StopsTheSubagent()
    {
        Chats.Settings = Chats.Settings with { MaxRoundTrips = 2 };
        var sending = await StartAfterAChangeAsync();
        Call(Main, "read_file", new { });

        Assert.That(Chat.Interrupt("How far?"), Is.True);
        await sending;

        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.RoundTripLimitReached));
        await AssertEndedWithTheTurnAsync();
    }

    [Test]
    public async Task ResultThatTheMainModelHasNotGot_IsInTheNoteAfterStop()
    {
        var sending = await EndDuringThePauseAsync();

        Chat.Stop();
        await sending;

        Assert.That(Card.State, Is.EqualTo(ToolCallState.Succeeded));
        Assert.That(await SendAsync("next"),
            Is.EqualTo("[Note: The subagent has finished. Its result was:\nIt is there.]\n\nnext"));
        Assert.That(await SendAsync("more"), Is.EqualTo("more"));
    }

    [Test]
    public async Task AppThatEndsDuringAPause_KeepsTheMessageAndLeavesANote()
    {
        await StartAfterAChangeAsync();
        HoldMain("Two");
        Assert.That(Chat.Interrupt("How far?"), Is.True);
        await UntilMainWritesAsync("Two");

        Chats.Reload();
        var loaded = await Chats.OpenAsync(Chat.Id);

        Assert.That(Describe(loaded.Turns[0]),
            Is.EqualTo(new[] { $"run_subagent Failed: {SavedTurn.InterruptedError}", "user: How far?" }));
        Assert.That(await SendAsync("next", loaded),
            Is.EqualTo($"{StoppedNote}[Note: {ChangedLine[1..]}\n\nnext"));
        Assert.That(Main.Requests[^1].Messages[^2].Content, Is.EqualTo($"{Paused}How far?{WhatToDo}"));
    }

    // When it can be interrupted.

    [Test]
    public async Task Interrupt_WithoutASubagentOrAMessage_DoesNothing()
    {
        Assert.That(Chat.Interrupt("hi"), Is.False);
        Main.Enqueue(new ScriptedReply([new LlmContentDelta("Two")], Gate: _main.Task));
        var sending = Chat.SendAsync("hi");
        await UntilMainWritesAsync("Two");
        Assert.That(Chat.CanInterrupt, Is.False);
        Assert.That(Chat.Interrupt("more"), Is.False);
        _main.SetResult();
        await sending;
        Assert.That(Chat.Interrupt("more"), Is.False);
        Assert.That(Describe(Chat.Turns.Single()), Is.EqualTo(new[] { "text: Two" }));

        Sub.EnqueueHanging();
        sending = Start();
        await UntilAsync(() => Sub.Requests.Count == 1);
        Assert.That(Chat.Interrupt(" \n"), Is.False);
        Assert.That(SubTurn.IsPaused, Is.False);
        Chat.Stop();
        await sending;
    }

    [Test]
    public async Task Interrupt_WhenTheSubagentHasJustEnded_DoesNothing()
    {
        CallResult();
        bool? isTaken = null;
        // Raised by the thread of the subagent, before the main model goes on.
        Chat.Changed += () =>
        {
            if (isTaken is null && Chat.Turns[0].Items.OfType<ToolCallItem>().FirstOrDefault()
                    is { Subagent.Status: TurnStatus.Completed })
                isTaken = Chat.Interrupt("How far?");
        };

        await RunAsync();

        Assert.That(isTaken, Is.False);
        Assert.That(Describe(Chat.Turns[0]), Is.EqualTo(new[] { "run_subagent Succeeded: It is there.", "text: ok" }));
    }

    [Test]
    public async Task Interrupt_AtTheSameTimeAsTheEnd_LosesNeitherTheMessageNorTheResult()
    {
        const int count = 60;
        var taken = 0;
        for (var i = 0; i < count; i++)
        {
            using var isEnding = new ManualResetEventSlim();
            CallResult($"result {i}");
            Call(Main, "run_subagent", new { prompt = Prompt });
            // One more than needed if the message isn't taken.
            Main.EnqueueText("ok").EnqueueText("ok");
            // Both orders come up with these, but nothing depends on how often.
            var delay = i * 5;
            var interrupting = Task.Run(() =>
            {
                isEnding.Wait();
                Thread.SpinWait(delay);
                return Chat.Interrupt("How far?");
            });

            Chat.Changed += SetWhenItEnds;
            await Chat.SendAsync("hi");
            Chat.Changed -= SetWhenItEnds;
            var isTaken = await interrupting;
            var turn = Chat.Turns[^1];
            if (isTaken) taken++;
            else await Chat.SendAsync("again");

            Assert.That(turn.Status, Is.EqualTo(TurnStatus.Completed), turn.Error);
            Assert.That(Card.Result, Is.EqualTo($"result {i}"));
            Assert.That(turn.Items.OfType<UserMessageItem>().Count(), Is.EqualTo(isTaken ? 1 : 0));
            var told = Main.Requests[^1].Messages.Select(message => message.Content).ToList();
            Assert.That(told.Count(text => text.StartsWith(Paused, StringComparison.Ordinal)), Is.EqualTo(taken));
            Assert.That(told.Count(text => text.EndsWith($"result {i}", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(Main.RepliesLeft, Is.Zero);

            void SetWhenItEnds()
            {
                if (Chat.Turns[^1].Items.OfType<ToolCallItem>().FirstOrDefault()?.Subagent?.LastItem
                        is ToolCallItem { State: ToolCallState.Succeeded })
                    isEnding.Set();
            }
        }
        TestContext.Out.WriteLine($"{taken} of {count} messages were taken.");
    }

    // Undo.

    [Test]
    public async Task Undo_WhenBothChangedAFileDuringThePause_PutsTheFirstContentBack([Values] bool isSubagentFirst)
    {
        Work.WriteFile("a.txt", "old");
        var path = Path.Combine(Work.Path, "a.txt");
        WriteInTheTool(path, "sub");
        Sub.EnqueueToolCall("s", "read_file", "{}");
        CallResult();
        var sending = Start();
        await UntilAsync(() => Chats.Tool.Invocations.Count == 1);
        var call = new LlmToolCallRequest("c", "write_file", JsonSerializer.Serialize(new { path, content = "main" }));
        if (isSubagentFirst)
        {
            HoldMain("One", call);
            Main.EnqueueText("ok");
        }
        else
        {
            Main.EnqueueToolCalls(call);
            HoldMain("One");
        }

        Assert.That(Chat.Interrupt("Change it"), Is.True);
        await UntilMainWritesAsync("One");
        _tool.SetResult();
        await UntilAsync(() => SubCalls[0].State == ToolCallState.Succeeded);
        _main.SetResult();
        await EndAsync(sending);

        Assert.That(File.ReadAllText(path), Is.EqualTo(isSubagentFirst ? "main" : "sub"));
        var ofSubagent = SubCalls[0].Change!;
        var ofMain = Chat.Turns[0].Items.OfType<ToolCallItem>().Single(item => item.ToolName == "write_file").Change!;
        Assert.That(Chat.Turns[0].Changes, Is.EqualTo(isSubagentFirst ? [ofSubagent, ofMain] : new[] { ofMain, ofSubagent }));
        Assert.That(Chat.Turns[0].Changes.Select(change => change.Number), Is.EqualTo(new[] { 1, 2 }));

        // Also after a restart.
        Chats.Reload();
        var loaded = await Chats.OpenAsync(Chat.Id);
        var result = await loaded.UndoAsync(loaded.Turns[0], []);
        Assert.That(result.ChangedSince, Is.Empty);
        Assert.That(result.IsUndone, Is.True);
        Assert.That(File.ReadAllText(path), Is.EqualTo("old"));
    }

    // Saving.

    [Test]
    public async Task SavingFromTwoThreads_KeepsEveryMessage()
    {
        const int count = 100;
        var readOnly = Path.Combine(Work.Path, "readonly.txt");
        File.WriteAllText(readOnly, "old");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        var failures = 0;
        var isMainDone = false;
        Chats.Tool.Responder = async _ =>
        {
            // The first call is that of the subagent, and the others are those of the main model.
            var call = Chats.Tool.Invocations.Count;
            if (call > 1)
            {
                // So that neither is done before the other has started.
                await UntilAsync(() => Volatile.Read(ref failures) >= call / 4);
                return ToolResult.Ok("main");
            }

            var files = Chats.Tool.Invocations[0].Context.Files;
            await _tool.Task;
            while (!Volatile.Read(ref isMainDone))
            {
                // Each failure saves the chat twice: before the change, and when it is taken back.
                using var target = (await files.OpenAsync(readOnly, CancellationToken.None)).Target!;
                if (await target.WriteAsync("new"u8.ToArray()) is not null) Interlocked.Increment(ref failures);
            }
            return ToolResult.Ok("sub");
        };
        var errors = new ConcurrentQueue<string>();
        Chat.Changed += () =>
        {
            if (Chat.SaveError is { } error) errors.Enqueue(error);
        };
        Chats.Settings = Chats.Settings with { MaxRoundTrips = 1000 };
        Sub.EnqueueToolCall("s", "read_file", "{}");
        CallResult();
        try
        {
            var sending = Start();
            await UntilAsync(() => Chats.Tool.Invocations.Count == 1);
            for (var i = 0; i < count; i++) Main.EnqueueToolCall($"m{i}", "read_file", "{}");
            Main.EnqueueText("Two").EnqueueText("ok");
            Assert.That(Chat.Interrupt("Read a lot"), Is.True);
            _tool.SetResult();
            await UntilMainWritesAsync("Two");
            Volatile.Write(ref isMainDone, true);
            await EndAsync(sending);
        }
        finally
        {
            Volatile.Write(ref isMainDone, true);
            File.SetAttributes(readOnly, FileAttributes.Normal);
        }

        Assert.That(errors, Is.Empty);
        Assert.That(File.ReadAllText(readOnly), Is.EqualTo("old"));
        var saved = Chats.Store.ReadChat(Chat.Id).Messages;
        Assert.That(saved.SkipLast(1).Select(message => message.Content),
            Is.EqualTo(Main.Requests[^1].Messages.Select(message => message.Content)));
        Assert.That(saved[^1].Content, Is.EqualTo("ok"));
        Assert.That(saved.Count(message => message.Content == "main"), Is.EqualTo(count));
        Chats.Reload();
        var loaded = await Chats.OpenAsync(Chat.Id);
        Assert.That(Describe(loaded.Turns[0]), Is.EqualTo(Describe(Chat.Turns[0])));
        Assert.That(await SendAsync("next", loaded), Is.EqualTo("next"));
    }

    private static void Write(FakeChatCompletionClient model, string path) =>
        Call(model, "write_file", new { path, content = "new" });

    /// <summary>Sends a message that makes the main model run the subagent.</summary>
    private Task Start()
    {
        Call(Main, "run_subagent", new { prompt = Prompt });
        return Chat.SendAsync("hi");
    }

    /// <summary>Like <see cref="Start"/>, and waits until the subagent has changed a file, and its second reply or its
    /// tool hangs.</summary>
    private async Task<Task> StartAfterAChangeAsync(bool hasTool = false)
    {
        Write(Sub, "a.txt");
        if (hasTool) Sub.EnqueueToolCall("s", "read_file", "{}");
        else Sub.EnqueueHanging(new LlmContentDelta("Let me"));
        var sending = Start();
        await UntilAsync(() => Sub.Requests.Count == 2 && (!hasTool || Chats.Tool.Invocations.Count == 1));
        return sending;
    }

    /// <summary>Like <see cref="Start"/>, and interrupts the subagent while it passes on its result, so that it ends
    /// during the pause. The main model then waits in <see cref="HoldMain"/> with these calls.</summary>
    private async Task<Task> EndDuringThePauseAsync(params LlmToolCallRequest[] calls)
    {
        CallResult();
        bool? isTaken = null;
        // Raised by the thread of the subagent, which only runs the tool after this.
        Chat.Changed += () =>
        {
            if (isTaken is null && Chat.Turns[^1].Items.OfType<ToolCallItem>().FirstOrDefault()?.Subagent?.LastItem
                    is ToolCallItem { State: ToolCallState.Pending })
                isTaken = Chat.Interrupt("How far?");
        };
        Call(Main, "run_subagent", new { prompt = Prompt });
        HoldMain("Two", calls);
        var sending = Chat.SendAsync("hi");

        await UntilMainWritesAsync("Two");
        await UntilAsync(() => Card.State == ToolCallState.Succeeded);
        Assert.That(isTaken, Is.True);
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Completed));
        Assert.That(SubTurn.IsPaused, Is.False);
        return sending;
    }

    /// <param name="answered">A question that was answered just now, so it can still be there.</param>
    private async Task EndAsync(Task sending, UserQuestion? answered = null)
    {
        await UntilAsync(() => sending.IsCompleted || Chat.Question is { } question && question != answered);
        Assert.That(sending.IsCompleted, Is.True, "There is another question.");
        await sending;
        Assert.That(Chat.Turns[^1].Status, Is.EqualTo(TurnStatus.Completed), Chat.Turns[^1].Error);
    }

    /// <summary>Adds a reply of the main model that waits for <see cref="_main"/> after its text, and then one that only
    /// says "ok".</summary>
    private void HoldMain(string text, params LlmToolCallRequest[] calls) =>
        Main.Enqueue(new ScriptedReply([new LlmContentDelta(text)], calls, Gate: _main.Task)).EnqueueText("ok");

    private Task UntilMainWritesAsync(string text) =>
        UntilAsync(() => Chat.Turns.Count > 0 && Chat.Turns[^1].LastItem is AssistantTextItem item && item.Text == text, text);

    /// <summary>Ends when the chat raises its event while this is true.</summary>
    private Task ChangedAsync(Func<bool> condition)
    {
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Chat.Changed += () =>
        {
            if (condition()) changed.TrySetResult();
        };
        return changed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    /// <summary>Makes every call of <see cref="Sessions.TestChats.Tool"/> wait for <see cref="_tool"/>.</summary>
    private void HoldTool() => Chats.Tool.Responder = async token =>
    {
        await _tool.Task.WaitAsync(token);
        return ToolResult.Ok("ok");
    };

    /// <summary>Makes <see cref="Sessions.TestChats.Tool"/>, which only the subagent may call then, wait for
    /// <see cref="_tool"/> and write a file.</summary>
    private void WriteInTheTool(string path, string content) => Chats.Tool.Responder = async token =>
    {
        var files = Chats.Tool.Invocations[^1].Context.Files;
        await _tool.Task.WaitAsync(token);
        var opening = files.OpenAsync(path, token);
        _isOpening.SetResult();
        var opened = await opening;
        if (!opened.Success) return ToolResult.Error(opened.Error);
        using var target = opened.Target;
        return await target.WriteAsync(System.Text.Encoding.UTF8.GetBytes(content)) is { } error
            ? ToolResult.Error(error)
            : ToolResult.Ok("ok");
    };

    /// <summary>The turn has ended during a pause after <see cref="StartAfterAChangeAsync"/>.</summary>
    private async Task AssertEndedWithTheTurnAsync()
    {
        Assert.That(Chat.IsRunning, Is.False);
        Assert.That(Chat.CanInterrupt, Is.False);
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(SubTurn.IsPaused, Is.False);
        Assert.That(SubTurn.Activity, Is.EqualTo(TurnActivity.Idle));
        Assert.That(SubCalls.Select(call => call.State), Has.None.EqualTo(ToolCallState.Pending));
        Assert.That(Describe(Chat.Turns[0])[0], Is.EqualTo($"run_subagent Failed: {StoppedText}\n{ChangedLine}"));

        Assert.That(await SendAsync("next"), Is.EqualTo($"{StoppedNote}[Note: {ChangedLine[1..]}\n\nnext"));
        Assert.That(await SendAsync("more"), Is.EqualTo("more"));
    }
}
