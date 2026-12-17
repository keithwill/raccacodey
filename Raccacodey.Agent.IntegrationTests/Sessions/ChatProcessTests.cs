using System.Text.Json;
using System.Text.Json.Nodes;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Sessions;
using Raccacodey.Agent.IntegrationTests.Commands;
using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Sessions;

/// <summary>Chats with background processes, in the automatic shell: what the user is asked, what the model is told
/// when one has ended, and what happens to them when a chat is deleted.</summary>
public class ChatProcessTests
{
    /// <summary>Goes on until it is stopped, because it gets no input.</summary>
    private static readonly string Wait = OperatingSystem.IsWindows() ? "findstr x" : "grep x";

    private static readonly string WaitPrefix = Wait.Split(' ')[0];

    private static readonly Shell Shell = new ShellResolver().Resolve(null);

    /// <summary>Ends with exit code 3 after <see cref="EndWeb"/>.</summary>
    private static readonly string WaitForFile = Shell.IsPowerShell
        ? "while (-not (Test-Path go.txt)) { Start-Sleep -Milliseconds 50 }; exit 3"
        : "until [ -e go.txt ]; do sleep 0.1; done; exit 3";

    private const string EndedNote = "[Note: The background process \"web\" has ended with exit code 3.]\n\n";
    private const string StoppedNote = "[Note: The background process \"web\" was stopped.]\n\n";
    private const string ClosedNote =
        "[Note: The background process \"web\" was stopped, because Raccacodey was closed.]\n\n";

    private TestChats _chats = null!;
    private TemporaryFolder _work = null!;
    private LiveChat _chat = null!;

    [SetUp]
    public void SetUp()
    {
        _chats = DiskChats.Create();
        _work = new TemporaryFolder();
        UseWaitTime(TimeSpan.FromMilliseconds(50));
    }

    [TearDown]
    public async Task TearDown()
    {
        await _chats.DisposeAsync();
        _work.Dispose();
    }

    // What the user is asked.

    [Test]
    public async Task RunOnce_StartsIt()
    {
        ScriptStart("web", Wait, WaitPrefix);

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();

        Assert.That(question.ToolName, Is.EqualTo("start_process"));
        Assert.That(question.Command, Is.EqualTo(Wait));
        Assert.That(question.WorkingDirectory, Is.EqualTo(_work.Path));
        Assert.That(question.Prefixes, Is.EqualTo(new[] { WaitPrefix }));
        Assert.That(_chats.Processes.Processes, Is.Empty);

        question.RunOnce();
        await sending;
        Assert.That(Web.Status.State, Is.EqualTo(ProcessState.Running));
        Assert.That(LastResult(), Does.StartWith("The background process \"web\" is running."));
        Assert.That(_chats.Settings.Permissions, Is.Null);
    }

    [Test]
    public async Task AlwaysAllow_CoversTheNextOne()
    {
        ScriptStart("web", Wait, WaitPrefix);
        ScriptStart("api", Wait);

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();
        Assert.That(question.AlwaysAllow(question.Prefixes), Is.Null);
        await sending;
        await SendWithoutQuestionAsync();

        Assert.That(_chats.Settings.Permissions!.AllowedCommands, Is.EqualTo(new[] { WaitPrefix }));
        Assert.That(_chats.Processes.Processes.Select(process => process.Name), Is.EqualTo(new[] { "api", "web" }));
    }

    [Test]
    public async Task Refuse_StartsNothing()
    {
        ScriptStart("web", Wait, WaitPrefix);

        var sending = _chat.SendAsync("hi");
        (await QuestionAsync()).Refuse("Use port 80.");
        await sending;

        Assert.That(LastResult(), Is.EqualTo(
            "The command wasn't run, because the user didn't allow it. Don't try again unless they ask for it. "
            + "They said: Use port 80."));
        Assert.That(_chats.Processes.Processes, Is.Empty);
        Assert.That(ReadSaved("processes"), Is.Null);
    }

    [Test]
    public async Task RunningProcess_IsReturnedWithoutAsking()
    {
        await StartElsewhereAsync("web", Wait);
        ScriptStart("web", Wait);

        await SendWithoutQuestionAsync();

        Assert.That(LastResult(), Does.StartWith("The background process \"web\" was already running with this command"));
        Assert.That(_chats.Processes.Processes, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task NameThatIsTaken_IsAnErrorWithoutAsking()
    {
        await StartElsewhereAsync("web", Wait);
        ScriptStart("web", "hostname");

        await SendWithoutQuestionAsync();

        Assert.That(LastResult(), Does.StartWith("The name \"web\" is in use."));
    }

    [Test]
    public async Task NameThatIsTakenWhileTheQuestionIsOpen_IsAnError()
    {
        ScriptStart("web", "hostname");
        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();

        var other = await StartElsewhereAsync("web", Wait);
        question.RunOnce();
        await sending;

        Assert.That(LastResult(), Does.StartWith("The name \"web\" is in use."));
        Assert.That(_chats.Processes.Processes, Is.EqualTo(new[] { other }));
        Assert.That(other.Status.State, Is.EqualTo(ProcessState.Running));
    }

    [Test]
    public async Task SameCommandThatIsStartedWhileTheQuestionIsOpen_IsReturned()
    {
        ScriptStart("web", Wait);
        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();

        var other = await StartElsewhereAsync("web", Wait);
        question.RunOnce();
        await sending;

        Assert.That(LastResult(), Does.StartWith("The background process \"web\" was already running with this command"));
        Assert.That(_chats.Processes.Processes, Is.EqualTo(new[] { other }));
    }

    // What the model is told.

    [Test]
    public async Task EndedProcess_IsInANoteOnce()
    {
        await StartWebAsync(WaitForFile);
        var saved = JsonNode.Parse(ReadSaved("processes")!)!.AsArray().Single()!;
        Assert.That(saved["name"]!.GetValue<string>(), Is.EqualTo("web"));
        Assert.That(saved["id"]!.GetValue<Guid>(), Is.EqualTo(Web.Id));

        Assert.That(await SendAsync("two"), Is.EqualTo("two"), "While it runs");
        EndWeb();
        Assert.That(await SendAsync("three"), Is.EqualTo(EndedNote + "three"));
        Assert.That(ReadSaved("processes"), Is.Null);
        Assert.That(ReadSaved("notes"), Is.Null);
        Assert.That(await SendAsync("four"), Is.EqualTo("four"));

        _chats.Reload();
        var loaded = await _chats.OpenAsync(_chat.Id);
        foreach (var chat in new[] { _chat, loaded })
        {
            Assert.That(chat.Turns.Select(turn => turn.UserMessage), Is.EqualTo(new[] { "one", "two", "three", "four" }));
            Assert.That(chat.Title, Is.EqualTo("one"));
        }
        Assert.That(await SendAsync("five", loaded), Is.EqualTo("five"));
    }

    [Test]
    public async Task ProcessThatAnotherChatStopped_IsInANote()
    {
        await StartWebAsync(Wait);
        var other = _chats.Manager.Create();
        ScriptCall("stop_process", new { name = "web" });
        await other.SendAsync("stop it");

        Assert.That(await SendAsync("two"), Is.EqualTo(StoppedNote + "two"));
        Assert.That(await SendAsync("three"), Is.EqualTo("three"));
        Assert.That(await SendAsync("more", other), Is.EqualTo("more"), "It knows, and wasn't given the process");
    }

    [Test]
    public async Task ChatThatWasGivenARunningProcess_GetsTheNoteToo()
    {
        await StartElsewhereAsync("web", Wait);
        await StartWebAsync(Wait);

        await _chats.Processes.StopAsync(Web);

        Assert.That(await SendAsync("two"), Is.EqualTo(StoppedNote + "two"));
    }

    [Test]
    public async Task ClosedApp_IsInANoteOnce()
    {
        await StartWebAsync(Wait);

        _chats.Reload();
        _chat = await _chats.OpenAsync(_chat.Id);

        Assert.That(await SendAsync("two"), Is.EqualTo(ClosedNote + "two"));
        Assert.That(await SendAsync("three"), Is.EqualTo("three"));
    }

    [Test]
    public async Task RestartedProcess_IsNotInANote()
    {
        await StartWebAsync(Wait);

        Assert.That(await _chats.Processes.RestartAsync(Web), Is.Null);

        Assert.That(await SendAsync("two"), Is.EqualTo("two"));
        await _chats.Processes.StopAsync(Web);
        Assert.That(await SendAsync("three"), Is.EqualTo(StoppedNote + "three"), "It still counts as running before");
    }

    [Test]
    public async Task MessageDuringARestart_HasNoNote()
    {
        await StartWebAsync(Wait);
        var sending = SendDuringRestart("two");

        Assert.That(await _chats.Processes.RestartAsync(Web), Is.Null);

        Assert.That(await sending, Is.EqualTo("two"));
        Assert.That(Web.Status.State, Is.EqualTo(ProcessState.Running));
        Assert.That(await SendAsync("three"), Is.EqualTo("three"));
    }

    [Test]
    public async Task RestartThatFails_IsInTheNoteOfTheNextMessage()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_work.Path, "sub")).FullName;
        AllowEverything();
        ScriptCall("start_process", new { name = "web", command = Wait, prefixes = Array.Empty<string>(), working_directory = "sub" });
        await _chat.SendAsync("one");
        var sending = SendDuringRestart("two", () => Directory.Delete(folder));

        Assert.That(await _chats.Processes.RestartAsync(Web), Does.StartWith("The command couldn't be started: "));

        Assert.That(await sending, Is.EqualTo("two"));
        Assert.That(Web.Status.WasStopped, Is.True);
        Assert.That(await SendAsync("three"), Is.EqualTo(StoppedNote + "three"));
        Assert.That(await SendAsync("four"), Is.EqualTo("four"));
    }

    /// <summary>The app wasn't closed, although the process isn't in the list any more.</summary>
    [Test]
    public async Task ProcessThatWasReplaced_IsInANoteWithItsOwnEnd()
    {
        await StartWebAsync(WaitForFile);
        EndWeb();

        await StartElsewhereAsync("web", Wait);

        Assert.That(await SendAsync("two"), Is.EqualTo(EndedNote + "two"));
        Assert.That(await SendAsync("three"), Is.EqualTo("three"));
    }

    [Platform("Win", Reason = "The programs are only found there.")]
    [Test]
    public async Task ProcessThatWasReplacedWhileLeftRunning_WasStopped()
    {
        using var programs = new SlowPrograms(Shell.IsPowerShell);
        await StartWebAsync($"{programs.LeaveBehind}; {WaitForFile}");
        EndWeb(ProcessState.LeftRunning);

        await StartElsewhereAsync("web", Wait);

        Assert.That(programs.FindRunning(), Is.Empty);
        Assert.That(await SendAsync("two"), Is.EqualTo(StoppedNote + "two"));
    }

    [Platform("Win", Reason = "The programs are only found there.")]
    [Test]
    public async Task ProcessThatIsLeftRunning_IsInANoteOnce()
    {
        using var programs = new SlowPrograms(Shell.IsPowerShell);
        await StartWebAsync($"{programs.LeaveBehind}; {WaitForFile}");
        EndWeb(ProcessState.LeftRunning);

        Assert.That(await SendAsync("two"), Is.EqualTo(
            "[Note: The background process \"web\" has ended with exit code 3, but something it started is still running.]"
            + "\n\ntwo"));
        await _chats.Processes.StopAsync(Web);
        Assert.That(await SendAsync("three"), Is.EqualTo("three"));
    }

    /// <summary>The model now means the new one by the name.</summary>
    [Test]
    public async Task ProcessThatThisChatReplaced_IsNotInANote()
    {
        await StartWebAsync(WaitForFile);
        _chats.Llm.EnqueueFailing(new HttpRequestException("gone"));
        await _chat.SendAsync("two");
        EndWeb();

        ScriptStart("WEB", Wait);
        await _chat.ContinueAsync();

        Assert.That(LastResult(), Does.StartWith("The background process \"WEB\" is running."));
        Assert.That(await SendAsync("three"), Is.EqualTo("three"));
        await _chats.Processes.StopAsync(Web);
        Assert.That(await SendAsync("four"), Is.EqualTo(StoppedNote.Replace("web", "WEB") + "four"));
    }

    [TestCase("get_process_output", """{ "name": "web" }""", "The background process \"web\" has ended with exit code 3.\n")]
    [TestCase("get_process_output", "{}", "The background process \"web\" has ended with exit code 3. Command in ")]
    [TestCase("stop_process", """{ "name": "web" }""", "The background process \"web\" had already ended.")]
    public async Task EndThatAToolHasSaid_IsNotInANote(string tool, string arguments, string expected)
    {
        await StartWebAsync(WaitForFile);
        // It ends after the message, so that the note isn't in that one.
        _chats.Llm.EnqueueFailing(new HttpRequestException("gone"));
        await _chat.SendAsync("two");
        EndWeb();

        _chats.Llm.EnqueueToolCall("c", tool, arguments).EnqueueText("ok");
        await _chat.ContinueAsync();

        Assert.That(LastResult(), Does.StartWith(expected));
        Assert.That(await SendAsync("three"), Is.EqualTo("three"));
    }

    [Test]
    public async Task ProcessThatThisChatStopped_IsNotInANote()
    {
        await StartWebAsync(Wait);
        ScriptCall("stop_process", new { name = "web" });
        await _chat.SendAsync("stop it");

        Assert.That(LastResult(), Is.EqualTo("The background process \"web\" was stopped."));
        Assert.That(ReadSaved("processes"), Is.Null);
        Assert.That(await SendAsync("two"), Is.EqualTo("two"));
    }

    [Test]
    public async Task EndDuringTheStart_IsNotInANote()
    {
        UseWaitTime(TimeSpan.FromSeconds(30));
        AllowEverything();
        ScriptStart("web", "exit 3");

        await _chat.SendAsync("one");

        Assert.That(LastResult(), Does.StartWith("The background process \"web\" has ended with exit code 3."));
        Assert.That(ReadSaved("processes"), Is.Null);
        Assert.That(await SendAsync("two"), Is.EqualTo("two"));
    }

    [Test]
    public async Task StopDuringTheStart_StillLeadsToTheNote()
    {
        UseWaitTime(TimeSpan.FromSeconds(30));
        ScriptStart("web", Wait);
        var sending = _chat.SendAsync("one");
        var question = await QuestionAsync();
        var length = SavedLength();
        question.RunOnce();
        // It is saved while the tool waits, because the app can crash. Opening the file could get in the way.
        await UntilAsync(() => SavedLength() > length);
        Assert.That(sending.IsCompleted, Is.False);
        Assert.That(ReadSaved("processes"), Does.Contain(Web.Id.ToString()));

        _chat.Stop();
        await sending;
        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(Web.Status.State, Is.EqualTo(ProcessState.Running));

        await _chats.Processes.StopAsync(Web);
        Assert.That(await SendAsync("two"), Is.EqualTo(StoppedNote + "two"));
    }

    [Test]
    public async Task Continue_LeavesTheNoteForTheNextMessage()
    {
        await StartWebAsync(WaitForFile);
        _chats.Llm.EnqueueFailing(new HttpRequestException("gone"));
        await _chat.SendAsync("two");
        EndWeb();

        _chats.Llm.EnqueueText("ok");
        await _chat.ContinueAsync();

        Assert.That(LastMessage(), Is.EqualTo("two"));
        Assert.That(await SendAsync("three"), Is.EqualTo(EndedNote + "three"));
    }

    /// <summary>Its <c>session.json</c> says nothing about processes, like that of any chat without
    /// them.</summary>
    [Test]
    public async Task ChatFromBeforeThereWereProcesses_GetsNoNote()
    {
        await SendAsync("one");
        Assert.That(ReadSaved("processes"), Is.Null);

        _chats.Reload();
        _chat = await _chats.OpenAsync(_chat.Id);

        Assert.That(await SendAsync("two"), Is.EqualTo("two"));
        await StartWebAsync(Wait);
        await _chats.Processes.StopAsync(Web);
        Assert.That(await SendAsync("three"), Is.EqualTo(StoppedNote + "three"));
    }

    // Deleting a chat.

    [Test]
    public async Task DeletingAChat_StopsWhatRunsInItsScratchFolder()
    {
        await SendAsync("hi");
        var scratch = _chat.ScratchFolder;
        var below = Directory.CreateDirectory(Path.Combine(scratch, "game", "src")).FullName;
        var ended = await StartAsync(scratch, "ended", "exit 0");
        WaitForState(ended, ProcessState.Ended);
        var elsewhere = await StartElsewhereAsync("elsewhere", Wait);
        var inBelow = await StartAsync(below, "below", Wait);
        var inScratch = await StartAsync(scratch, "scratch", Wait);
        Assert.That(_chats.Manager.GetScratchProcesses(_chat.Id), Is.EqualTo(new[] { "scratch", "below" }));

        // As one that is started while the user is being asked.
        var late = await StartAsync(below, "late", Wait);
        await _chats.Manager.DeleteAsync(_chat.Id);

        Assert.That(new[] { inScratch, inBelow, late }.Select(process => process.Status.WasStopped), Is.All.True);
        Assert.That(ended.Status.WasStopped, Is.False);
        Assert.That(elsewhere.Status.State, Is.EqualTo(ProcessState.Running));
        Assert.That(Directory.Exists(_chats.Paths.SessionFolder(_chat.Id)), Is.False);
    }

    [Test]
    public async Task DeletingAChat_LeavesWhatRunsInTheFolderOfAnotherChat()
    {
        await SendAsync("hi");
        var other = _chats.Manager.Create();
        await SendAsync("hello", other);
        var process = await StartAsync(other.ScratchFolder, "web", Wait);

        Assert.That(_chats.Manager.GetScratchProcesses(_chat.Id), Is.Empty);
        Assert.That(_chats.Manager.GetScratchProcesses(other.Id), Is.EqualTo(new[] { "web" }));
        await _chats.Manager.DeleteAsync(_chat.Id);

        Assert.That(process.Status.State, Is.EqualTo(ProcessState.Running));
    }

    [Test]
    public async Task DeletingAChatDuringAStart_StopsTheProcess()
    {
        UseWaitTime(TimeSpan.FromSeconds(30));
        AllowEverything();
        // Its scratch folder is the working folder.
        _chat = _chats.Manager.Create();
        ScriptStart("web", Wait);
        var sending = _chat.SendAsync("one");
        await UntilAsync(() => _chats.Processes.Processes.Count == 1);

        await _chats.Manager.DeleteAsync(_chat.Id);

        Assert.That(sending.IsCompleted, Is.True);
        Assert.That(Web.Status.WasStopped, Is.True);
        Assert.That(Directory.Exists(_chats.Paths.SessionFolder(_chat.Id)), Is.False);
    }

    private BackgroundProcess Web => _chats.Processes.Find("web")!;

    /// <summary>Starts again with a new chat, whose tool waits for this long.</summary>
    private void UseWaitTime(TimeSpan waitTime)
    {
        _chats.Tools = [new StartProcessTool { WaitTime = waitTime }, new GetProcessOutputTool(), new StopProcessTool()];
        _chats.Reload();
        _chat = _chats.Manager.Create();
        _chat.AddFolder(_work.Path);
    }

    /// <summary>Makes the model call a tool, and then end the turn.</summary>
    private void ScriptCall(string tool, object arguments) => _chats.Llm
        .EnqueueToolCall("c", tool, JsonSerializer.Serialize(arguments))
        .EnqueueText("ok");

    private void ScriptStart(string name, string command, params string[] prefixes) =>
        ScriptCall("start_process", new { name, command, prefixes });

    /// <summary>Has the model start "web", or get it if it is running, with the message "one".</summary>
    private async Task StartWebAsync(string command)
    {
        AllowEverything();
        ScriptStart("web", command);
        await _chat.SendAsync("one");
        Assert.That(LastResult(), Does.Match("^The background process \"web\" (is running|was already running)"));
    }

    /// <summary>Starts a process as another chat with the same working folder would.</summary>
    private Task<BackgroundProcess> StartElsewhereAsync(string name, string command) =>
        StartAsync(_work.Path, name, command);

    private async Task<BackgroundProcess> StartAsync(string folder, string name, string command)
    {
        var start = await _chats.Processes.StartAsync(name, command, folder, Shell, CancellationToken.None);
        Assert.That(start.Error, Is.Null);
        return start.Process!;
    }

    /// <summary>Lets <see cref="WaitForFile"/> end.</summary>
    private void EndWeb(ProcessState expected = ProcessState.Ended)
    {
        _work.WriteFile("go.txt", "");
        WaitForState(Web, expected);
    }

    private static void WaitForState(BackgroundProcess process, ProcessState state) =>
        Assert.That(() => process.Status.State, Is.EqualTo(state).After(20_000, 20));

    /// <summary>Sends a message, and returns it as the model got it.</summary>
    private async Task<string> SendAsync(string message, LiveChat? chat = null)
    {
        _chats.Llm.EnqueueText("ok");
        await (chat ?? _chat).SendAsync(message);
        return LastMessage();
    }

    /// <summary>Sends a message between the stop and the start of the next restart, which waits for that. Returns
    /// the message as the model got it.</summary>
    private Task<string> SendDuringRestart(string message, Action? afterSending = null)
    {
        var sent = new TaskCompletionSource<string>();
        var isSending = 0;
        // Raised by the stop, before the start. The command has no output that would raise it too.
        _chats.Processes.Changed += () =>
        {
            if (Interlocked.Exchange(ref isSending, 1) != 0) return;
            sent.SetResult(SendAsync(message).GetAwaiter().GetResult());
            afterSending?.Invoke();
        };
        return sent.Task;
    }

    private string LastMessage() => _chats.Llm.Requests[^1].Messages[^1].Content;

    private async Task<CommandQuestion> QuestionAsync()
    {
        CommandQuestion? question = null;
        await UntilAsync(() => (question = _chat.Question as CommandQuestion) is not null);
        return question!;
    }

    /// <summary>Fails if the chat asks something, instead of waiting for an answer.</summary>
    private async Task SendWithoutQuestionAsync()
    {
        var sending = _chat.SendAsync("hi");
        await UntilAsync(() => sending.IsCompleted || _chat.Question is not null);
        Assert.That(_chat.Question, Is.Null);
        await sending;
    }

    private void AllowEverything() =>
        _chats.Settings = _chats.Settings with { Permissions = new PermissionSettings(AllowAllCommands: true) };

    /// <summary>What the model got back from the last tool call.</summary>
    private string LastResult() => _chat.Turns.SelectMany(turn => turn.Items).OfType<ToolCallItem>().Last().Result!;

    private long SavedLength() => new FileInfo(_chats.Paths.SessionFile(_chat.Id)).Length;

    /// <summary>A property of the chat's <c>session.json</c>, or null if it isn't there.</summary>
    private string? ReadSaved(string property) =>
        JsonNode.Parse(File.ReadAllText(_chats.Paths.SessionFile(_chat.Id)))![property]?.ToJsonString();
}
