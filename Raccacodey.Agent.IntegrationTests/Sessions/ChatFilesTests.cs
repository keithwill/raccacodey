using System.Text;
using System.Text.Json;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Tests.Sessions;
using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Sessions;

/// <summary>Files that the tools of a chat change, and what the chat keeps of it.</summary>
public class ChatFilesTests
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
    public async Task ChangesAreOnTheirCards_AlsoAfterARestart()
    {
        var old = _work.WriteFile("old.txt", "old");
        var created = Path.Combine(_work.Path, "new.txt");
        Script(
            files => WriteAsync(files, old, "changed"),
            files => WriteAsync(files, created, "new"),
            files => DeleteAsync(files, old));

        await _chat.SendAsync("hi");

        var changes = Changes(_chat);
        Assert.That(
            changes.Select(change => (Path.GetFileName(change!.Path), change.Copy is null, change.After is null, change.IsFinished)),
            Is.EqualTo(new[] { ("old.txt", false, false, true), ("new.txt", true, false, true), ("old.txt", false, true, true) }));

        _chats.Reload();
        Assert.That(Changes(await _chats.OpenAsync(_chat.Id)), Is.EqualTo(changes));
    }

    [Test]
    public async Task EveryChangeOfOneFileHasItsOwnCopy()
    {
        var path = _work.WriteFile("a.txt", "one");
        Script(files => WriteAsync(files, path, "two"), files => WriteAsync(files, path, "three"));

        await _chat.SendAsync("hi");

        Assert.That(File.ReadAllText(path), Is.EqualTo("three"));
        Assert.That(Changes(_chat).Select(ReadCopy), Is.EqualTo(new[] { "one", "two" }));
    }

    [Test]
    public async Task ChatWithoutAFolder_WritesInItsScratchFolderWithoutCopies()
    {
        _chat.RemoveFolder(_work.Path);
        var path = Path.Combine(_chat.ScratchFolder, "a.txt");
        Script(files => WriteAsync(files, path, "one"), files => WriteAsync(files, path, "two"));

        await _chat.SendAsync("hi");

        Assert.That(File.ReadAllText(path), Is.EqualTo("two"));
        Assert.That(Changes(_chat), Is.EqualTo(new FileChange?[] { null, null }));
        Assert.That(Directory.Exists(_chats.Paths.BackupsFolder(_chat.Id)), Is.False);
    }

    [Test]
    public async Task FoldersCountAsTheyAreAtThatMoment()
    {
        // Asked about the file before its folder is added, and after it is removed.
        _chat.Changed += () => (_chat.Question as WriteQuestion)?.Refuse();
        using var other = new TemporaryFolder();
        var path = Path.Combine(other.Path, "a.txt");
        Script(
            files => WriteAsync(files, path, "one"),
            files =>
            {
                _chat.AddFolder(other.Path);
                return WriteAsync(files, path, "two");
            },
            files =>
            {
                _chat.RemoveFolder(other.Path);
                return WriteAsync(files, path, "three");
            });

        await _chat.SendAsync("hi");

        Assert.That(Calls(_chat).Select(call => call.State),
            Is.EqualTo(new[] { ToolCallState.Failed, ToolCallState.Succeeded, ToolCallState.Failed }));
        Assert.That(File.ReadAllText(path), Is.EqualTo("two"));
    }

    [Test]
    public async Task WriteThatFails_LeavesNothingOnTheCard()
    {
        var path = _work.WriteFile("a.txt", "old");
        Script(files => WriteAsync(files, path, "new"));

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            await _chat.SendAsync("hi");

        Assert.That(Calls(_chat).Single().State, Is.EqualTo(ToolCallState.Failed));
        Assert.That(Changes(_chat), Is.EqualTo(new FileChange?[] { null }));
        Assert.That(Directory.GetFiles(_chats.Paths.BackupsFolder(_chat.Id)), Is.Empty);
        _chats.Reload();
        Assert.That(Changes(await _chats.OpenAsync(_chat.Id)), Is.EqualTo(new FileChange?[] { null }));
    }

    [Test]
    public async Task SecondChangeInOneCall_IsRefused()
    {
        var first = _work.WriteFile("a.txt", "one");
        var second = _work.WriteFile("b.txt", "one");
        Script(async files =>
        {
            await WriteAsync(files, first, "two");
            return await WriteAsync(files, second, "two");
        });

        await _chat.SendAsync("hi");

        Assert.That(Calls(_chat).Single().Result, Does.Contain("can't change files twice"));
        Assert.That(File.ReadAllText(second), Is.EqualTo("one"));
        Assert.That(ReadCopy(Changes(_chat).Single()), Is.EqualTo("one"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task AppThatEndedBetweenTheCopyAndTheWrite_LeavesAnUnfinishedChange(bool exists)
    {
        var path = Path.Combine(_work.Path, "a.txt");
        if (exists) _work.WriteFile("a.txt", "old");
        string? saved = null;
        _chat.Changed += () =>
        {
            if (Changes(_chat) is not [{ IsFinished: false }]) return;
            saved = File.ReadAllText(_chats.Paths.ChatFile(_chat.Id));
            Assert.That(File.Exists(path) ? File.ReadAllText(path) : null, Is.EqualTo(exists ? "old" : null));
        };
        Script(files => WriteAsync(files, path, "new"));
        await _chat.SendAsync("hi");
        Assert.That(saved, Is.Not.Null);

        File.WriteAllText(_chats.Paths.ChatFile(_chat.Id), saved);
        _chats.Reload();
        var loaded = await _chats.OpenAsync(_chat.Id);

        Assert.That(loaded.Turns[0].Error, Is.EqualTo(SavedTurn.InterruptedError));
        Assert.That(Calls(loaded).Single().State, Is.EqualTo(ToolCallState.Failed));
        var change = Changes(loaded).Single()!;
        Assert.That(change, Is.EqualTo(new FileChange(RealPath.Resolve(path).Path!, change.Copy, null, IsFinished: false, Number: 1)));
        Assert.That(change.Copy is null ? null : ReadCopy(change), Is.EqualTo(exists ? "old" : null));
    }

    [Test]
    public async Task StopDuringAWrite_LeavesAWholeFileAndAFinishedChange()
    {
        var path = _work.WriteFile("a.txt", "old");
        var arguments = JsonSerializer.SerializeToElement(new { path = "a.txt", content = "new" });
        _chats.Tool.Responder = token =>
            new WriteFileTool().ExecuteAsync(arguments, _chats.Tool.Invocations[^1].Context, token);
        _chats.Llm.EnqueueToolCall("c1", "read_file", "{}").EnqueueText("never asked for");
        // Raised between the copy and the write.
        _chat.Changed += () =>
        {
            if (_chat.Turns is [.., { Status: TurnStatus.Running }] && Changes(_chat) is [{ IsFinished: false }]) _chat.Stop();
        };

        await _chat.SendAsync("hi");

        Assert.That(_chat.Turns[^1].Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(File.ReadAllText(path), Is.EqualTo("new"));
        Assert.That(Changes(_chat).Single()!.IsFinished, Is.True);
        Assert.That(ReadCopy(Changes(_chat).Single()), Is.EqualTo("old"));
        Assert.That(_chats.Llm.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    [Repeat(10)]
    public async Task TwoChatsThatChangeOneFile_TakeTurns()
    {
        var path = _work.WriteFile("a.txt", "start");
        var other = _chats.Manager.Create();
        other.AddFolder(_work.Path);
        var opened = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        _chats.Tool.Responder = async token =>
        {
            var files = _chats.Tool.Invocations[^1].Context.Files;
            if (opened.Task.IsCompleted) return await WriteAsync(files, path, "second");

            using var target = (await files.OpenAsync(path, token)).Target!;
            opened.SetResult();
            await release.Task;
            Assert.That(await target.WriteAsync("first"u8.ToArray()), Is.Null);
            return ToolResult.Ok("ok");
        };
        var calls = _chats.Tool.Invocations.Count;
        _chats.For("one").EnqueueToolCall("c1", "read_file", "{}").EnqueueText("ok");
        _chats.For("two").EnqueueToolCall("c1", "read_file", "{}").EnqueueText("ok");

        var first = _chat.SendAsync("one");
        await opened.Task;
        var second = other.SendAsync("two");
        await UntilAsync(() => _chats.Tool.Invocations.Count == calls + 2);
        await Task.Delay(20);
        Assert.That(Changes(other), Is.EqualTo(new FileChange?[] { null }));
        Assert.That(File.ReadAllText(path), Is.EqualTo("start"));

        release.SetResult();
        await Task.WhenAll(first, second);

        Assert.That(File.ReadAllText(path), Is.EqualTo("second"));
        Assert.That(ReadCopy(Changes(_chat).Single()), Is.EqualTo("start"));
        Assert.That(ReadCopy(Changes(other).Single(), other), Is.EqualTo("first"));
    }

    [Test]
    public async Task DeletingAChat_DeletesItsCopiesAndNotTheFiles()
    {
        var path = _work.WriteFile("a.txt", "one");
        Script(files => WriteAsync(files, path, "two"));
        await _chat.SendAsync("hi");
        Assert.That(Directory.GetFiles(_chats.Paths.BackupsFolder(_chat.Id)), Has.Length.EqualTo(1));

        await _chats.Manager.DeleteAsync(_chat.Id);

        Assert.That(Directory.Exists(_chats.Paths.SessionFolder(_chat.Id)), Is.False);
        Assert.That(File.ReadAllText(path), Is.EqualTo("two"));
    }

    [Test]
    public async Task SavedChangeSaysWhenThereWasNoFile()
    {
        Script(files => WriteAsync(files, Path.Combine(_work.Path, "a.txt"), "new"), _ => Task.FromResult(ToolResult.Ok("ok")));
        await _chat.SendAsync("hi");

        using var file = JsonDocument.Parse(File.ReadAllText(_chats.Paths.ChatFile(_chat.Id)));
        var items = file.RootElement.GetProperty("turns")[0].GetProperty("items");
        Assert.That(items[0].GetProperty("change").GetProperty("copy").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(items[0].GetProperty("change").GetProperty("isFinished").GetBoolean(), Is.True);
        Assert.That(items[1].TryGetProperty("change", out _), Is.False);
    }

    [Test]
    public async Task OldText_IsWhatEachChangeFound_AlsoAfterARestart()
    {
        var path = Path.Combine(_work.Path, "a.txt");
        var binary = Path.Combine(_work.Path, "b.bin");
        File.WriteAllBytes(binary, [1, 0, 2]);
        Script(
            files => WriteAsync(files, path, "\uFEFFone\r\n"),
            files => WriteAsync(files, path, "two"),
            files => DeleteAsync(files, path),
            files => WriteAsync(files, binary, "text"));
        await _chat.SendAsync("hi");

        _chats.Reload();
        var loaded = await _chats.OpenAsync(_chat.Id);

        var texts = new List<string?>();
        foreach (var change in Changes(loaded)) texts.Add(await loaded.ReadOldTextAsync(change!));
        Assert.That(texts, Is.EqualTo(new[] { "", "one\r\n", "two", null }));
    }

    [Test]
    public async Task OldText_OfAMissingCopy_Throws()
    {
        var path = _work.WriteFile("a.txt", "one");
        Script(files => WriteAsync(files, path, "two"));
        await _chat.SendAsync("hi");
        var change = Changes(_chat).Single()!;
        File.Delete(Path.Combine(_chats.Paths.BackupsFolder(_chat.Id), change.Copy!));

        Assert.That(() => _chat.ReadOldTextAsync(change), Throws.InstanceOf<IOException>());
    }

    [Test]
    public void IsInScratchFolder_GoesByWhereThePathLeads()
    {
        Directory.CreateDirectory(_chat.ScratchFolder);
        using var link = new FolderLink(Path.Combine(_work.Path, "link"), _chat.ScratchFolder);

        Assert.That(_chat.IsInScratchFolder("a.txt"), Is.False);
        Assert.That(_chat.IsInScratchFolder("link/a.txt"), Is.True);
        Assert.That(_chat.IsInScratchFolder(Path.Combine(_chat.ScratchFolder, "a.txt")), Is.True);

        link.Dispose();
        _chat.RemoveFolder(_work.Path);
        Assert.That(_chat.IsInScratchFolder("a.txt"), Is.True);
        Assert.That(_chat.IsInScratchFolder("../a.txt"), Is.False);
    }

    [Test]
    public void ShownPath_IsRelativeInsideTheWorkingFolder()
    {
        var outside = Path.Combine(_chats.Paths.Root, "a.txt");

        Assert.That(_chat.GetShownPath(Path.Combine(_work.Path, "src", "a.txt")), Is.EqualTo("src/a.txt"));
        Assert.That(_chat.GetShownPath(outside), Is.EqualTo(outside.Replace(Path.DirectorySeparatorChar, '/')));
    }

    /// <summary>Makes the model call the tool once for each of these, in one reply.</summary>
    private void Script(params Func<IFileChanger, Task<ToolResult>>[] calls)
    {
        var next = 0;
        _chats.Tool.Responder = _ => calls[next++](_chats.Tool.Invocations[^1].Context.Files);
        _chats.Llm
            .EnqueueToolCalls([.. calls.Select((_, i) => new LlmToolCallRequest($"c{i}", "read_file", "{}"))])
            .EnqueueText("ok");
    }

    private static async Task<ToolResult> WriteAsync(IFileChanger files, string path, string content)
    {
        var opened = await files.OpenAsync(path, CancellationToken.None);
        if (!opened.Success) return ToolResult.Error(opened.Error);
        using var target = opened.Target;
        return await target.WriteAsync(Encoding.UTF8.GetBytes(content)) is { } error
            ? ToolResult.Error(error)
            : ToolResult.Ok("ok");
    }

    private static async Task<ToolResult> DeleteAsync(IFileChanger files, string path)
    {
        var opened = await files.OpenAsync(path, CancellationToken.None);
        if (!opened.Success) return ToolResult.Error(opened.Error);
        using var target = opened.Target;
        return await target.DeleteAsync() is { } error ? ToolResult.Error(error) : ToolResult.Ok("ok");
    }

    private static List<ToolCallItem> Calls(LiveChat chat) => [.. chat.Turns[^1].Items.OfType<ToolCallItem>()];

    private static List<FileChange?> Changes(LiveChat chat) => [.. Calls(chat).Select(call => call.Change)];

    private string ReadCopy(FileChange? change) => ReadCopy(change, _chat);

    private string ReadCopy(FileChange? change, LiveChat chat) =>
        File.ReadAllText(Path.Combine(_chats.Paths.BackupsFolder(chat.Id), change!.Copy!));
}
