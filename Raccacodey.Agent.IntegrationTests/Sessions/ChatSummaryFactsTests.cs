using System.Text.Json;
using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Sessions;
using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.IntegrationTests.Sessions;

/// <summary>What the app adds to a summary of a chat, about what it knows itself.</summary>
public class ChatSummaryFactsTests
{
    private const string FactsStart = "[Added by the app:\n";

    private TestChats _chats = null!;
    private TemporaryFolder _work = null!;
    private LiveChat _chat = null!;
    private int _writes;

    [SetUp]
    public void SetUp()
    {
        _chats = DiskChats.Create();
        _work = new TemporaryFolder();
        _chats.Tools =
        [
            _chats.Tool, new WriteFileTool(), new StartProcessTool { WaitTime = TimeSpan.FromMilliseconds(50) },
        ];
        _chats.Reload();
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
    public async Task Facts_NameTheFoldersAndTheChangedFiles_WithoutThoseOfUndoneTurns()
    {
        Write("a.txt");
        await SendAsync("one");
        Write("b.txt", "a.txt");
        await SendAsync("two");
        Write("c.txt");
        await SendAsync("three");
        await _chat.UndoAsync(_chat.Turns[2], []);
        var first = Directory.CreateDirectory(Path.Combine(_work.Path, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(_work.Path, "second")).FullName;
        _chat.AddFolder(first);
        _chat.AddFolder(second);
        _chat.RemoveFolder(first);

        var facts = await SummarizeAsync();

        Assert.That(facts, Is.EqualTo(new[]
        {
            $"- You can write in: {Slashes(_work.Path)}, {Slashes(second)}",
            $"- Commands run in: {_chats.Shells.Resolve(null).Name}",
            // The last change of each first, and the newest at the end.
            "- Files changed so far: b.txt, a.txt",
        }));
    }

    [Test]
    public async Task WaitingNotes_AreNotTouched_AndAreSentOnce()
    {
        await SendAsync("one");
        await SendAsync("two");
        _chat.AddFolder(Directory.CreateDirectory(Path.Combine(_work.Path, "more")).FullName);

        await SummarizeAsync();

        var summary = _chats.Llm.Requests[^1];
        Assert.That(summary.Messages.Select(message => message.Content), Has.None.Contains("[Note:"));
        _chats.Llm.EnqueueText("ok").EnqueueText("ok");
        await _chat.SendAsync("next");
        // Joined to the summary, which is the only message before it.
        Assert.That(_chats.Llm.Requests[^1].Messages, Has.Count.EqualTo(2));
        Assert.That(_chats.Llm.Requests[^1].Messages[^1].Content,
            Does.StartWith(HistoryCut.SummaryHeading).And.Contains("]\n\n[Note: ").And.EndWith("]\n\nnext"));
        await _chat.SendAsync("more");
        Assert.That(_chats.Llm.Requests[^1].Messages[^1].Content, Is.EqualTo("more"));
    }

    [Test]
    public async Task Facts_NameTheShellThatTheModelWasToldAbout()
    {
        var shells = _chats.Shells.Installed;
        Assume.That(shells, Has.Count.GreaterThan(1), "Only one shell is installed.");
        await SendAsync("one");
        _chats.Settings = _chats.Settings with { Shell = shells[1].Kind };
        await SendAsync("two");

        var facts = await SummarizeAsync();

        Assert.That(facts[1], Is.EqualTo($"- Commands run in: {shells[1].Name}"));
    }

    [Test]
    public async Task Facts_NameTheProcessesThatAreRunning()
    {
        _chats.Settings = _chats.Settings with { Permissions = new PermissionSettings(AllowAllCommands: true) };
        // Goes on until it is stopped, because it gets no input.
        var wait = OperatingSystem.IsWindows() ? "findstr x" : "grep x";
        _chats.Llm.EnqueueToolCall("c1", "start_process", JsonSerializer.Serialize(new { name = "web", command = wait }));
        await SendAsync("one");
        await SendAsync("two");

        var facts = await SummarizeAsync();

        Assert.That(facts, Does.Contain("- Background processes that are running: web"));
        var web = _chats.Processes.Find("web")!;
        Assert.That(web.Status.State, Is.EqualTo(ProcessState.Running));
        await _chats.Processes.StopAsync(web);
        await SendAsync("three");
        Assert.That(await SummarizeAsync(), Has.None.StartsWith("- Background processes"));
    }

    /// <summary>Makes the model change these files with one call each, in one reply. Each gets another content,
    /// because writing the same again isn't a change.</summary>
    private void Write(params string[] names) => _chats.Llm.EnqueueToolCalls(
    [
        .. names.Select((name, i) => new LlmToolCallRequest(
            $"w{i}", "write_file", JsonSerializer.Serialize(new { path = name, content = $"{++_writes}" }))),
    ]);

    /// <summary>Sends a message, to which the model replies "ok".</summary>
    private async Task SendAsync(string message)
    {
        _chats.Llm.EnqueueText("ok");
        await _chat.SendAsync(message);
        Assert.That(_chat.Turns[^1].Status, Is.EqualTo(TurnStatus.Completed), _chat.Turns[^1].Error);
    }

    /// <summary>Summarizes with the button, and returns the lines that the app added.</summary>
    private async Task<string[]> SummarizeAsync()
    {
        _chats.Llm.EnqueueText("The summary");
        Assert.That(await _chat.SummarizeAsync(), Is.Null);

        var summary = _chats.Store.ReadChat(_chat.Id).Messages[1].Content;
        Assert.That(summary, Does.StartWith(HistoryCut.SummaryHeading));
        var start = summary.IndexOf(FactsStart, StringComparison.Ordinal) + FactsStart.Length;
        return summary[start..summary.IndexOf(']', start)].Split('\n');
    }

    private static string Slashes(string path) => path.Replace(Path.DirectorySeparatorChar, '/');
}
