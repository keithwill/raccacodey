using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Tests.Chat;
using Raccacodey.Agent.IntegrationTests.Commands;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.IntegrationTests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Subagents;

/// <summary>What the main model is told about the background processes that a subagent starts and stops.</summary>
public class SubagentProcessTests : SubagentTests
{
    private static readonly Shell Shell = new ShellResolver().Resolve(null);

    /// <summary>Goes on until it is stopped, because it gets no input.</summary>
    private static readonly string Wait = OperatingSystem.IsWindows() ? "findstr x" : "grep x";

    /// <summary>Ends with exit code 3 after <see cref="EndWeb"/>.</summary>
    private static readonly string WaitForFile = Shell.IsPowerShell
        ? "while (-not (Test-Path go.txt)) { Start-Sleep -Milliseconds 50 }; exit 3"
        : "until [ -e go.txt ]; do sleep 0.1; done; exit 3";

    private const string StartedLine =
        "[The subagent started these background processes, which are still running: web]";

    private const string EndedNote = "[Note: The background process \"web\" has ended with exit code 3.]\n\n";
    private const string WebStoppedNote = "[Note: The background process \"web\" was stopped.]\n\n";

    [SetUp]
    public void SetUp() => AllowCommands();

    private BackgroundProcess Web => Chats.Processes.Find("web")!;

    [Test]
    public async Task ProcessOfTheSubagent_IsInTheResultAndInANoteWhenItEnds()
    {
        Start(Sub, WaitForFile);
        CallResult();

        await RunAsync();

        Assert.That(Card.Result, Is.EqualTo($"It is there.\n{StartedLine}"));
        Assert.That(await SendAsync("two"), Is.EqualTo("two"), "While it runs");
        EndWeb();
        Assert.That(await SendAsync("three"), Is.EqualTo(EndedNote + "three"));
        Assert.That(await SendAsync("four"), Is.EqualTo("four"));
    }

    [Test]
    public async Task ProcessThatEndsWhileTheSubagentWorks_IsOnlyInANote()
    {
        Start(Sub, WaitForFile);
        DuringTheNextCall(EndWeb);
        CallResult();

        await RunAsync();

        Assert.That(Card.Result, Is.EqualTo("It is there."));
        Assert.That(await SendAsync("two"), Is.EqualTo(EndedNote + "two"));
    }

    [Test]
    public async Task ProcessThatTheSubagentStartedAndStopped_IsNotMentioned()
    {
        Start(Sub, Wait);
        Call(Sub, "stop_process", new { name = "web" });
        CallResult();

        await RunAsync();

        Assert.That(Web.Status.WasStopped, Is.True);
        Assert.That(Card.Result, Is.EqualTo("It is there."));
        Assert.That(await SendAsync("two"), Is.EqualTo("two"));
    }

    [TestCase("stop_process")]
    [TestCase("get_process_output")]
    public async Task ProcessOfTheChatThatTheSubagentKnowsHasEnded_IsInANote(string tool)
    {
        await StartByMainAsync(WaitForFile);
        if (tool == "get_process_output") DuringTheNextCall(EndWeb);
        Call(Sub, tool, new { name = "web" });
        CallResult();

        await RunAsync();

        Assert.That(Card.Result, Is.EqualTo("It is there."));
        var note = tool == "stop_process" ? WebStoppedNote : EndedNote;
        Assert.That(await SendAsync("three"), Is.EqualTo(note + "three"));
        Assert.That(await SendAsync("four"), Is.EqualTo("four"));
    }

    [Test]
    public async Task ProcessThatWasAlreadyRunning_WasNotStartedByTheSubagent([Values] bool isOfChat)
    {
        if (isOfChat) await StartByMainAsync(Wait);
        else await Chats.Processes.StartAsync("web", Wait, Work.Path, Shell, CancellationToken.None);
        Start(Sub, Wait);
        CallResult();

        await RunAsync();

        Assert.That(SubCalls[0].Result, Does.Contain("was already running with this command"));
        Assert.That(Card.Result, Is.EqualTo("It is there."));
        await Chats.Processes.StopAsync(Web);
        Assert.That(await SendAsync("three"), Is.EqualTo(isOfChat ? WebStoppedNote + "three" : "three"));
    }

    [Test]
    public async Task NewProcessUnderTheNameOfOneOfTheChat_TakesItsPlace()
    {
        await StartByMainAsync(Wait);
        Call(Sub, "stop_process", new { name = "web" });
        Start(Sub, WaitForFile);
        CallResult();

        await RunAsync();

        Assert.That(Card.Result, Is.EqualTo($"It is there.\n{StartedLine}"));
        Assert.That(await SendAsync("three"), Is.EqualTo("three"), "It was told about the new one");
        EndWeb();
        Assert.That(await SendAsync("four"), Is.EqualTo(EndedNote + "four"));
    }

    [Test]
    public async Task NewProcessThatTheSubagentKnowsHasEnded_LeavesTheNoteAboutTheOneOfTheChat()
    {
        await StartByMainAsync(Wait);
        Call(Sub, "stop_process", new { name = "web" });
        Start(Sub, Wait);
        Call(Sub, "stop_process", new { name = "web" });
        Start(Sub, WaitForFile);
        Call(Sub, "stop_process", new { name = "web" });
        CallResult();

        await RunAsync();

        Assert.That(Card.Result, Is.EqualTo("It is there."));
        Assert.That(await SendAsync("three"), Is.EqualTo(WebStoppedNote + "three"));
        Assert.That(await SendAsync("four"), Is.EqualTo("four"));
    }

    [Test]
    public async Task ProcessThatTheMainModelStoppedDuringAPause_LeavesNoNote()
    {
        await StartByMainAsync(Wait);
        Call(Sub, "stop_process", new { name = "web" });
        Start(Sub, Wait);
        Sub.EnqueueHanging();
        Call(Sub, "get_process_output", new { name = "web" });
        CallResult();
        Call(Main, "run_subagent", new { prompt = Prompt });
        Call(Main, "stop_process", new { name = "web" });
        Main.EnqueueText("Stopped.").EnqueueText("ok");
        var sending = Chat.SendAsync("two");
        await UntilAsync(() => Sub.Requests.Count == 3);

        Assert.That(Chat.Interrupt("Stop web"), Is.True);
        await sending;

        Assert.That(Card.Result, Is.EqualTo("It is there."));
        Assert.That(await SendAsync("three"), Is.EqualTo("three"), "It knows about the name, and so about both");
    }

    [Test]
    public async Task ProcessThatWasLeftRunningUnderTheNameOfOneOfTheChat_IsInTheResult()
    {
        using var programs = new SlowPrograms(Shell.IsPowerShell);
        await StartByMainAsync(Wait);
        Call(Sub, "stop_process", new { name = "web" });
        Start(Sub, programs.LeaveBehind);
        DuringTheNextCall(() => WaitForState(ProcessState.LeftRunning));
        Call(Sub, "get_process_output", new { name = "web" });
        CallResult();

        await RunAsync();

        Assert.That(SubCalls[^2].Result, Does.Contain("something it started is still running"));
        Assert.That(Card.Result, Is.EqualTo($"It is there.\n{StartedLine}"));
        Assert.That(await SendAsync("three"), Is.EqualTo("three"), "A note about the old one would be misleading");
    }

    [Test]
    public async Task StopOfTheTurn_PutsTheProcessInTheNote()
    {
        Start(Sub, Wait);
        Sub.EnqueueHanging();
        ScriptRun();
        var sending = Chat.SendAsync("hi");
        await UntilAsync(() => Sub.Requests.Count == 2);

        Chat.Stop();
        await sending;

        Assert.That(Web.Status.State, Is.EqualTo(ProcessState.Running));
        Assert.That(await SendAsync("two"), Is.EqualTo($"{StoppedNote}[Note: {StartedLine[1..]}\n\ntwo"));
    }

    [Test]
    public async Task ProcessOfASubagentThatWasWorkingWhenTheAppEnded_HasANoteOfItsOwn()
    {
        Start(Sub, Wait);
        Sub.EnqueueHanging();
        ScriptRun();
        _ = Chat.SendAsync("hi");
        await UntilAsync(() => Sub.Requests.Count == 2);

        Chats.Reload();
        var loaded = await Chats.OpenAsync(Chat.Id);

        Assert.That(await SendAsync("two", loaded), Is.EqualTo(
            $"{StoppedNote}[Note: The background process \"web\" was stopped, because Raccacodey was closed.]\n\ntwo"));
        Assert.That(await SendAsync("three", loaded), Is.EqualTo("three"));
    }

    private static void Start(FakeChatCompletionClient model, string command) =>
        Call(model, "start_process", new { name = "web", command, prefixes = Array.Empty<string>() });

    private async Task StartByMainAsync(string command)
    {
        Start(Main, command);
        Main.EnqueueText("ok");
        await Chat.SendAsync("one");
        Assert.That(Web.Status.State, Is.EqualTo(ProcessState.Running));
    }

    /// <summary>Makes the subagent call a tool, which does this.</summary>
    private void DuringTheNextCall(Action action)
    {
        Sub.EnqueueToolCall("s", "read_file", "{}");
        Chats.Tool.Responder = _ =>
        {
            action();
            return Task.FromResult(ToolResult.Ok("ok"));
        };
    }

    /// <summary>Lets <see cref="WaitForFile"/> end.</summary>
    private void EndWeb()
    {
        Work.WriteFile("go.txt", "");
        WaitForState(ProcessState.Ended);
    }

    private void WaitForState(ProcessState state) =>
        Assert.That(() => Web.Status.State, Is.EqualTo(state).After(20_000, 20));
}
