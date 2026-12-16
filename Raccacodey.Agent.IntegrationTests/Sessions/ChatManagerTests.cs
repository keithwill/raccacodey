using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Chat;
using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.IntegrationTests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Sessions;

public class ChatManagerTests
{
    private TestChats _chats = null!;

    [SetUp]
    public void SetUp() => _chats = new TestChats();

    [TearDown]
    public async Task TearDown() => await _chats.DisposeAsync();

    [Test]
    public async Task Chat_SurvivesASaveAndLoad()
    {
        _chats.Llm.Enqueue(new ScriptedReply(
            [new LlmReasoningDelta("a <hm> \U0001F99D"), LlmReasoningClose.Instance, new LlmContentDelta("Let me look.")],
            [new("c1", "read_file", """{"path":"x"}"""), new("c2", "nothing", "{not json")]));
        _chats.Llm.EnqueueText("Found it.");
        _chats.Llm.EnqueueFailing(new HttpRequestException("gone"), new LlmReasoningDelta("so"));
        var chat = _chats.Manager.Create();
        var folder = Directory.CreateDirectory(Path.Combine(_chats.Paths.Root, "project")).FullName;
        chat.AddFolder(folder);
        chat.Rename("Looking");
        await chat.SendAsync("where?");
        await chat.SendAsync("and?");

        _chats.Reload();

        Assert.That(_chats.Manager.Chats.Single().Id, Is.EqualTo(chat.Id));
        var loaded = await _chats.OpenAsync(chat.Id);
        Assert.Multiple(() =>
        {
            Assert.That(loaded, Is.Not.SameAs(chat));
            Assert.That(loaded.Title, Is.EqualTo("Looking"));
            Assert.That(loaded.Folder, Is.EqualTo(folder));
            Assert.That(loaded.HasStarted, Is.True);
            Assert.That(loaded.IsRunning, Is.False);
            Assert.That(loaded.ContextTokens, Is.EqualTo(chat.ContextTokens).And.GreaterThan(0));
            Assert.That(loaded.Turns.Select(turn => turn.UserMessage), Is.EqualTo(new[] { "where?", "and?" }));
            Assert.That(loaded.Turns.Select(turn => turn.Status),
                Is.EqualTo(new[] { TurnStatus.Completed, TurnStatus.Failed }));
            Assert.That(loaded.Turns[1].Error, Is.EqualTo("gone"));
            Assert.That(Describe(loaded.Turns[0]), Is.EqualTo(new[]
            {
                "reasoning: a <hm> \U0001F99D", "text: Let me look.", "read_file Succeeded: read_file ok",
                "nothing Failed: Unknown tool 'nothing'.", "text: Found it.",
            }));
            Assert.That(Describe(loaded.Turns[1]), Is.EqualTo(new[] { "reasoning: so" }));
            Assert.That(loaded.Turns[0].Items.OfType<ToolCallItem>().Select(call => (call.CallId, call.ArgumentsJson)),
                Is.EqualTo(new[] { ("c1", """{"path":"x"}"""), ("c2", "{not json") }));
        });
    }

    [Test]
    public async Task LoadedChat_GoesOnWithTheSameHistory()
    {
        _chats.Llm.EnqueueToolCall("c1", "read_file", """{"path":"x"}""").EnqueueText("Found it.").EnqueueText("Sure.");
        var folder = Directory.CreateDirectory(Path.Combine(_chats.Paths.Root, "project")).FullName;
        File.WriteAllText(Path.Combine(folder, "AGENTS.md"), "Be brief.");
        var chat = _chats.Manager.Create();
        chat.AddFolder(folder);
        await chat.SendAsync("where?");
        // The system prompt stays as it was when the chat started.
        File.WriteAllText(Path.Combine(folder, "AGENTS.md"), "Be verbose.");
        _chats.Reload();

        var loaded = await _chats.OpenAsync(chat.Id);
        await loaded.SendAsync("thanks");

        RecordedRequest before = _chats.Llm.Requests[1], after = _chats.Llm.Requests[2];
        Assert.Multiple(() =>
        {
            Assert.That(after.Messages[0].Content, Does.EndWith("Be brief."));
            Assert.That(Describe(after), Is.EqualTo(Describe(before).Concat(["Assistant: Found it.", "User: thanks"])));
            Assert.That(after.Messages[2].ToolCalls, Is.EqualTo(before.Messages[2].ToolCalls));
            Assert.That(after.Messages[3].ToolCallId, Is.EqualTo("c1"));
            Assert.That(loaded.Turns, Has.Count.EqualTo(2));
        });
    }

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

    [TestCase("session.json", "{ \"schemaVersion\": ")]
    [TestCase("session.json", "null")]
    [TestCase("session.json", "{}")]
    [TestCase("session.json", "another version")]
    [TestCase("session.json", null)]
    [TestCase("chat.json", null)]
    public async Task UnreadableSession_IsLeftOutAndLeftOnDisk(string file, string? content)
    {
        var (bad, good) = await SaveTwoAsync();
        var path = Path.Combine(_chats.Paths.SessionFolder(bad), file);
        if (content == "another version")
            content = File.ReadAllText(path).Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2");
        if (content is null) File.Delete(path);
        else File.WriteAllText(path, content);
        Directory.CreateDirectory(Path.Combine(_chats.Paths.SessionsFolder, "something else"));

        _chats.Reload();

        Assert.That(_chats.Manager.Chats.Select(item => item.Id), Is.EqualTo(new[] { good }));
        Assert.That(await _chats.Manager.OpenAsync(bad), Is.Null);
        Assert.That(Directory.EnumerateFiles(_chats.Paths.SessionFolder(bad)), Is.Not.Empty);
        if (content is not null) Assert.That(File.ReadAllText(path), Is.EqualTo(content));
    }

    [TestCase("not json")]
    [TestCase("{}")]
    [TestCase("""{ "schemaVersion": 1, "messages": [], "turns": [] }""")]
    [TestCase("""{ "schemaVersion": 1, "messages": [null], "turns": [] }""")]
    [TestCase("""{ "schemaVersion": 1, "messages": [{ "role": "system", "content": "" }], "turns": [{ "userMessage": "", "status": "completed", "items": [{ "kind": "new" }] }] }""")]
    [TestCase("""{ "schemaVersion": 1, "messages": [{ "role": "system", "content": "" }], "turns": [{ "userMessage": "", "status": "completed", "items": [{ }] }] }""")]
    public async Task ChatWithUnreadableMessages_LeavesTheListWhenOpened(string content)
    {
        var (bad, good) = await SaveTwoAsync();
        File.WriteAllText(_chats.Paths.ChatFile(bad), content);
        _chats.Reload();
        var raised = 0;
        _chats.Manager.Changed += () => Interlocked.Increment(ref raised);

        Assert.That(await _chats.Manager.OpenAsync(bad), Is.Null);

        Assert.That(_chats.Manager.Chats.Select(item => item.Id), Is.EqualTo(new[] { good }));
        Assert.That(raised, Is.EqualTo(1));
        Assert.That(File.ReadAllText(_chats.Paths.ChatFile(bad)), Is.EqualTo(content));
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
        var folder = _chats.Paths.SessionFolder(chat.Id);
        // Deletes it at a different moment each time.
        var items = TestContext.CurrentContext.CurrentRepeatCount % 3;
        await UntilAsync(() => Directory.Exists(folder) && chat.Turns[0].Items.Count >= items);

        var deletion = _chats.Manager.DeleteAsync(chat.Id);
        Assert.That(_chats.Manager.Chats, Is.Empty);
        Assert.That(await _chats.Manager.OpenAsync(chat.Id), Is.Null);
        await deletion;

        Assert.That(running.IsCompleted, Is.True);
        Assert.That(Directory.Exists(folder), Is.False);

        chat.Rename("Still here?");
        await chat.SendAsync("hello?");
        await chat.ContinueAsync();
        Assert.That(Directory.Exists(folder), Is.False);
        Assert.That(_chats.Manager.Chats, Is.Empty);
        Assert.That(_chats.Reload().Chats, Is.Empty);
    }

    [Test]
    public async Task ChatThatIsNotOpen_CanBeDeleted()
    {
        var (first, second) = await SaveTwoAsync();
        _chats.Reload();

        await Task.WhenAll(_chats.Manager.DeleteAsync(first), _chats.Manager.DeleteAsync(first));

        Assert.That(Directory.Exists(_chats.Paths.SessionFolder(first)), Is.False);
        Assert.That(_chats.Manager.Chats.Single().Id, Is.EqualTo(second));
    }

    [Test]
    [Platform("Win", Reason = "Other systems can remove a file that is open.")]
    public async Task ChatReturnsToTheList_WhenItsFolderCannotBeRemoved()
    {
        var (first, second) = await SaveTwoAsync();
        var chat = await _chats.OpenAsync(first);
        var inUse = Path.Combine(_chats.Paths.ScratchFolder(first), "open.txt");
        await using (new FileStream(inUse, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            Assert.That(async () => await _chats.Manager.DeleteAsync(first), Throws.InstanceOf<IOException>());
        }

        Assert.That(_chats.Manager.Chats.Select(item => item.Id), Is.EqualTo(new[] { second, first }));
        Assert.That(await _chats.Manager.OpenAsync(first), Is.SameAs(chat));
        _chats.Llm.EnqueueText("still here");
        await chat.SendAsync("hello?");
        Assert.That(chat.Turns[1].Status, Is.EqualTo(TurnStatus.Completed));
        Assert.That(chat.SaveError, Is.Null);

        await _chats.Manager.DeleteAsync(first);
        Assert.That(Directory.Exists(_chats.Paths.SessionFolder(first)), Is.False);
    }

    [Test]
    public async Task DeletingAChat_RemovesLinksButNotWhatTheyLeadTo()
    {
        var (first, _) = await SaveTwoAsync();
        var scratch = _chats.Paths.ScratchFolder(first);
        using var elsewhere = new TemporaryFolder();
        var kept = elsewhere.WriteFile("sub/a.txt", "a");
        File.SetAttributes(kept, FileAttributes.ReadOnly);
        var nested = Directory.CreateDirectory(Path.Combine(scratch, "game", "node_modules")).FullName;
        using var link = new FolderLink(Path.Combine(scratch, "link"), elsewhere.Path);
        using var inner = new FolderLink(Path.Combine(nested, "package"), elsewhere.Path);
        using var broken = new FolderLink(Path.Combine(scratch, "broken"), Path.Combine(elsewhere.Path, "gone"));
        if (OperatingSystem.IsWindows()) File.SetAttributes(inner.Path, FileAttributes.ReadOnly);

        try
        {
            await _chats.Manager.DeleteAsync(first);

            Assert.That(Directory.Exists(_chats.Paths.SessionFolder(first)), Is.False);
            Assert.That(File.ReadAllText(kept), Is.EqualTo("a"));
            Assert.That(File.GetAttributes(kept).HasFlag(FileAttributes.ReadOnly), Is.True);
        }
        finally
        {
            File.SetAttributes(kept, FileAttributes.Normal);
        }
    }

    [Test]
    public async Task DeletingAChat_RemovesReadOnlyFilesAndFolders()
    {
        var (first, _) = await SaveTwoAsync();
        var folder = Directory.CreateDirectory(Path.Combine(_chats.Paths.ScratchFolder(first), "sub"));
        var file = Path.Combine(folder.FullName, "a.txt");
        File.WriteAllText(file, "a");
        File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Hidden);
        folder.Attributes |= FileAttributes.ReadOnly;

        await _chats.Manager.DeleteAsync(first);

        Assert.That(Directory.Exists(_chats.Paths.SessionFolder(first)), Is.False);
    }

    [Test]
    public async Task DeletingAChat_RemovesAGitRepository()
    {
        var (first, _) = await SaveTwoAsync();
        var repository = Directory.CreateDirectory(Path.Combine(_chats.Paths.ScratchFolder(first), "repo")).FullName;
        File.WriteAllText(Path.Combine(repository, "a.txt"), "a");
        RunGit(repository, "init");
        RunGit(repository, "add", "a.txt");
        var objects = Directory.GetFiles(Path.Combine(repository, ".git", "objects"), "*", SearchOption.AllDirectories);
        Assert.That(objects.Select(File.GetAttributes), Has.Some.Matches<FileAttributes>(
            attributes => attributes.HasFlag(FileAttributes.ReadOnly)));

        await _chats.Manager.DeleteAsync(first);

        Assert.That(Directory.Exists(_chats.Paths.SessionFolder(first)), Is.False);
    }

    [Test]
    public async Task ScratchFiles_AreFoundWithoutOpeningTheChat()
    {
        _chats.Llm.EnqueueText("ok");
        var chat = _chats.Manager.Create();
        Assert.That(_chats.Manager.HasScratchFiles(chat.Id), Is.False, "Before the first message");
        await chat.SendAsync("hi");
        _chats.Reload();

        var folder = Directory.CreateDirectory(Path.Combine(chat.ScratchFolder, "game", "src")).FullName;
        var elsewhere = Directory.CreateDirectory(Path.Combine(_chats.Paths.Root, "project")).FullName;
        File.WriteAllText(Path.Combine(elsewhere, "a.txt"), "a");
        using var link = new FolderLink(Path.Combine(chat.ScratchFolder, "link"), elsewhere);
        Assert.That(_chats.Manager.HasScratchFiles(chat.Id), Is.False, "Only folders and a link");

        Directory.CreateDirectory(Path.Combine(chat.ScratchFolder, "output"));
        File.WriteAllText(Path.Combine(chat.ScratchFolder, "output", "command-1.txt"), "a");
        Assert.That(_chats.Manager.HasScratchFiles(chat.Id), Is.False, "Only the output of a command");

        var file = Path.Combine(folder, "a.txt");
        File.WriteAllText(file, "a");
        File.SetAttributes(file, FileAttributes.Hidden);
        Assert.That(_chats.Manager.HasScratchFiles(chat.Id), Is.True);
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
    public async Task StopAll_DoesNotWaitForeverForAToolThatWillNotStop()
    {
        using var release = new ManualResetEventSlim();
        _chats.Tool.Responder = _ =>
        {
            release.Wait();
            return Task.FromResult(ToolResult.Ok("late"));
        };
        _chats.Llm.EnqueueToolCall("c1", "read_file", "{}");
        _chats.Reload(stopTimeout: TimeSpan.FromMilliseconds(100));
        var running = _chats.Manager.Create().SendAsync("hi");
        await UntilAsync(() => _chats.Tool.Invocations.Count == 1);

        await _chats.Manager.StopAllAsync();

        Assert.That(running.IsCompleted, Is.False);
        release.Set();
        await running;
    }

    [Test]
    public async Task FilesHaveTheDocumentedShape()
    {
        _chats.Llm.EnqueueToolCall("c1", "nothing", "{}").EnqueueText("ok");
        var chat = _chats.Manager.Create();
        await chat.SendAsync("hi");
        chat.Rename("Name");

        using var sessionFile = JsonDocument.Parse(File.ReadAllText(_chats.Paths.SessionFile(chat.Id)));
        using var chatFile = JsonDocument.Parse(File.ReadAllText(_chats.Paths.ChatFile(chat.Id)));
        JsonElement session = sessionFile.RootElement, saved = chatFile.RootElement;
        var turn = saved.GetProperty("turns")[0];
        Assert.Multiple(() =>
        {
            Assert.That(session.GetProperty("schemaVersion").GetInt32(), Is.EqualTo(1));
            Assert.That(session.GetProperty("id").GetGuid(), Is.EqualTo(chat.Id));
            Assert.That(session.GetProperty("title").GetString(), Is.EqualTo("Name"));
            Assert.That(session.GetProperty("customTitle").GetString(), Is.EqualTo("Name"));
            Assert.That(session.GetProperty("created").GetDateTimeOffset(),
                Is.LessThan(session.GetProperty("updated").GetDateTimeOffset()));
            Assert.That(session.TryGetProperty("folder", out _), Is.False);
            Assert.That(session.TryGetProperty("addedFolders", out _), Is.False);
            Assert.That(session.TryGetProperty("notes", out _), Is.False);
            Assert.That(session.TryGetProperty("processes", out _), Is.False);
            Assert.That(session.GetProperty("shell").ValueKind, Is.EqualTo(JsonValueKind.String));
            Assert.That(saved.GetProperty("schemaVersion").GetInt32(), Is.EqualTo(1));
            Assert.That(saved.GetProperty("messages")[0].GetProperty("role").GetString(), Is.EqualTo("system"));
            Assert.That(turn.GetProperty("status").GetString(), Is.EqualTo("completed"));
            Assert.That(turn.GetProperty("items")[0].GetProperty("kind").GetString(), Is.EqualTo("tool"));
            Assert.That(turn.GetProperty("items")[0].GetProperty("state").GetString(), Is.EqualTo("failed"));
        });
    }

    [Test]
    public async Task TheAppsOwnServicesWorkTogether()
    {
        using var handler = new StubServer();
        var clients = new ServerClientFactory(handler);
        var settings = new SettingsStore(_chats.Paths);
        var manager = new ChatManager(
            _chats.Store, settings, clients, new ServerProbe(clients), new ToolSet([new ReadFileTool()]),
            new ShellResolver(), new ProcessManager(_chats.Paths));
        settings.Update(_ => new AppSettings(new ServerSettings("http://localhost:8080/v1")));
        var chat = manager.Create();

        await chat.SendAsync("hi");
        await UntilAsync(() => chat.MaxContextTokens == 4096);

        Assert.That(Describe(chat.Turns[0]), Is.EqualTo(new[] { "text: hello" }));
    }

    /// <summary>Answers requests that come at the same time, which <c>FakeHttpMessageHandler</c>
    /// can't record.</summary>
    private sealed class StubServer : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent(request.RequestUri!.AbsolutePath == "/props"
                    ? """{ "default_generation_settings": { "n_ctx": 4096 } }"""
                    : "data: {\"choices\":[{\"delta\":{\"content\":\"hello\"}}]}\n\ndata: [DONE]\n\n"),
            });
    }

    /// <summary>Two finished chats. The second is the newest.</summary>
    [Test]
    public void NewChatsFolderIsItsWorkingFolder()
    {
        if (!OperatingSystem.IsWindows()) Assert.Ignore("The folder's path is resolved as Windows spells it.");

        var chat = _chats.Manager.Create("C:\\Work\\");

        Assert.Multiple(() =>
        {
            Assert.That(chat.Folder, Is.EqualTo("C:\\Work"));
            // Until the first message, it isn't on the list or on disk.
            Assert.That(_chats.Manager.Chats, Is.Empty);
            Assert.That(Directory.Exists(_chats.Paths.SessionsFolder), Is.False);
        });
    }

    [Test]
    public void NewChatWithoutFolderWorksInScratch()
    {
        Assert.That(_chats.Manager.Create().Folder, Is.Null);
    }

    private async Task<(Guid First, Guid Second)> SaveTwoAsync()
    {
        _chats.Llm.EnqueueText("a").EnqueueText("b");
        LiveChat first = _chats.Manager.Create(), second = _chats.Manager.Create();
        await first.SendAsync("first");
        await second.SendAsync("second");
        return (first.Id, second.Id);
    }

    private static void RunGit(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = folder,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        try
        {
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.That(process.ExitCode, Is.Zero, error);
        }
        catch (Win32Exception)
        {
            Assert.Ignore("Git isn't installed.");
        }
    }
}
