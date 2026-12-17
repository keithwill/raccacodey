using System.Text.Json.Nodes;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Tests.Sessions;
using Raccacodey.Agent.IntegrationTests.Storage;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Sessions;

/// <summary>How the model is told which shell its commands run in, and the user's own system
/// prompt.</summary>
public class ChatShellTests
{
    private TemporaryFolder _programs = null!;
    private TestChats _chats = null!;
    private LiveChat _chat = null!;

    // Two that are there on every system. No command is run.
    private Shell _pwsh = null!;
    private Shell _other = null!;

    [SetUp]
    public void SetUp()
    {
        _programs = new TemporaryFolder();
        _programs.WriteFile(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh", "");
        _chats = DiskChats.Create();
        _chats.Shells = new ShellResolver(new InterpreterResolver(_programs.Path));
        _pwsh = _chats.Shells.Resolve(ShellKind.Pwsh);
        _other = _chats.Shells.Resolve(OperatingSystem.IsWindows() ? ShellKind.WindowsPowerShell : ShellKind.Sh);
        _chats.Reload();
        Choose(_pwsh);
        _chat = _chats.Manager.Create();
    }

    [TearDown]
    public async Task TearDown()
    {
        await _chats.DisposeAsync();
        _programs.Dispose();
    }

    [Test]
    public async Task NewChat_HasTheShellInThePromptAndNotInANote()
    {
        _chats.Llm.EnqueueText("a").EnqueueText("b");

        await _chat.SendAsync("one");
        await _chat.SendAsync("two");

        Assert.That(_chats.Llm.Requests[0].Messages[0].Content, Does.Contain("\n\nCommands run in: PowerShell 7"));
        Assert.That(Describe(_chats.Llm.Requests[1])[1..], Is.EqualTo(new[] { "User: one", "Assistant: a", "User: two" }));
    }

    [Test]
    public async Task ChangedShell_IsInANoteOnce()
    {
        _chats.Llm.EnqueueText("a").EnqueueText("b").EnqueueText("c");
        await _chat.SendAsync("one");

        // Only the shell at the time of the message counts.
        Choose(_other);
        Choose(_pwsh);
        Choose(_other);
        await _chat.SendAsync("two");
        await _chat.SendAsync("three");

        Assert.Multiple(() =>
        {
            Assert.That(Describe(_chats.Llm.Requests[2])[1..], Is.EqualTo(new[]
            {
                "User: one", "Assistant: a", $"User: {Note(_other)}\n\ntwo", "Assistant: b", "User: three",
            }));
            Assert.That(_chats.Llm.Requests[2].Messages[0], Is.EqualTo(_chats.Llm.Requests[0].Messages[0]));
            Assert.That(_chat.Turns.Select(turn => turn.UserMessage), Is.EqualTo(new[] { "one", "two", "three" }));
            Assert.That(_chat.Title, Is.EqualTo("one"));
        });
    }

    [Test]
    public async Task AfterARestart_OnlyAnotherShellIsInANote()
    {
        _chats.Llm.EnqueueText("a").EnqueueText("b").EnqueueText("c");
        await _chat.SendAsync("one");

        _chats.Reload();
        await (await _chats.OpenAsync(_chat.Id)).SendAsync("two");
        // The chosen shell is gone, so the automatic one is used.
        _chats.Shells = new ShellResolver(new InterpreterResolver(path: ""));
        _chats.Reload();
        await (await _chats.OpenAsync(_chat.Id)).SendAsync("three");

        Assert.That(Describe(_chats.Llm.Requests[2])[1..], Is.EqualTo(new[]
        {
            "User: one", "Assistant: a", "User: two", "Assistant: b",
            $"User: {Note(_chats.Shells.Installed[0])}\n\nthree",
        }));
    }

    [Test]
    public async Task ChatFromBeforeThereWereCommands_GetsTheNoteOnce()
    {
        _chats.Llm.EnqueueText("a").EnqueueText("b").EnqueueText("c");
        await _chat.SendAsync("one");
        var file = _chats.Paths.SessionFile(_chat.Id);
        var session = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        Assert.That(session.Remove("shell"), Is.True);
        File.WriteAllText(file, session.ToJsonString());

        _chats.Reload();
        await (await _chats.OpenAsync(_chat.Id)).SendAsync("two");
        _chats.Reload();
        var loaded = await _chats.OpenAsync(_chat.Id);
        await loaded.SendAsync("three");

        Assert.That(Describe(_chats.Llm.Requests[2])[1..], Is.EqualTo(new[]
        {
            "User: one", "Assistant: a", $"User: {Note(_pwsh)}\n\ntwo", "Assistant: b", "User: three",
        }));
        Assert.That(loaded.Turns.Select(turn => turn.UserMessage), Is.EqualTo(new[] { "one", "two", "three" }));
        Assert.That(loaded.Title, Is.EqualTo("one"));
    }

    [Test]
    public async Task EditedPrompt_IsOnlyUsedByNewChats()
    {
        _chats.Llm.EnqueueText("a").EnqueueText("b").EnqueueText("c");
        await _chat.SendAsync("one");

        _chats.Settings = _chats.Settings with { SystemPrompt = "You write games." };
        await _chat.SendAsync("two");
        await _chats.Manager.Create().SendAsync("new");

        var requests = _chats.Llm.Requests;
        Assert.That(requests[1].Messages[0], Is.EqualTo(requests[0].Messages[0]));
        Assert.That(requests[2].Messages[0].Content, Does.StartWith("You write games.\n\nWhen a task has several parts"));
    }

    private void Choose(Shell shell) => _chats.Settings = _chats.Settings with { Shell = shell.Kind };

    private static string Note(Shell shell) => $"[Note: Commands now run in {shell.Name}.]";
}
