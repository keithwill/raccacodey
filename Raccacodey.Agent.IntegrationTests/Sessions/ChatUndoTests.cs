using System.Text;
using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Tests.Sessions;
using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Sessions;

/// <summary>Turns that are undone.</summary>
public class ChatUndoTests
{
    private TestChats _chats = null!;
    private TemporaryFolder _work = null!;
    private LiveChat _chat = null!;

    [SetUp]
    public void SetUp()
    {
        _chats = DiskChats.Create();
        _work = new TemporaryFolder();
        _chat = _chats.Manager.Create();
        _chat.AddFolder(_work.Path);
    }

    [TearDown]
    public async Task TearDown()
    {
        await _chats.DisposeAsync();
        _work.Dispose();
    }

    [Test]
    public async Task FilesAsTheTurnLeftThem_ArePutBack()
    {
        var before = new byte[100_000];
        new Random(1).NextBytes(before);
        File.WriteAllBytes(PathOf("changed.bin"), before);
        _work.WriteFile("deleted.txt", "old");
        await SendAsync(Write("changed.bin", "new"), Delete("deleted.txt"), Write("sub/created.txt", "new"));
        Assert.That(_chat.Turns[0].CanUndo, Is.True);
        Assert.That(_chat.Turns[0].ChangedFiles,
            Is.EqualTo(new[] { Real("changed.bin"), Real("deleted.txt"), Real("sub/created.txt") }));

        var result = await UndoAsync(0);

        AssertUndone(result);
        Assert.That(result.PutBack, Is.EqualTo(_chat.Turns[0].ChangedFiles));
        Assert.That(File.ReadAllBytes(PathOf("changed.bin")), Is.EqualTo(before));
        Assert.That(Read("deleted.txt"), Is.EqualTo("old"));
        Assert.That(Read("sub/created.txt"), Is.Null);
        Assert.That(Directory.Exists(PathOf("sub")), Is.True);
        Assert.That(_chat.Turns[0].IsUndone, Is.True);
        Assert.That(_chat.Turns[0].CanUndo, Is.False);
        Assert.That(_chat.IsRunning, Is.False);
    }

    [Test]
    public async Task LongerAndShorterFiles_ArePutBackWhole()
    {
        _work.WriteFile("a.txt", "a long text");
        _work.WriteFile("b.txt", "b");
        await SendAsync(Write("a.txt", "a"), Write("b.txt", "a longer text"));

        AssertUndone(await UndoAsync(0));

        Assert.That(Read("a.txt"), Is.EqualTo("a long text"));
        Assert.That(Read("b.txt"), Is.EqualTo("b"));
    }

    [Test]
    public async Task FilesAsTheyWereBeforeTheTurn_AreLeftAlone()
    {
        _work.WriteFile("changed.txt", "old");
        await SendAsync(Write("changed.txt", "new"), Write("created.txt", "new"));
        _work.WriteFile("changed.txt", "old");
        File.Delete(PathOf("created.txt"));

        // Writing to it would fail.
        using (new FileStream(PathOf("changed.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = await UndoAsync(0);
            AssertUndone(result);
            Assert.That(result.PutBack, Is.Empty);
        }
        Assert.That(Read("created.txt"), Is.Null);
    }

    [TestCase("edited", false)]
    [TestCase("edited", true)]
    [TestCase("created", true)]
    [TestCase("deleted", false)]
    [TestCase("removed", false)]
    public async Task FileChangedAfterTheTurn_IsOnlyReplacedWhenAllowed(string kind, bool isLarger)
    {
        var after = kind == "removed" ? null : isLarger ? "the user's longer text" : "u";
        var before = kind == "created" ? null : "old";
        if (before is not null) _work.WriteFile("a.txt", before);
        _work.WriteFile("other.txt", "old");
        await SendAsync(Write("other.txt", "new"), kind == "deleted" ? Delete("a.txt") : Write("a.txt", "new"));
        if (after is null) File.Delete(PathOf("a.txt"));
        else _work.WriteFile("a.txt", after);

        var asked = await UndoAsync(0);

        Assert.That(asked.IsUndone, Is.False);
        Assert.That(asked.ChangedSince, Is.EqualTo(new[] { Real("a.txt") }));
        Assert.That(asked.PutBack, Is.Empty);
        Assert.That(Read("a.txt"), Is.EqualTo(after));
        Assert.That(Read("other.txt"), Is.EqualTo("new"));
        Assert.That(_chat.Turns[0].CanUndo, Is.True);
        Assert.That(SavedNotes(), Is.Null);

        AssertUndone(await UndoAsync(0, [.. asked.ChangedSince]));
        Assert.That(Read("a.txt"), Is.EqualTo(before));
        Assert.That(Read("other.txt"), Is.EqualTo("old"));
    }

    [Test]
    public async Task AllowingOneFile_DoesNotAllowAnother()
    {
        _work.WriteFile("a.txt", "old");
        _work.WriteFile("b.txt", "old");
        await SendAsync(Write("a.txt", "new"), Write("b.txt", "new"));
        _work.WriteFile("a.txt", "user");
        _work.WriteFile("b.txt", "user");

        var result = await UndoAsync(0, Real("a.txt"));

        Assert.That(result.ChangedSince, Is.EqualTo(new[] { Real("b.txt") }));
        Assert.That(Read("a.txt"), Is.EqualTo("user"));
        Assert.That(Read("b.txt"), Is.EqualTo("user"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task FileChangedTwice_GoesBackToBeforeTheFirstChange(bool exists)
    {
        if (exists) _work.WriteFile("a.txt", "one");
        await SendAsync(Write("a.txt", "two"), Write("a.txt", "three"));
        Assert.That(_chat.Turns[0].ChangedFiles, Has.Count.EqualTo(1));

        AssertUndone(await UndoAsync(0));

        Assert.That(Read("a.txt"), Is.EqualTo(exists ? "one" : null));
    }

    [Test]
    public async Task FileCreatedAndDeletedInOneTurn_IsLeftAlone()
    {
        await SendAsync(Write("a.txt", "new"), Delete("a.txt"));

        AssertUndone(await UndoAsync(0));

        Assert.That(Read("a.txt"), Is.Null);
    }

    [Test]
    public async Task FileTheUserEditedDuringTheTurn_IsAskedAbout()
    {
        _work.WriteFile("a.txt", "one");
        await SendAsync(
            Write("a.txt", "two"),
            files =>
            {
                _work.WriteFile("a.txt", "two, and the user's text");
                return Write("a.txt", "three, and the user's text")(files);
            });

        var result = await UndoAsync(0);

        // It is as the turn left it, but the user's text would be lost.
        Assert.That(result.ChangedSince, Is.EqualTo(new[] { Real("a.txt") }));
        Assert.That(Read("a.txt"), Is.EqualTo("three, and the user's text"));
        AssertUndone(await UndoAsync(0, Real("a.txt")));
        Assert.That(Read("a.txt"), Is.EqualTo("one"));
    }

    [Test]
    public async Task DeletedFileWhoseFolderIsGone_ComesBackWithIt()
    {
        _work.WriteFile("sub/dir/a.txt", "old");
        await SendAsync(Delete("sub/dir/a.txt"));
        Directory.Delete(PathOf("sub"), recursive: true);

        AssertUndone(await UndoAsync(0));

        Assert.That(Read("sub/dir/a.txt"), Is.EqualTo("old"));
    }

    [Test]
    public async Task NewestTurnAndThenTheOneBefore_NeedNoQuestion()
    {
        _work.WriteFile("a.txt", "one");
        await SendAsync(Write("a.txt", "two"));
        await SendAsync(Write("a.txt", "three"));

        AssertUndone(await UndoAsync(1));
        Assert.That(Read("a.txt"), Is.EqualTo("two"));
        AssertUndone(await UndoAsync(0));
        Assert.That(Read("a.txt"), Is.EqualTo("one"));
    }

    [Test]
    public async Task OnlyTheOlderOfTwoTurnsOnOneFile_IsAskedAbout()
    {
        _work.WriteFile("a.txt", "one");
        await SendAsync(Write("a.txt", "two"));
        await SendAsync(Write("a.txt", "three"));

        Assert.That((await UndoAsync(0)).ChangedSince, Is.EqualTo(new[] { Real("a.txt") }));
        Assert.That(Read("a.txt"), Is.EqualTo("three"));

        AssertUndone(await UndoAsync(0, Real("a.txt")));
        Assert.That(Read("a.txt"), Is.EqualTo("one"));
        Assert.That(_chat.Turns[1].CanUndo, Is.True);
        Assert.That((await UndoAsync(1)).ChangedSince, Is.EqualTo(new[] { Real("a.txt") }));
    }

    // With Read, it can be looked at but not changed. With None, it can't even be looked at.
    [TestCase(FileShare.Read)]
    [TestCase(FileShare.None)]
    [Platform("Win")]
    public async Task FileThatIsOpenElsewhere_FailsUntilItIsTriedAgain(FileShare share)
    {
        _work.WriteFile("a.txt", "old");
        _work.WriteFile("b.txt", "old");
        await SendAsync(Write("a.txt", "new"), Write("created.txt", "new"), Write("b.txt", "new"));

        using (new FileStream(PathOf("a.txt"), FileMode.Open, FileAccess.Read, share))
        using (new FileStream(PathOf("created.txt"), FileMode.Open, FileAccess.Read, share))
        {
            var result = await UndoAsync(0);
            Assert.That(result.IsUndone, Is.False);
            Assert.That(result.Failures.Select(failure => failure.Path), Is.EqualTo(new[] { Real("a.txt"), Real("created.txt") }));
            Assert.That(result.PutBack, Is.EqualTo(new[] { Real("b.txt") }));
        }
        Assert.That(Read("a.txt"), Is.EqualTo("new"));
        Assert.That(Read("created.txt"), Is.EqualTo("new"));
        Assert.That(Read("b.txt"), Is.EqualTo("old"));
        Assert.That(_chat.Turns[0].IsUndone, Is.False);
        Assert.That(SavedNotes()!.Single(), Does.Contain("b.txt").And.Not.Contain("a.txt"));

        var again = await UndoAsync(0);
        AssertUndone(again);
        Assert.That(again.PutBack, Is.EqualTo(new[] { Real("a.txt"), Real("created.txt") }));
        Assert.That(Read("a.txt"), Is.EqualTo("old"));
        Assert.That(Read("created.txt"), Is.Null);
    }

    [Test]
    public async Task ReadOnlyFile_FailsAndStaysAsItIs()
    {
        _work.WriteFile("a.txt", "old");
        await SendAsync(Write("a.txt", "new"));
        File.SetAttributes(PathOf("a.txt"), FileAttributes.ReadOnly);
        try
        {
            Assert.That((await UndoAsync(0)).Failures, Has.Count.EqualTo(1));
            Assert.That(Read("a.txt"), Is.EqualTo("new"));
        }
        finally
        {
            File.SetAttributes(PathOf("a.txt"), FileAttributes.Normal);
        }
    }

    [Test]
    public async Task MissingCopy_IsAFailureAndTheOthersArePutBack()
    {
        _work.WriteFile("a.txt", "old");
        _work.WriteFile("b.txt", "old");
        await SendAsync(Write("a.txt", "new"), Write("b.txt", "new"));
        File.Delete(Path.Combine(_chats.Paths.BackupsFolder(_chat.Id), Calls(0)[0].Change!.Copy!));

        // Allowing it doesn't help, and mustn't empty or delete the file.
        var result = await UndoAsync(0, Real("a.txt"));

        Assert.That(result.IsUndone, Is.False);
        Assert.That(result.Failures, Is.EqualTo(new[] { new UndoFailure(Real("a.txt"), "The copy of the file is missing.") }));
        Assert.That(Read("a.txt"), Is.EqualTo("new"));
        Assert.That(Read("b.txt"), Is.EqualTo("old"));
        Assert.That(_chat.Turns[0].CanUndo, Is.True);
    }

    [TestCase("new")]
    [TestCase("ne")]
    [TestCase(null)]
    public async Task ChangeThatDidNotFinish_IsAskedAbout(string? now)
    {
        _work.WriteFile("a.txt", "old");
        await SendAsync(Write("a.txt", "new"));
        Interrupt(Calls(0)[0]);
        if (now is null) File.Delete(PathOf("a.txt"));
        else _work.WriteFile("a.txt", now);

        Assert.That((await UndoAsync(0)).ChangedSince, Is.EqualTo(new[] { Real("a.txt") }));
        Assert.That(Read("a.txt"), Is.EqualTo(now));

        AssertUndone(await UndoAsync(0, Real("a.txt")));
        Assert.That(Read("a.txt"), Is.EqualTo("old"));
    }

    [Test]
    public async Task ChangeThatDidNotHappen_NeedsNoQuestion()
    {
        _work.WriteFile("a.txt", "old");
        await SendAsync(Write("a.txt", "new"));
        Interrupt(Calls(0)[0]);
        _work.WriteFile("a.txt", "old");

        AssertUndone(await UndoAsync(0));
        Assert.That(Read("a.txt"), Is.EqualTo("old"));
    }

    [Test]
    public async Task PathThatNowLeadsThroughALink_IsAFailure()
    {
        using var elsewhere = new TemporaryFolder();
        _work.WriteFile("sub/a.txt", "old");
        await SendAsync(Write("sub/a.txt", "new"), Write("sub/created.txt", "new"));
        var paths = _chat.Turns[0].ChangedFiles.ToArray();
        Directory.Delete(PathOf("sub"), recursive: true);
        elsewhere.WriteFile("a.txt", "new");
        elsewhere.WriteFile("created.txt", "new");
        using var link = new FolderLink(PathOf("sub"), elsewhere.Path);

        var result = await UndoAsync(0, paths);

        Assert.That(result.Failures.Select(failure => failure.Path), Is.EqualTo(paths));
        Assert.That(result.Failures[0].Error, Does.Contain("leads somewhere else"));
        Assert.That(File.ReadAllText(Path.Combine(elsewhere.Path, "a.txt")), Is.EqualTo("new"));
        Assert.That(File.Exists(Path.Combine(elsewhere.Path, "created.txt")), Is.True);
    }

    [Test]
    public async Task FolderInTheFilesPlace_IsAFailure()
    {
        _work.WriteFile("a.txt", "old");
        await SendAsync(Write("a.txt", "new"));
        File.Delete(PathOf("a.txt"));
        _work.WriteFile("a.txt/b.txt", "user");

        var result = await UndoAsync(0, Real("a.txt"));

        Assert.That(result.Failures.Single().Error, Does.Contain("a folder in its place"));
        Assert.That(Read("a.txt/b.txt"), Is.EqualTo("user"));
    }

    [Test]
    [Platform("Win")]
    public async Task DriveThatIsNotThere_IsNotTakenForADeletedFile()
    {
        var letter = "QRSTUVWXYZ".First(letter => !Directory.Exists($@"{letter}:\"));
        await SendAsync(Write("a.txt", "new"));
        Calls(0)[0].Change = Calls(0)[0].Change! with { Path = $@"{letter}:\a.txt" };

        var result = await UndoAsync(0);

        Assert.That(result.IsUndone, Is.False);
        Assert.That(result.Failures, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task FolderThatWasRemovedFromTheChat_CanStillBeUndone()
    {
        using var other = new TemporaryFolder();
        var path = Path.Combine(other.Path, "a.txt");
        _chat.AddFolder(other.Path);
        await SendAsync(Write(path, "new"));
        _chat.RemoveFolder(other.Path);

        AssertUndone(await UndoAsync(0));

        Assert.That(File.Exists(path), Is.False);
    }

    [Test]
    public async Task RunningChat_CannotBeUndone()
    {
        _work.WriteFile("a.txt", "old");
        await SendAsync(Write("a.txt", "new"));
        _chats.Llm.EnqueueHanging(new LlmContentDelta("a"));
        var sending = _chat.SendAsync("more");

        var result = await UndoAsync(0);

        Assert.That(result, Is.SameAs(UndoResult.NotTried));
        Assert.That(Read("a.txt"), Is.EqualTo("new"));
        _chat.Stop();
        await sending;
        AssertUndone(await UndoAsync(0));
    }

    [Test]
    public async Task TurnWithoutChanges_CannotBeUndone()
    {
        _chats.Llm.EnqueueText("ok");
        await _chat.SendAsync("hi");

        Assert.That(_chat.Turns[0].CanUndo, Is.False);
        Assert.That(await UndoAsync(0), Is.SameAs(UndoResult.NotTried));
    }

    [Test]
    public async Task FailedTurn_CannotBeContinuedOnceItIsUndone()
    {
        _chats.Tool.Responder = _ => Write("a.txt", "new")(_chats.Tool.Invocations[^1].Context.Files);
        _chats.Llm.EnqueueToolCall("c1", "read_file", "{}").EnqueueFailing(new HttpRequestException("gone"));
        await _chat.SendAsync("hi");
        Assert.That(_chat.CanContinue, Is.True);

        AssertUndone(await UndoAsync(0));

        Assert.That(_chat.CanContinue, Is.False);
        await _chat.ContinueAsync();
        Assert.That(_chats.Llm.Requests, Has.Count.EqualTo(2));
        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Failed));
    }

    [Test]
    public async Task UndoneTurn_StaysSoAfterARestartAndTheModelIsToldOnce()
    {
        _work.WriteFile("a.txt", "old");
        await SendAsync(Write("a.txt", "new"), Write("sub/b.txt", "new"));
        Assert.That(File.ReadAllText(_chats.Paths.ChatFile(_chat.Id)), Does.Not.Contain("isUndone"));
        AssertUndone(await UndoAsync(0));

        _chats.Reload();
        _chat = await _chats.OpenAsync(_chat.Id);
        Assert.That(_chat.Turns[0].IsUndone, Is.True);
        _work.WriteFile("a.txt", "new");
        Assert.That(await UndoAsync(0), Is.SameAs(UndoResult.NotTried));
        Assert.That(Read("a.txt"), Is.EqualTo("new"));

        _chats.Llm.EnqueueText("ok").EnqueueText("ok");
        await _chat.SendAsync("two");
        await _chat.SendAsync("three");
        Assert.That(Describe(_chats.Llm.Requests[^1]).Where(message => message.StartsWith("User: ")), Is.EqualTo(new[]
        {
            "User: hi",
            "User: [Note: The user undid your changes to these files: a.txt, sub/b.txt. "
                + "Read them again before you use or change them.]\n\ntwo",
            "User: three",
        }));
    }

    [Test]
    public async Task TurnFromBeforeARestart_CanBeUndone()
    {
        _work.WriteFile("a.txt", "old");
        await SendAsync(Write("a.txt", "new"));
        _chats.Reload();
        _chat = await _chats.OpenAsync(_chat.Id);

        AssertUndone(await UndoAsync(0));

        Assert.That(Read("a.txt"), Is.EqualTo("old"));
    }

    [Test]
    [Repeat(10)]
    public async Task UndoThatWaitsForAnotherChat_CountsAsARunAndCanBeStopped()
    {
        _work.WriteFile("a.txt", "old");
        await SendAsync(Write("a.txt", "new"));
        var other = _chats.Manager.Create();
        other.AddFolder(_work.Path);
        var opened = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        _chats.Tool.Responder = async token =>
        {
            using var target = (await _chats.Tool.Invocations[^1].Context.Files.OpenAsync(PathOf("b.txt"), token)).Target!;
            opened.SetResult();
            await release.Task;
            return ToolResult.Ok("ok");
        };
        _chats.For("other").EnqueueToolCall("c1", "read_file", "{}").EnqueueText("ok");
        var running = other.SendAsync("other");
        await opened.Task;

        var undoing = UndoAsync(0);
        Assert.That(_chat.IsRunning, Is.True);
        await _chat.SendAsync("ignored");
        Assert.That(_chat.Turns, Has.Count.EqualTo(1));
        _chat.Stop();
        Assert.That(await undoing, Is.SameAs(UndoResult.NotTried));
        Assert.That(Read("a.txt"), Is.EqualTo("new"));
        Assert.That(_chat.IsRunning, Is.False);

        undoing = UndoAsync(0);
        release.SetResult();
        AssertUndone(await undoing);
        Assert.That(Read("a.txt"), Is.EqualTo("old"));
        await running;
    }

    [Test]
    [Repeat(10)]
    public async Task DeletingTheChat_WaitsForTheUndo()
    {
        foreach (var name in new[] { "a.txt", "b.txt", "c.txt" }) _work.WriteFile(name, "old");
        await SendAsync(Write("a.txt", "new"), Write("b.txt", "new"), Write("c.txt", "new"));

        var undoing = UndoAsync(0);
        await _chats.Manager.DeleteAsync(_chat.Id);

        Assert.That(undoing.IsCompleted, Is.True);
        // All or nothing, whichever came first.
        var expected = (await undoing).IsUndone ? "old" : "new";
        Assert.That(new[] { Read("a.txt"), Read("b.txt"), Read("c.txt") }, Is.All.EqualTo(expected));
        Assert.That(Directory.Exists(_chats.Paths.SessionFolder(_chat.Id)), Is.False);
    }

    [Test]
    public async Task ChangesOfTheChatAndItsSubagent_AreUndoneTogether()
    {
        foreach (var name in new[] { "a.txt", "b.txt", "c.txt" }) _work.WriteFile(name, "old");
        await SendAsync(Write("a.txt", "new"), Delete("b.txt"), Write("created.txt", "new"), Write("c.txt", "new"));
        GiveToSubagent(1, 2);
        Assert.That(_chat.Turns[0].ChangedFiles,
            Is.EqualTo(new[] { Real("a.txt"), Real("b.txt"), Real("created.txt"), Real("c.txt") }));

        var result = await UndoAsync(0);

        AssertUndone(result);
        Assert.That(result.PutBack, Is.EqualTo(_chat.Turns[0].ChangedFiles));
        Assert.That(new[] { Read("a.txt"), Read("b.txt"), Read("c.txt") }, Is.All.EqualTo("old"));
        Assert.That(Read("created.txt"), Is.Null);
        Assert.That(SavedNotes()!.Single(), Does.Contain(": a.txt, b.txt, created.txt, c.txt."));
    }

    [Test]
    public async Task TurnWithOnlyChangesOfASubagent_CanBeUndoneAfterARestart()
    {
        _work.WriteFile("a.txt", "one");
        await SendAsync(Write("a.txt", "two"), Write("a.txt", "three"));
        GiveToSubagent(0, 1);
        _chats.Store.WriteChat(_chat.Id, _chats.Store.ReadChat(_chat.Id) with { Turns = [SavedTurn.From(_chat.Turns[0])] });
        _chats.Reload();
        _chat = await _chats.OpenAsync(_chat.Id);
        Assert.That(Calls(0).Select(call => call.Change), Is.All.Null);
        Assert.That(_chat.Turns[0].CanUndo, Is.True);

        AssertUndone(await UndoAsync(0));

        Assert.That(Read("a.txt"), Is.EqualTo("one"));
        _chats.Reload();
        _chat = await _chats.OpenAsync(_chat.Id);
        Assert.That(_chat.Turns[0].IsUndone, Is.True);
        Assert.That(_chat.Turns[0].CanUndo, Is.False);
    }

    // Which of the three changes the subagent made.
    [TestCase(0, true)]
    [TestCase(1, true)]
    [TestCase(2, true)]
    [TestCase(0, false)]
    [TestCase(1, false)]
    [TestCase(2, false)]
    public async Task FileChangedByTheChatAndItsSubagent_GoesBackToBeforeTheFirstChange(int ofSubagent, bool exists)
    {
        if (exists) _work.WriteFile("a.txt", "one");
        await SendAsync(Write("a.txt", "two"), Write("a.txt", "three"), Write("a.txt", "four"));
        GiveToSubagent(ofSubagent);
        Assert.That(_chat.Turns[0].ChangedFiles, Is.EqualTo(new[] { Real("a.txt") }));

        AssertUndone(await UndoAsync(0));

        Assert.That(Read("a.txt"), Is.EqualTo(exists ? "one" : null));
    }

    [Test]
    public async Task FileOfASubagentChangedAfterTheTurn_IsOnlyReplacedWhenAllowed()
    {
        _work.WriteFile("a.txt", "old");
        _work.WriteFile("b.txt", "old");
        await SendAsync(Write("a.txt", "new"), Write("b.txt", "new"));
        GiveToSubagent(1);
        _work.WriteFile("b.txt", "user");

        var asked = await UndoAsync(0);

        Assert.That(asked.IsUndone, Is.False);
        Assert.That(asked.ChangedSince, Is.EqualTo(new[] { Real("b.txt") }));
        Assert.That(Read("a.txt"), Is.EqualTo("new"));
        Assert.That(Read("b.txt"), Is.EqualTo("user"));

        AssertUndone(await UndoAsync(0, Real("b.txt")));
        Assert.That(Read("a.txt"), Is.EqualTo("old"));
        Assert.That(Read("b.txt"), Is.EqualTo("old"));
    }

    [Test]
    public async Task FileTheUserEditedBetweenTheChatAndItsSubagent_IsAskedAbout()
    {
        _work.WriteFile("a.txt", "one");
        await SendAsync(
            Write("a.txt", "two"),
            files =>
            {
                _work.WriteFile("a.txt", "user");
                return Write("a.txt", "three")(files);
            });
        GiveToSubagent(1);

        Assert.That((await UndoAsync(0)).ChangedSince, Is.EqualTo(new[] { Real("a.txt") }));
        Assert.That(Read("a.txt"), Is.EqualTo("three"));
    }

    private static void AssertUndone(UndoResult result)
    {
        Assert.That(result.Failures, Is.Empty);
        Assert.That(result.ChangedSince, Is.Empty);
        Assert.That(result.IsUndone, Is.True);
    }

    private Task<UndoResult> UndoAsync(int turn, params string[] replace) => _chat.UndoAsync(_chat.Turns[turn], replace);

    /// <summary>Sends a message, and makes the model call the tool once for each of these.</summary>
    private Task SendAsync(params Func<IFileChanger, Task<ToolResult>>[] calls)
    {
        var next = 0;
        _chats.Tool.Responder = _ => calls[next++](_chats.Tool.Invocations[^1].Context.Files);
        _chats.Llm
            .EnqueueToolCalls([.. calls.Select((_, i) => new LlmToolCallRequest($"c{i}", "read_file", "{}"))])
            .EnqueueText("ok");
        return _chat.SendAsync("hi");
    }

    private Func<IFileChanger, Task<ToolResult>> Write(string path, string content) =>
        files => ChangeAsync(files, path, target => target.WriteAsync(Encoding.UTF8.GetBytes(content)));

    private Func<IFileChanger, Task<ToolResult>> Delete(string path) =>
        files => ChangeAsync(files, path, target => target.DeleteAsync());

    private async Task<ToolResult> ChangeAsync(IFileChanger files, string path, Func<FileTarget, Task<string?>> change)
    {
        using var target = (await files.OpenAsync(PathOf(path), CancellationToken.None)).Target!;
        return await change(target) is { } error ? ToolResult.Error(error) : ToolResult.Ok("ok");
    }

    /// <summary>Makes a change look as if the app had ended before it was finished.</summary>
    private static void Interrupt(ToolCallItem call) =>
        call.Change = call.Change! with { After = null, IsFinished = false };

    /// <summary>Makes it look as if a subagent had made the changes of these calls of the first turn. It is
    /// on the card of the first of them.</summary>
    private void GiveToSubagent(params int[] calls)
    {
        var subagent = new ChatTurn("task");
        var cards = Calls(0);
        foreach (var i in calls)
        {
            var call = new ToolCallItem($"s{i}", "write_file", "{}") { Change = cards[i].Change };
            call.Finish(isError: false, "ok");
            subagent.AddItem(call);
            cards[i].Change = null;
        }
        subagent.Complete(TurnCompletionReason.AssistantReply);
        cards[calls[0]].Subagent = subagent;
    }

    private List<ToolCallItem> Calls(int turn) => [.. _chat.Turns[turn].Items.OfType<ToolCallItem>()];

    private string PathOf(string path) => Path.GetFullPath(path, _work.Path);

    private string Real(string path) => RealPath.Resolve(PathOf(path)).Path!;

    /// <summary>Null if there is no file.</summary>
    private string? Read(string path) => File.Exists(PathOf(path)) ? File.ReadAllText(PathOf(path)) : null;

    private string[]? SavedNotes() => _chats.Store.ReadSession(_chat.Id).Notes?.ToArray();
}
