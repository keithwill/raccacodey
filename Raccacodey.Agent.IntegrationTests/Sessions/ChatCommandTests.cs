using System.Text.Json;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Sessions;
using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.IntegrationTests.Tools;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Sessions;

/// <summary>A chat that runs commands, in the automatic shell. Most of them make a folder, which shows
/// whether they ran.</summary>
public class ChatCommandTests
{
    private const string Refused =
        "The command wasn't run, because the user didn't allow it. Don't try again unless they ask for it.";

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
        _chats.Tool.Responder = token =>
        {
            var (arguments, context) = _chats.Tool.Invocations[^1];
            return new RunCommandTool().ExecuteAsync(arguments, context, token);
        };
    }

    [TearDown]
    public async Task TearDown()
    {
        await _chats.DisposeAsync();
        _work.Dispose();
    }

    [Test]
    public async Task RunOnce_RunsItAndAsksAgainTheNextTime()
    {
        const string command = "mkdir a; echo made; mkdir b";
        Script(command, "mkdir");
        Script("mkdir c");

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();

        Assert.Multiple(() =>
        {
            Assert.That(question.ToolName, Is.EqualTo("run_command"));
            Assert.That(question.Command, Is.EqualTo(command));
            Assert.That(question.WorkingDirectory, Is.EqualTo(_work.Path));
            Assert.That(question.Uncovered.Select(part => command[part]), Is.EqualTo(new[] { "mkdir a", "mkdir b" }));
            Assert.That(question.Prefixes, Is.EqualTo(new[] { "mkdir" }));
            Assert.That(question.RunOnceReason, Is.Null);
            Assert.That(_chat.Turns[0].Activity, Is.EqualTo(TurnActivity.WaitingForUser));
            Assert.That(Made(), Is.Empty);
        });

        question.RunOnce();
        await sending;
        Assert.That(Made(), Is.EqualTo(new[] { "a", "b" }));
        Assert.That(_chat.Question, Is.Null);
        Assert.That(_chats.Settings.Permissions, Is.Null);

        sending = _chat.SendAsync("again");
        (await QuestionAsync()).Refuse();
        await sending;
        Assert.That(Made(), Is.EqualTo(new[] { "a", "b" }));
    }

    [Test]
    public async Task AlwaysAllow_SavesThePrefixForEveryChat()
    {
        _chats.Settings = _chats.Settings with { Permissions = new PermissionSettings(AllowedCommands: ["dotnet build"]) };
        Script("mkdir a", "mkdir");
        Script("mkdir b");

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();
        Assert.That(question.AlwaysAllow(question.Prefixes), Is.Null);
        await sending;

        Assert.That(Made(), Is.EqualTo(new[] { "a" }));
        Assert.That(_chats.Settings.Permissions!.AllowedCommands, Is.EqualTo(new[] { "dotnet build", "mkdir" }));

        var other = _chats.Manager.Create();
        other.AddFolder(_work.Path);
        await SendWithoutQuestionAsync(other);
        Assert.That(Made(), Is.EqualTo(new[] { "a", "b" }));
    }

    [Test]
    public async Task AlwaysAllow_NeedsValidPrefixesThatCoverEveryPart()
    {
        Script("mkdir a; hostname", "mkdir", "unrelated");
        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();

        Assert.That(question.Prefixes, Is.EqualTo(new[] { "mkdir" }));
        foreach (var prefixes in new string[][] { [], ["mkdir"], ["mkdir b", "hostname"], ["mkdir", "hostname", "a;b"] })
        {
            Assert.That(question.CanAlwaysAllow(prefixes), Is.False);
            Assert.That(() => question.AlwaysAllow(prefixes), Throws.ArgumentException);
        }
        Assert.That(_chat.Question, Is.SameAs(question));
        Assert.That(_chats.Settings.Permissions, Is.Null);
        Assert.That(Made(), Is.Empty);

        Assert.That(question.AlwaysAllow([" mkdir  a ", "hostname"]), Is.Null);
        await sending;

        Assert.That(_chats.Settings.Permissions!.AllowedCommands, Is.EqualTo(new[] { "mkdir a", "hostname" }));
        Assert.That(Made(), Is.EqualTo(new[] { "a" }));
    }

    [Test]
    public async Task AlwaysAllow_ThatCannotBeSaved_LeavesTheQuestionOpen()
    {
        _chats.SettingsFailure = new IOException("The disk is full.");
        Script("mkdir a", "mkdir");
        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();

        Assert.That(question.AlwaysAllow(["mkdir"]), Is.EqualTo("This couldn't be saved: The disk is full."));

        Assert.That(_chat.Question, Is.SameAs(question));
        Assert.That(sending.IsCompleted, Is.False);
        Assert.That(Made(), Is.Empty);

        _chats.SettingsFailure = null;
        Assert.That(question.AlwaysAllow(["mkdir"]), Is.Null);
        await sending;
        Assert.That(Made(), Is.EqualTo(new[] { "a" }));
    }

    [TestCase(null, Refused)]
    [TestCase("  ", Refused)]
    [TestCase(" Use b. ", Refused + " They said: Use b.")]
    public async Task Refuse_TellsTheModelWithTheNote(string? note, string expected)
    {
        Script("mkdir a", "mkdir");

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();
        question.Refuse(note);
        // Too late.
        question.RunOnce();
        question.AlwaysAllow(["mkdir"]);
        await sending;

        Assert.That(Call().State, Is.EqualTo(ToolCallState.Failed));
        Assert.That(Call().Result, Is.EqualTo(expected));
        Assert.That(_chats.Llm.Requests[1].Messages[^1].Content, Is.EqualTo(expected));
        Assert.That(_chats.Settings.Permissions, Is.Null);
        Assert.That(Made(), Is.Empty);
    }

    [Test]
    public async Task CoveredCommand_RunsWithoutAsking()
    {
        // The file can have been edited.
        _chats.Settings = _chats.Settings with
        {
            Permissions = new PermissionSettings(AllowedCommands: [null!, "not; valid", "mkdir"]),
        };
        Script("mkdir a; echo ok");

        await SendWithoutQuestionAsync(_chat);

        Assert.That(Made(), Is.EqualTo(new[] { "a" }));
        Assert.That(Call().Result, Does.StartWith("Exit code: 0\n").And.Contain("\nok"));
    }

    [Test]
    public async Task CommandThatCanOnlyBeRunOnce_IsAskedAboutWhateverIsAllowed()
    {
        _chats.Settings = _chats.Settings with { Permissions = new PermissionSettings(AllowedCommands: ["mkdir", "echo"]) };
        Script("echo a > a.txt", "echo");

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();
        Assert.That(question.RunOnceReason, Is.EqualTo("It redirects to or from a file."));
        Assert.That(question.Uncovered, Is.Empty);
        Assert.That(question.Prefixes, Is.Empty);
        Assert.That(question.CanAlwaysAllow([]), Is.False);
        Assert.That(question.CanAlwaysAllow(["echo"]), Is.False);
        question.Refuse();
        await sending;

        Assert.That(File.Exists(Path.Combine(_work.Path, "a.txt")), Is.False);
    }

    [Test]
    public async Task AllowEverything_NeverAsksAndCountsAtOnce()
    {
        Script("mkdir a");
        Script("mkdir b > out.txt");

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();
        _chats.Settings = _chats.Settings with { Permissions = new PermissionSettings(AllowAllCommands: true) };
        Assert.That(_chat.Question, Is.SameAs(question));
        question.Refuse();
        await sending;
        await SendWithoutQuestionAsync(_chat);

        Assert.That(Made(), Is.EqualTo(new[] { "b" }));
    }

    [Test]
    public async Task YoloMode_AllowsTheOpenQuestionAndNeverAsks()
    {
        Script("mkdir a");
        Script("mkdir b; echo made");

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();
        _chats.Settings = _chats.Settings with { Permissions = new PermissionSettings(YoloMode: true) };
        await sending;
        // Too late.
        question.Refuse();
        await SendWithoutQuestionAsync(_chat);

        Assert.That(Made(), Is.EqualTo(new[] { "a", "b" }));
        Assert.That(_chat.Question, Is.Null);
    }

    [Test]
    public async Task Output_IsOnTheCardBeforeTheEnd()
    {
        AllowEverything();
        Script(RunCommandToolTests.LongCommand);

        var sending = _chat.SendAsync("hi");
        await UntilAsync(() => _chat.Turns[0].Items.OfType<ToolCallItem>().Any(call => call.LiveOutput == "started"));
        Assert.That(Call().State, Is.EqualTo(ToolCallState.Pending));

        _chat.Stop();
        await sending;
        Assert.That(File.ReadAllText(_chats.Paths.ChatFile(_chat.Id)), Does.Not.Contain("liveOutput").IgnoreCase);
    }

    [Test]
    public void LiveOutput_IsTheLast200Lines()
    {
        var call = new ToolCallItem("c", "run_command", "{}");
        Assert.That(call.LiveOutput, Is.Empty);

        for (var i = 0; i < 20_000; i++) call.AppendLiveOutput(i == 0 ? "line 0" : $"\nline {i}");

        Assert.That(call.LiveOutput.Split('\n'), Is.EqualTo(Enumerable.Range(19_800, 200).Select(i => $"line {i}")));
        call.AppendLiveOutput(new string('a', 100_000));
        Assert.That(call.LiveOutput, Is.EqualTo(new string('a', 40_000)));
    }

    [Test]
    [Repeat(10)]
    public async Task Stop_EndsTheQuestion()
    {
        Script("mkdir a", "mkdir");
        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();

        _chat.Stop();
        await sending;
        // Too late.
        question.AlwaysAllow(["mkdir"]);

        Assert.That(_chat.Question, Is.Null);
        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(_chats.Settings.Permissions, Is.Null);
        Assert.That(Made(), Is.Empty);
    }

    [Test]
    [Repeat(10)]
    public async Task DeletingTheChat_EndsTheQuestion()
    {
        Script("mkdir a");
        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();

        await _chats.Manager.DeleteAsync(_chat.Id);
        question.RunOnce();

        Assert.That(sending.IsCompleted, Is.True);
        Assert.That(_chat.Question, Is.Null);
        Assert.That(Directory.Exists(_chats.Paths.SessionFolder(_chat.Id)), Is.False);
        Assert.That(Made(), Is.Empty);
    }

    [Test]
    [Repeat(10)]
    public async Task StopAll_EndsTheQuestionAndSavesTheTurn()
    {
        Script("mkdir a");
        var sending = _chat.SendAsync("hi");
        await QuestionAsync();

        await _chats.Manager.StopAllAsync();

        Assert.That(sending.IsCompleted, Is.True);
        Assert.That(_chat.Question, Is.Null);
        Assert.That(Made(), Is.Empty);
        Assert.That(await ReloadStatusAsync(), Is.EqualTo(TurnStatus.Stopped));
    }

    // On Windows, the folder that the command runs in can only be removed once the command has ended.

    [Test]
    public async Task Stop_EndsTheCommand()
    {
        var sending = await StartLongCommandAsync();

        _chat.Stop();
        await sending.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(Call().State, Is.EqualTo(ToolCallState.Failed));
    }

    [Test]
    public async Task DeletingTheChat_EndsTheCommand()
    {
        // Its scratch folder is the working folder.
        _chat = _chats.Manager.Create();
        var sending = await StartLongCommandAsync();

        await _chats.Manager.DeleteAsync(_chat.Id).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.That(sending.IsCompleted, Is.True);
        Assert.That(Directory.Exists(_chats.Paths.SessionFolder(_chat.Id)), Is.False);
    }

    [Test]
    public async Task StopAll_EndsTheCommandAndSavesTheTurn()
    {
        var sending = await StartLongCommandAsync();

        await _chats.Manager.StopAllAsync().WaitAsync(TimeSpan.FromSeconds(20));

        Assert.That(sending.IsCompleted, Is.True);
        Assert.That(await ReloadStatusAsync(), Is.EqualTo(TurnStatus.Stopped));
    }

    /// <summary>Makes the model run a command, and then end the turn.</summary>
    private void Script(string command, params string[] prefixes) => _chats.Llm
        .EnqueueToolCall("c", "read_file", JsonSerializer.Serialize(new { command, prefixes }))
        .EnqueueText("ok");

    private async Task<CommandQuestion> QuestionAsync()
    {
        CommandQuestion? question = null;
        await UntilAsync(() => (question = _chat.Question as CommandQuestion) is not null);
        return question!;
    }

    /// <summary>Fails if the chat asks something, instead of waiting for an answer.</summary>
    private static async Task SendWithoutQuestionAsync(LiveChat chat)
    {
        var sending = chat.SendAsync("hi");
        await UntilAsync(() => sending.IsCompleted || chat.Question is not null);
        Assert.That(chat.Question, Is.Null);
        await sending;
    }

    /// <summary>Starts a command that would go on for a minute, and waits until it runs.</summary>
    private async Task<Task> StartLongCommandAsync()
    {
        AllowEverything();
        Script(RunCommandToolTests.LongCommand);
        var sending = _chat.SendAsync("hi");
        await UntilAsync(() => _chat.Turns[0].Items.OfType<ToolCallItem>().Any(call => call.LiveOutput.Length > 0));
        return sending;
    }

    private void AllowEverything() =>
        _chats.Settings = _chats.Settings with { Permissions = new PermissionSettings(AllowAllCommands: true) };

    private async Task<TurnStatus> ReloadStatusAsync()
    {
        _chats.Reload();
        return (await _chats.OpenAsync(_chat.Id)).Turns[0].Status;
    }

    private ToolCallItem Call() => _chat.Turns[0].Items.OfType<ToolCallItem>().Single();

    /// <summary>The folders that commands have made.</summary>
    private string?[] Made() => [.. Directory.GetDirectories(_work.Path).Select(Path.GetFileName).Order()];
}
