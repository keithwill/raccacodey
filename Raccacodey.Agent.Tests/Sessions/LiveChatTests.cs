using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Chat;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.Tests.Sessions;

public class LiveChatTests
{
    private MemoryChatStore _store = null!;
    private TestChats _chats = null!;
    private LiveChat _chat = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new MemoryChatStore();
        _chats = new TestChats(_store);
        _chat = _chats.Manager.Create();
    }

    [TearDown]
    public async Task TearDown() => await _chats.DisposeAsync();

    [Test]
    public async Task NothingIsWrittenBeforeTheFirstMessage()
    {
        _chat.Rename("My chat");
        _chat.AddFolder(Path.GetTempPath());
        await _chat.SendAsync("  \n");
        await _chat.ContinueAsync();
        _chat.Stop();
        await _chats.Manager.StopAllAsync();

        Assert.Multiple(() =>
        {
            Assert.That(_store.SessionJson(_chat.Id), Is.Null);
            Assert.That(_store.ChatJson(_chat.Id), Is.Null);
            Assert.That(_store.ScratchFoldersCreated, Is.Empty);
            Assert.That(_chats.Manager.Chats, Is.Empty);
            Assert.That(_chat.HasStarted, Is.False);
            Assert.That(_chat.ContextTokens, Is.Zero);
        });
    }

    [Test]
    public async Task Sending_ShowsTheTurnAtOnce()
    {
        _chats.Llm.EnqueueHanging();

        var sending = _chat.SendAsync("hi");

        Assert.Multiple(() =>
        {
            Assert.That(_chat.HasStarted, Is.True);
            Assert.That(_chat.IsRunning, Is.True);
            Assert.That(_chat.Turns.Single().UserMessage, Is.EqualTo("hi"));
            Assert.That(_chats.Manager.Chats.Single().IsRunning, Is.True);
            Assert.That(sending.IsCompleted, Is.False);
        });

        // Ignored, because the chat is running.
        await _chat.SendAsync("again");
        await _chat.ContinueAsync();
        Assert.That(_chat.Turns, Has.Count.EqualTo(1));

        _chat.Stop();
        await sending;
        Assert.That(_chat.IsRunning, Is.False);
        Assert.That(_chats.Manager.Chats.Single().IsRunning, Is.False);
    }

    [Test]
    public async Task ToolThatBlocks_DoesNotBlockTheCaller()
    {
        using var release = new ManualResetEventSlim();
        _chats.Tool.Responder = _ =>
        {
            release.Wait();
            return Task.FromResult(ToolResult.Ok("found"));
        };
        _chats.Llm.EnqueueToolCall("c1", "read_file", "{}").EnqueueText("done");

        var sending = _chat.SendAsync("search");
        await UntilAsync(() => _chats.Tool.Invocations.Count == 1);

        Assert.That(sending.IsCompleted, Is.False);
        release.Set();
        await sending;
        Assert.That(Describe(_chat.Turns[0]), Is.EqualTo(new[] { "read_file Succeeded: found", "text: done" }));
    }

    [Test]
    public async Task WorkingFolder_IsTheScratchFolderOrTheChosenOne()
    {
        _chats.Llm.EnqueueToolCall("c1", "read_file", "{}").EnqueueText("ok")
            .EnqueueToolCall("c1", "read_file", "{}").EnqueueText("ok");
        var chosen = Path.Combine(_chats.Paths.Root, "project");
        var other = _chats.Manager.Create();
        other.AddFolder(chosen + Path.DirectorySeparatorChar);

        await _chat.SendAsync("hi");
        await other.SendAsync("hi");

        var scratch = _chats.Paths.ScratchFolder(_chat.Id);
        Assert.Multiple(() =>
        {
            Assert.That(_chat.ScratchFolder, Is.EqualTo(scratch));
            Assert.That(_store.ScratchFoldersCreated, Is.EqualTo(new[] { _chat.Id, other.Id }));
            Assert.That(_chat.Folder, Is.Null);
            Assert.That(other.Folder, Is.EqualTo(chosen));
            Assert.That(_chats.Tool.Invocations.Select(call => call.Context.WorkingFolder),
                Is.EqualTo(new[] { scratch, chosen }));
            Assert.That(_chats.Llm.Requests[0].Messages[0].Content, Does.Contain(scratch.Replace('\\', '/')));
        });
    }

    private const string FiftyCharacters = "123456789 123456789 123456789 123456789 123456789 ";

    [TestCase("How does this work?", "How does this work?")]
    [TestCase("\n  First line  \r\nsecond line", "First line")]
    [TestCase(FiftyCharacters + "1234567890", FiftyCharacters + "1234567890")]
    [TestCase(FiftyCharacters + "12345678901", FiftyCharacters + "1234567890…")]
    [TestCase(FiftyCharacters + "123456789\U0001F99D!", FiftyCharacters + "123456789…")]
    public async Task Title_IsTheFirstLineOfTheFirstMessage(string message, string title)
    {
        Assert.That(_chat.Title, Is.EqualTo("New chat"));
        _chats.Llm.EnqueueText("ok").EnqueueText("ok");

        await _chat.SendAsync(message);
        await _chat.SendAsync("something else");

        Assert.That(_chat.Title, Is.EqualTo(title));
        Assert.That(_chats.Reload().Chats.Single().Title, Is.EqualTo(title));
    }

    [Test]
    public async Task CustomTitle_ReplacesTheOther()
    {
        _chat.Rename("  Before  ");
        Assert.That(_chat.Title, Is.EqualTo("Before"));
        _chats.Llm.EnqueueText("ok");
        await _chat.SendAsync("hi");
        Assert.That(_chats.Manager.Chats.Single().Title, Is.EqualTo("Before"));

        _chat.Rename("After");

        Assert.That(_chats.Manager.Chats.Single().Title, Is.EqualTo("After"));
        Assert.That(_chats.Reload().Chats.Single().Title, Is.EqualTo("After"));
        var reopened = await _chats.OpenAsync(_chat.Id);
        Assert.That(reopened.Title, Is.EqualTo("After"));

        reopened.Rename(" ");
        Assert.That(reopened.Title, Is.EqualTo("hi"));
        Assert.That(_chats.Reload().Chats.Single().Title, Is.EqualTo("hi"));
    }

    [Test]
    public async Task StoppedReply_StaysAndCannotBeContinued()
    {
        _chats.Llm.EnqueueHanging(new LlmReasoningDelta("hmm"), new LlmContentDelta("The ans")).EnqueueText("ok");
        var sending = _chat.SendAsync("hi");
        await UntilAsync(() => Describe(_chat.Turns[0]).Contains("text (open): The ans"));

        _chat.Stop();
        await sending;

        Assert.That(Describe(_chat.Turns[0]), Is.EqualTo(new[] { "reasoning: hmm", "text: The ans" }));
        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(_chat.CanContinue, Is.False);
        await _chat.ContinueAsync();
        Assert.That(_chats.Llm.Requests, Has.Count.EqualTo(1));

        await _chat.SendAsync("go on");
        Assert.That(Describe(_chats.Llm.Requests[1])[1..],
            Is.EqualTo(new[] { "User: hi", "Assistant: The ans", "User: go on" }));
    }

    [Test]
    public async Task FailedTurn_CanBeTriedAgain()
    {
        _chats.Llm.EnqueueFailing(new HttpRequestException("server went away"), new LlmContentDelta("The ans"))
            .EnqueueText("The answer");

        await _chat.SendAsync("hi");

        Assert.Multiple(() =>
        {
            Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Failed));
            Assert.That(_chat.Turns[0].Error, Is.EqualTo("server went away"));
            Assert.That(_chat.Turns[0].Items, Is.Empty);
            Assert.That(_chat.CanContinue, Is.True);
        });

        await _chat.ContinueAsync();

        Assert.Multiple(() =>
        {
            Assert.That(_chat.Turns.Single().Status, Is.EqualTo(TurnStatus.Completed));
            Assert.That(_chat.Turns[0].Error, Is.Null);
            Assert.That(Describe(_chat.Turns[0]), Is.EqualTo(new[] { "text: The answer" }));
            Assert.That(_chats.Llm.Requests[1].Messages, Is.EqualTo(_chats.Llm.Requests[0].Messages));
            Assert.That(_chat.CanContinue, Is.False);
        });
    }

    [Test]
    public async Task RoundTripLimit_CanBeContinued()
    {
        for (var i = 0; i < 100; i++) _chats.Llm.EnqueueToolCall("c", "read_file", "{}");
        _chats.Llm.EnqueueText("done");

        await _chat.SendAsync("loop");
        Assert.That(_chats.Llm.Requests, Has.Count.EqualTo(100));
        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.RoundTripLimitReached));
        Assert.That(Describe(_chat.Turns[0]), Has.All.EqualTo("read_file Succeeded: read_file ok"));

        await _chat.ContinueAsync();
        Assert.That(_chat.Turns.Single().Status, Is.EqualTo(TurnStatus.Completed));
        Assert.That(Describe(_chat.Turns[0])[^1], Is.EqualTo("text: done"));
    }

    [Test]
    public async Task RoundTripLimit_IsTakenFromTheSettings_AlsoDuringATurn()
    {
        for (var i = 0; i < 10; i++) _chats.Llm.EnqueueToolCall("c", "read_file", "{}");
        _chats.Settings = _chats.Settings with { MaxRoundTrips = 2 };

        await _chat.SendAsync("loop");
        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.RoundTripLimitReached));
        Assert.That(_chats.Llm.Requests, Has.Count.EqualTo(2));

        _chat.Changed += () =>
        {
            if (_chats.Llm.Requests.Count == 3) _chats.Settings = _chats.Settings with { MaxRoundTrips = 4 };
        };
        await _chat.ContinueAsync();
        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.RoundTripLimitReached));
        Assert.That(_chats.Llm.Requests, Has.Count.EqualTo(6));
    }

    [Test]
    public async Task MessageSentWithoutAServer_CanBeTriedAgain()
    {
        _chats.Settings = new AppSettings();
        await _chat.SendAsync("hi");
        Assert.That(_chat.Turns[0].Error, Does.StartWith("There is no server"));

        _chats.Settings = new AppSettings(new ServerSettings("http://new/v1"));
        _chats.Llm.EnqueueText("hello");
        await _chat.ContinueAsync();

        Assert.That(Describe(_chat.Turns[0]), Is.EqualTo(new[] { "text: hello" }));
        Assert.That(Describe(_chats.Llm.Requests[0])[1..], Is.EqualTo(new[] { "User: hi" }));
    }

    [Test]
    public async Task EachMessageUsesTheCurrentServer()
    {
        _chats.Llm.EnqueueText("a").EnqueueText("b");
        ServerSettings first = new("http://first/v1"), second = new("http://second/v1");

        _chats.Settings = new AppSettings(first);
        await _chat.SendAsync("one");
        _chats.Settings = new AppSettings(second);
        await _chat.SendAsync("two");

        Assert.That(_chats.ServersUsed, Is.EqualTo(new[] { first, second }));
    }

    [Test]
    public async Task ContextSize_IsAskedForWithoutWaiting()
    {
        var answer = new TaskCompletionSource<int?>();
        var asked = 0;
        _chats.ContextSize = server =>
        {
            if (server.Url.Contains("silent")) return Task.FromResult<int?>(null);
            Interlocked.Increment(ref asked);
            return answer.Task;
        };
        _chats.Llm.Enqueue(new ScriptedReply([new LlmContentDelta("a"), new LlmUsageUpdate(5000, 2)]));
        _chats.Llm.EnqueueText("b").EnqueueText("c");

        await _chat.SendAsync("one");
        Assert.That(_chat.MaxContextTokens, Is.Null);
        // The server counted 5,000 for the request, and the reply of one character came after it.
        Assert.That(_chat.ContextTokens, Is.EqualTo(5001));

        answer.SetResult(8192);
        await UntilAsync(() => _chat.MaxContextTokens == 8192);
        await _chat.SendAsync("two");
        Assert.That(asked, Is.EqualTo(2));

        _chats.Settings = new AppSettings(new ServerSettings("http://silent/v1"));
        await _chat.SendAsync("three");
        Assert.That(_chat.MaxContextTokens, Is.Null);
    }

    [Test]
    public async Task ContextSize_TheReportedOneWinsOverTheEnteredOne()
    {
        var answer = new TaskCompletionSource<int?>();
        _chats.ContextSize = _ => answer.Task;
        _chats.Settings = new AppSettings(new ServerSettings("http://localhost/v1", ContextSize: 500));
        _chats.Llm.EnqueueText("a");

        await _chat.SendAsync("one");
        Assert.That(_chat.MaxContextTokens, Is.EqualTo(1000));

        answer.SetResult(8192);
        await UntilAsync(() => _chat.MaxContextTokens == 8192);

        // Another number doesn't make it another server.
        EnterContextSize(16_000);
        Assert.That(_chat.MaxContextTokens, Is.EqualTo(8192));
    }

    [Test]
    public async Task ContextSize_IsTheEnteredOneIfTheServerDoesNotSay()
    {
        _chats.Llm.EnqueueText("a");
        await _chat.SendAsync("one");
        Assert.That(_chat.MaxContextTokens, Is.Null);

        EnterContextSize(16_000);
        Assert.That(_chat.MaxContextTokens, Is.EqualTo(16_000));

        // Also before the first message after a restart.
        _chats.Reload();
        Assert.That((await _chats.OpenAsync(_chat.Id)).MaxContextTokens, Is.EqualTo(16_000));
    }

    [Test]
    public async Task ContextSize_TheLastAnswerCountsUntilTheNextOne()
    {
        var answers = new[] { 1, 2, 3, 4 }.Select(_ => new TaskCompletionSource<int?>()).ToArray();
        var asked = 0;
        _chats.ContextSize = _ => answers[Interlocked.Increment(ref asked) - 1].Task;
        _chats.Settings = new AppSettings(new ServerSettings("http://localhost/v1", ContextSize: 16_000));
        _chats.Llm.EnqueueText("a").EnqueueText("b").EnqueueText("c").EnqueueText("d");

        answers[0].SetResult(8192);
        await _chat.SendAsync("one");
        await UntilAsync(() => _chat.MaxContextTokens == 8192);

        await _chat.SendAsync("two");
        await _chat.SendAsync("three");
        Assert.That(_chat.MaxContextTokens, Is.EqualTo(8192));

        answers[2].SetResult(4096);
        await UntilAsync(() => _chat.MaxContextTokens == 4096);
        // The answer to the second message is late. Its continuation runs before this returns.
        answers[1].SetResult(2048);
        Assert.That(_chat.MaxContextTokens, Is.EqualTo(4096));

        // The server was restarted as one that doesn't say.
        await _chat.SendAsync("four");
        Assert.That(_chat.MaxContextTokens, Is.EqualTo(4096));
        answers[3].SetResult(null);
        await UntilAsync(() => _chat.MaxContextTokens == 16_000);
    }

    [Test]
    public async Task ContextSize_BelongsToTheServerOfTheRun()
    {
        ServerSettings first = new("http://first/v1", ContextSize: 2000), second = new("http://second/v1", ContextSize: 3000);
        var late = new TaskCompletionSource<int?>();
        _chats.ContextSize = server => server.Url == first.Url ? late.Task : Task.FromResult<int?>(null);
        _chats.Llm.EnqueueHanging().EnqueueText("b");

        _chats.Settings = new AppSettings(first);
        var sending = _chat.SendAsync("one");
        await UntilAsync(() => _chats.Llm.Requests.Count == 1);

        // A number that is entered during the run counts, but another server doesn't.
        EnterContextSize(2500);
        Assert.That(_chat.MaxContextTokens, Is.EqualTo(2500));
        _chats.Settings = new AppSettings(second);
        Assert.That(_chat.MaxContextTokens, Is.EqualTo(2000));

        _chat.Stop();
        await sending;
        Assert.That(_chat.MaxContextTokens, Is.EqualTo(3000));

        await _chat.SendAsync("two");
        late.SetResult(8192);
        Assert.That(_chat.MaxContextTokens, Is.EqualTo(3000));
        _chats.Settings = new AppSettings(first);
        Assert.That(_chat.MaxContextTokens, Is.EqualTo(2000));
    }

    private void EnterContextSize(int size) =>
        _chats.Settings = _chats.Settings with { Server = _chats.Settings.Server! with { ContextSize = size } };

    [Test]
    public async Task FailedSave_IsShownAndDoesNotStopTheTurn()
    {
        _store.WriteChatFailure = new IOException("The disk is full.");
        _chats.Llm.EnqueueText("hello").EnqueueText("again");

        await _chat.SendAsync("hi");

        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Completed));
        Assert.That(_chat.SaveError, Is.EqualTo("This chat couldn't be saved: The disk is full."));

        // This only saves the title, so the messages still aren't on disk.
        _chat.Rename("Name");
        Assert.That(_chat.SaveError, Is.Not.Null);

        _store.WriteChatFailure = null;
        await _chat.SendAsync("more");
        Assert.That(_chat.SaveError, Is.Null);
        _chats.Reload();
        Assert.That((await _chats.OpenAsync(_chat.Id)).Turns, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task EverythingCanBeReadAndRenamedWhileTheTurnRuns()
    {
        LlmStreamEvent[] events =
        [
            .. Enumerable.Range(0, 1000).SelectMany(_ =>
                new LlmStreamEvent[] { new LlmContentDelta("a"), new LlmReasoningDelta("b") }),
        ];
        _chats.Llm.Enqueue(new ScriptedReply(events));
        var raised = 0;
        _chat.Changed += () => Interlocked.Increment(ref raised);

        var sending = _chat.SendAsync("go");
        var last = "";
        while (!sending.IsCompleted)
        {
            foreach (var turn in _chat.Turns) Describe(turn);
            _ = (_chat.ContextTokens, _chats.Manager.Chats);
            _chat.Rename(last = raised.ToString());
        }
        await sending;

        Assert.Multiple(() =>
        {
            Assert.That(_chat.SaveError, Is.Null);
            Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Completed));
            Assert.That(_chat.Turns[0].Items, Has.Count.EqualTo(events.Length));
            Assert.That(raised, Is.GreaterThan(events.Length));
            Assert.That(_chats.Reload().Chats.Single().Title, Is.EqualTo(last));
        });
    }
}
