using System.Collections.Concurrent;
using System.Text.Json;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Subagents;
using Raccacodey.Agent.Tests.Chat;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Subagents;

/// <summary>Messages of the user while a subagent works: the pauses during questions about writes and commands, and
/// the subagents that change files or start processes. The unit tests of the same name have the rest.</summary>
public class SubagentInterruptTests : SubagentTests
{
    private const string Paused = "The subagent is paused, because the user sent this message:\n\n";

    private const string WhatToDo =
        "\n\nAnswer it. The subagent goes on by itself once you have finished your reply, and you get its result then.\n"
        + "Use stop_subagent if the user wants it to stop.";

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

    // The ends.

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

    /// <summary>Makes every call of <see cref="Tests.Sessions.TestChats.Tool"/> wait for <see cref="_tool"/>.</summary>
    private void HoldTool() => Chats.Tool.Responder = async token =>
    {
        await _tool.Task.WaitAsync(token);
        return ToolResult.Ok("ok");
    };

    /// <summary>Makes <see cref="Tests.Sessions.TestChats.Tool"/>, which only the subagent may call then, wait for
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
