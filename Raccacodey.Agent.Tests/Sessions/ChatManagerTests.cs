using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Tests.Chat;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.Tests.Sessions;

/// <summary>The chats of a <see cref="ChatManager"/>. The integration tests have those that need the files of a
/// chat: a chat read back from them, files it can't read, their shape, and deleting what is in a scratch
/// folder.</summary>
public class ChatManagerTests
{
    private MemoryChatStore _store = null!;
    private TestChats _chats = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new MemoryChatStore();
        _chats = new TestChats(_store);
    }

    [TearDown]
    public async Task TearDown() => await _chats.DisposeAsync();

    [Test]
    public async Task TurnThatWasRunningWhenTheAppEnded_IsInterrupted()
    {
        _chats.Tool.Responder = async token =>
        {
            if (_chats.Tool.Invocations.Count == 2) await Task.Delay(Timeout.Infinite, token);
            return ToolResult.Ok("found");
        };
        _chats.Llm.EnqueueToolCalls(new("c1", "read_file", "{}"), new("c2", "read_file", "{}")).EnqueueText("Done.");
        var chat = _chats.Manager.Create();
        _ = chat.SendAsync("search");
        await UntilAsync(() => _chats.Tool.Invocations.Count == 2);

        _chats.Reload();

        Assert.That(_chats.Manager.Chats.Single().IsRunning, Is.False);
        var loaded = await _chats.OpenAsync(chat.Id);
        Assert.Multiple(() =>
        {
            Assert.That(loaded.Turns[0].Status, Is.EqualTo(TurnStatus.Failed));
            Assert.That(loaded.Turns[0].Error, Is.EqualTo("Interrupted: the app closed before this finished."));
            Assert.That(Describe(loaded.Turns[0]), Is.EqualTo(new[] { "read_file Succeeded: found" }));
        });

        await loaded.ContinueAsync();

        Assert.That(Describe(_chats.Llm.Requests[1])[1..], Is.EqualTo(new[]
        {
            "User: search", "Assistant: ", "Tool: found", "Tool: Stopped by the user before this finished.",
        }));
        Assert.That(Describe(loaded.Turns[0])[^1], Is.EqualTo("text: Done."));
    }

    [Test]
    public async Task MessageIsSavedBeforeTheServerAnswers()
    {
        _chats.Llm.EnqueueHanging();
        var chat = _chats.Manager.Create();
        _ = chat.SendAsync("hi");
        await UntilAsync(() => _chats.Llm.Requests.Count == 1);

        _chats.Reload();

        Assert.That((await _chats.OpenAsync(chat.Id)).Turns.Single().UserMessage, Is.EqualTo("hi"));
    }

    [Test]
    public async Task Opening_LoadsAChatOnce()
    {
        var (first, _) = await SaveTwoAsync();
        var created = await _chats.OpenAsync(first);
        _chats.Reload();

        var opened = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => Task.Run(() => _chats.Manager.OpenAsync(first))));

        Assert.That(opened[0], Is.Not.Null.And.Not.SameAs(created));
        Assert.That(opened, Has.All.SameAs(opened[0]));
        Assert.That(await _chats.Manager.OpenAsync(Guid.NewGuid()), Is.Null);
    }

    [Test]
    public async Task List_IsNewestFirst()
    {
        var (first, second) = await SaveTwoAsync();
        Assert.That(_chats.Manager.Chats.Select(item => item.Id), Is.EqualTo(new[] { second, first }));
        Assert.That(_chats.Reload().Chats.Select(item => item.Id), Is.EqualTo(new[] { second, first }));

        _chats.Llm.EnqueueText("more");
        await (await _chats.OpenAsync(first)).SendAsync("more");
        // This doesn't make it the newest.
        (await _chats.OpenAsync(second)).Rename("Renamed");

        Assert.That(_chats.Manager.Chats.Select(item => item.Id), Is.EqualTo(new[] { first, second }));
        Assert.That(_chats.Reload().Chats.Select(item => item.Id), Is.EqualTo(new[] { first, second }));
    }

    [Test]
    public async Task TwoChatsRunAtOnce()
    {
        var release = new TaskCompletionSource();
        _chats.Tool.Responder = async token =>
        {
            await release.Task.WaitAsync(token);
            return ToolResult.Ok("found");
        };
        _chats.For("slow").EnqueueToolCall("c1", "read_file", "{}").EnqueueText("slow done");
        _chats.For("fast").EnqueueText("fast done");
        LiveChat slow = _chats.Manager.Create(), fast = _chats.Manager.Create();

        var running = slow.SendAsync("slow");
        await UntilAsync(() => _chats.Tool.Invocations.Count == 1);
        await fast.SendAsync("fast");

        Assert.That(Describe(fast.Turns[0]), Is.EqualTo(new[] { "text: fast done" }));
        Assert.That(_chats.Manager.Chats.Select(item => (item.Title, item.IsRunning)),
            Is.EqualTo(new[] { ("fast", false), ("slow", true) }));

        release.SetResult();
        await running;

        Assert.That(Describe(slow.Turns[0]), Is.EqualTo(new[] { "read_file Succeeded: found", "text: slow done" }));
        Assert.That(_chats.Manager.Chats.Select(item => (item.Title, item.IsRunning)),
            Is.EqualTo(new[] { ("slow", false), ("fast", false) }));
    }

    [Test]
    public async Task ManagerIsNotRaisedForEveryToken()
    {
        _chats.Llm.Enqueue(new ScriptedReply([.. Enumerable.Repeat(new LlmContentDelta("a"), 100)]));
        var raised = 0;
        _chats.Manager.Changed += () => Interlocked.Increment(ref raised);

        await _chats.Manager.Create().SendAsync("hi");

        Assert.That(raised, Is.EqualTo(2)); // Started and ended.
    }

    [Test]
    [Repeat(30)]
    public async Task DeletedRunningChat_DoesNotComeBack()
    {
        _chats.Llm.EnqueueToolCall("c1", "read_file", "{}")
            .EnqueueHanging([.. Enumerable.Repeat(new LlmContentDelta("a"), 50)]);
        var chat = _chats.Manager.Create();
        var running = chat.SendAsync("hi");
        // Deletes it at a different moment each time.
        var items = TestContext.CurrentContext.CurrentRepeatCount % 3;
        await UntilAsync(() => IsSaved(chat.Id) && chat.Turns[0].Items.Count >= items);

        var deletion = _chats.Manager.DeleteAsync(chat.Id);
        Assert.That(_chats.Manager.Chats, Is.Empty);
        Assert.That(await _chats.Manager.OpenAsync(chat.Id), Is.Null);
        await deletion;

        Assert.That(running.IsCompleted, Is.True);
        Assert.That(IsSaved(chat.Id), Is.False);

        chat.Rename("Still here?");
        await chat.SendAsync("hello?");
        await chat.ContinueAsync();
        Assert.That(IsSaved(chat.Id), Is.False);
        Assert.That(_chats.Manager.Chats, Is.Empty);
        Assert.That(_chats.Reload().Chats, Is.Empty);
    }

    [Test]
    public async Task ChatThatIsNotOpen_CanBeDeleted()
    {
        var (first, second) = await SaveTwoAsync();
        _chats.Reload();

        await Task.WhenAll(_chats.Manager.DeleteAsync(first), _chats.Manager.DeleteAsync(first));

        Assert.That(IsSaved(first), Is.False);
        Assert.That(_chats.Manager.Chats.Single().Id, Is.EqualTo(second));
    }

    [Test]
    public async Task StopAll_SavesPartialReplies()
    {
        LiveChat[] chats = [_chats.Manager.Create(), _chats.Manager.Create(), _chats.Manager.Create()];
        for (var i = 0; i < chats.Length; i++)
        {
            _chats.For($"chat {i}").EnqueueHanging(new LlmContentDelta($"Part {i}")).EnqueueText("ok");
            _ = chats[i].SendAsync($"chat {i}");
        }
        foreach (var chat in chats)
            await UntilAsync(() => Describe(chat.Turns[0]) is [var text] && text.Contains("Part"));

        await _chats.Manager.StopAllAsync();

        _chats.Reload();
        Assert.That(_chats.Manager.Chats, Has.Count.EqualTo(3));
        for (var i = 0; i < chats.Length; i++)
        {
            var loaded = await _chats.OpenAsync(chats[i].Id);
            Assert.That(loaded.Turns[0].Status, Is.EqualTo(TurnStatus.Stopped));
            Assert.That(Describe(loaded.Turns[0]), Is.EqualTo(new[] { $"text: Part {i}" }));

            await loaded.SendAsync("go on");
            Assert.That(Describe(_chats.For($"chat {i}").Requests[1])[1..],
                Is.EqualTo(new[] { $"User: chat {i}", $"Assistant: Part {i}", "User: go on" }));
        }
    }

    [Test]
    public void NewChatsFolderIsItsWorkingFolder()
    {
        if (!OperatingSystem.IsWindows()) Assert.Ignore("The folder's path is resolved as Windows spells it.");

        var chat = _chats.Manager.Create("C:\\Work\\");

        Assert.Multiple(() =>
        {
            Assert.That(chat.Folder, Is.EqualTo("C:\\Work"));
            // Until the first message, it isn't on the list or saved.
            Assert.That(_chats.Manager.Chats, Is.Empty);
            Assert.That(IsSaved(chat.Id), Is.False);
        });
    }

    [Test]
    public void NewChatWithoutFolderWorksInScratch()
    {
        Assert.That(_chats.Manager.Create().Folder, Is.Null);
    }

    private bool IsSaved(Guid id) => _store.SessionJson(id) is not null || _store.ChatJson(id) is not null;

    /// <summary>Two finished chats. The second is the newest.</summary>
    private async Task<(Guid First, Guid Second)> SaveTwoAsync()
    {
        _chats.Llm.EnqueueText("a").EnqueueText("b");
        LiveChat first = _chats.Manager.Create(), second = _chats.Manager.Create();
        await first.SendAsync("first");
        await second.SendAsync("second");
        return (first.Id, second.Id);
    }
}
