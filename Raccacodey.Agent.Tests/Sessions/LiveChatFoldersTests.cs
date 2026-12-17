using System.Text.Json;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Tests.Chat;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.Tests.Sessions;

/// <summary>The folders of a chat, and the notes that tell the model about them. <see cref="ChatFoldersTests"/> has
/// those of <see cref="ChatFolders"/> alone.</summary>
public class LiveChatFoldersTests
{
    // They don't need to exist.
    private static readonly string Game = Path.Combine(Path.GetTempPath(), "raccacodey-test", "game");
    private static readonly string Assets = Path.Combine(Path.GetTempPath(), "raccacodey-test", "assets");
    private static readonly string Docs = Path.Combine(Path.GetTempPath(), "raccacodey-test", "docs");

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
    public void BeforeTheFirstMessage_TheFirstFolderIsTheWorkingFolder()
    {
        _chat.AddFolder(Game);
        _chat.AddFolder(Assets);
        _chat.AddFolder(Docs);
        AssertFolders(_chat, Game, Assets, Docs);

        _chat.RemoveFolder(Game);
        AssertFolders(_chat, Assets, Docs);

        _chat.RemoveFolder(Docs);
        AssertFolders(_chat, Assets);

        _chat.RemoveFolder(Assets);
        AssertFolders(_chat, null);

        _chat.AddFolder(Docs);
        AssertFolders(_chat, Docs);
    }

    [Test]
    public void FolderTheChatHasOrDoesNotHave_ChangesNothing()
    {
        _chat.AddFolder(Game);
        _chat.AddFolder(Assets);
        var raised = 0;
        _chat.Changed += () => raised++;

        _chat.AddFolder(Game + Path.DirectorySeparatorChar);
        _chat.AddFolder(Path.Combine(Docs, "..", "assets"));
        _chat.AddFolder(_chat.ScratchFolder);
        if (OperatingSystem.IsWindows()) _chat.AddFolder(Assets.ToUpperInvariant());
        _chat.RemoveFolder(Docs);

        AssertFolders(_chat, Game, Assets);
        Assert.That(raised, Is.Zero);
        Assert.That(() => _chat.AddFolder(" "), Throws.ArgumentException);
    }

    [Test]
    public async Task AfterTheFirstMessage_TheWorkingFolderStays()
    {
        _chat.AddFolder(Game);
        _chat.AddFolder(Assets);
        _chats.Llm.EnqueueText("ok");
        await _chat.SendAsync("hi");

        Assert.That(() => _chat.RemoveFolder(Game), Throws.InvalidOperationException);
        _chat.AddFolder(Docs);
        _chat.RemoveFolder(Assets);

        AssertFolders(_chat, Game, Docs);
        _chats.Reload();
        AssertFolders(await _chats.OpenAsync(_chat.Id), Game, Docs);
    }

    [Test]
    public async Task ChatThatStartedWithoutAFolder_KeepsItsScratchFolder()
    {
        _chats.Llm.EnqueueText("ok").EnqueueToolCall("c1", "read_file", "{}").EnqueueText("ok");
        await _chat.SendAsync("hi");

        _chat.AddFolder(Game);
        AssertFolders(_chat, null, Game);

        _chats.Reload();
        var loaded = await _chats.OpenAsync(_chat.Id);
        AssertFolders(loaded, null, Game);
        await loaded.SendAsync("more");
        Assert.That(_chats.Tool.Invocations.Single().Context.WorkingFolder, Is.EqualTo(_chat.ScratchFolder));

        loaded.RemoveFolder(Game);
        AssertFolders(loaded, null);
    }

    [Test]
    public async Task FoldersAddedBeforeTheFirstMessage_AreInThePromptAndNotInANote()
    {
        _chats.Llm.EnqueueText("ok");
        _chat.AddFolder(Game);
        _chat.AddFolder(Docs);
        _chat.AddFolder(Assets);
        _chat.RemoveFolder(Docs);

        await _chat.SendAsync("hi");

        var messages = _chats.Llm.Requests[0].Messages;
        Assert.Multiple(() =>
        {
            Assert.That(messages[0].Content, Does.Contain($"Working folder: {Shown(Game)}\n\n"
                + $"You can also write in:\n- {Shown(Assets)}\n\nPut temporary files in: {Shown(_chat.ScratchFolder)}"));
            Assert.That(messages[1].Content, Is.EqualTo("hi"));
        });
    }

    [Test]
    public async Task Notes_AreSentOnceWithTheNextMessage()
    {
        _chats.Llm.EnqueueText("a").EnqueueText("b").EnqueueText("c");
        await _chat.SendAsync("one");
        _chat.AddFolder(Game);
        _chat.RemoveFolder(Game);

        await _chat.SendAsync("two");
        await _chat.SendAsync("three");

        Assert.Multiple(() =>
        {
            Assert.That(Describe(_chats.Llm.Requests[2])[1..], Is.EqualTo(new[]
            {
                "User: one", "Assistant: a", $"User: {Added(Game)}\n{Removed(Game)}\n\ntwo", "Assistant: b", "User: three",
            }));
            Assert.That(_chats.Llm.Requests[2].Messages[0], Is.EqualTo(_chats.Llm.Requests[0].Messages[0]));
            Assert.That(_chat.Turns.Select(turn => turn.UserMessage), Is.EqualTo(new[] { "one", "two", "three" }));
            Assert.That(_chat.Title, Is.EqualTo("one"));
            Assert.That(SavedNotes(), Is.Null);
        });
    }

    [Test]
    public async Task Notes_SurviveARestartAndAreNotSentAgainAfterOne()
    {
        _chats.Llm.EnqueueText("a").EnqueueText("b").EnqueueText("c");
        await _chat.SendAsync("one");
        _chat.AddFolder(Game);
        Assert.That(SavedNotes(), Has.Length.EqualTo(1));

        _chats.Reload();
        await (await _chats.OpenAsync(_chat.Id)).SendAsync("two");
        _chats.Reload();
        var loaded = await _chats.OpenAsync(_chat.Id);
        await loaded.SendAsync("three");

        Assert.That(Describe(_chats.Llm.Requests[2])[1..], Is.EqualTo(new[]
        {
            "User: one", "Assistant: a", $"User: {Added(Game)}\n\ntwo", "Assistant: b", "User: three",
        }));
        Assert.That(loaded.Turns.Select(turn => turn.UserMessage), Is.EqualTo(new[] { "one", "two", "three" }));
        Assert.That(loaded.Title, Is.EqualTo("one"));
    }

    [Test]
    public async Task FolderAddedWhileATurnRuns_IsInTheNoteOfTheNextMessage()
    {
        _chats.Llm.EnqueueHanging(new LlmContentDelta("a")).EnqueueText("b");
        var sending = _chat.SendAsync("one");
        // At once, when the system prompt may not have been written yet.
        _chat.AddFolder(Game);
        await UntilAsync(() => Describe(_chat.Turns[0]).Length == 1);
        _chat.AddFolder(Assets);
        _chat.Stop();
        await sending;
        Assert.That(SavedNotes(), Has.Length.EqualTo(2));

        await _chat.SendAsync("two");

        var messages = _chats.Llm.Requests[1].Messages;
        Assert.That(messages[0].Content, Does.Not.Contain("You can also write in:"));
        Assert.That(messages[^1].Content, Is.EqualTo($"{Added(Game)}\n{Added(Assets)}\n\ntwo"));
    }

    [Test]
    public async Task TryingAgain_LeavesTheNotesForTheNextMessage()
    {
        _chats.Llm.EnqueueFailing(new HttpRequestException("gone")).EnqueueText("a").EnqueueText("b");
        await _chat.SendAsync("one");
        _chat.AddFolder(Game);

        await _chat.ContinueAsync();
        Assert.That(Describe(_chats.Llm.Requests[1])[1..], Is.EqualTo(new[] { "User: one" }));
        Assert.That(SavedNotes(), Has.Length.EqualTo(1));

        await _chat.SendAsync("two");
        Assert.That(Describe(_chats.Llm.Requests[2])[^1], Is.EqualTo($"User: {Added(Game)}\n\ntwo"));
    }

    [Test]
    public async Task SentNotes_AreKeptUntilTheMessageIsSaved()
    {
        _chats.Llm.EnqueueText("a").EnqueueText("b").EnqueueText("c");
        await _chat.SendAsync("one");
        _chat.AddFolder(Game);
        _store.WriteChatFailure = new IOException("The disk is full.");
        await _chat.SendAsync("two");

        // This saves only session.json.
        _chat.Rename("Name");
        Assert.That(SavedNotes(), Has.Length.EqualTo(1));

        _store.WriteChatFailure = null;
        await _chat.SendAsync("three");
        Assert.That(SavedNotes(), Is.Null);
        Assert.That(Describe(_chats.Llm.Requests[2])[^1], Is.EqualTo("User: three"));
    }

    [Test]
    public async Task SessionFileFromBeforeThereWereSeveralFolders_OpensAsItWas()
    {
        _chats.Llm.EnqueueText("a").EnqueueText("b");
        _chat.AddFolder(Game);
        await _chat.SendAsync("one");
        _store.WriteSession(ChatStore.DeserializeSession($$"""
            {
              "schemaVersion": 1,
              "id": "{{_chat.Id}}",
              "title": "one",
              "created": "2026-12-10T09:00:00+00:00",
              "updated": "2026-12-10T09:01:00+00:00",
              "folder": {{JsonSerializer.Serialize(Game)}}
            }
            """));

        _chats.Reload();
        var loaded = await _chats.OpenAsync(_chat.Id);
        AssertFolders(loaded, Game);
        await loaded.SendAsync("two");

        Assert.That(Describe(_chats.Llm.Requests[1])[^1], Is.EqualTo(
            $"User: [Note: Commands now run in {_chats.Shells.Installed[0].Name}.]\n\ntwo"));
    }

    private static void AssertFolders(LiveChat chat, string? folder, params string[] added)
    {
        Assert.That(chat.Folder, Is.EqualTo(folder));
        Assert.That(chat.AddedFolders, Is.EqualTo(added));
    }

    private string[]? SavedNotes() => _chats.Store.ReadSession(_chat.Id).Notes?.ToArray();

    private static string Added(string folder) =>
        $"[Note: The user added the folder {Shown(folder)}. You can write there too.]";

    private static string Removed(string folder) =>
        $"[Note: The user removed the folder {Shown(folder)}. Writing there now needs the user's permission.]";

    private static string Shown(string folder) => folder.Replace(Path.DirectorySeparatorChar, '/');
}
