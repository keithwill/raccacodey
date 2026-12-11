using Raccacodey.Agent.Commands;
using Raccacodey.Agent.IntegrationTests.Commands;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Tools;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.IntegrationTests.Tools;

/// <summary>The three tools for background processes without a chat, with real processes in the automatic shell.
/// What they ask and the notes are tested in <c>ChatProcessTests</c>.</summary>
public class ProcessToolTests : ToolTests
{
    /// <summary>Goes on until it is stopped, because it gets no input.</summary>
    private static readonly string Wait = OperatingSystem.IsWindows() ? "findstr x" : "grep x";

    private static readonly Shell Shell = new ShellResolver().Resolve(null);

    // Long enough for a slow PC. One that goes on needs a shorter time, because all of it is waited for.
    private readonly StartProcessTool _start = new() { WaitTime = TimeSpan.FromSeconds(30) };
    private readonly StartProcessTool _shortStart = new() { WaitTime = TimeSpan.FromMilliseconds(50) };
    private readonly GetProcessOutputTool _get = new();
    private readonly StopProcessTool _stop = new();

    private TestApprover _approver = null!;
    private ProcessManager _manager = null!;

    // The names that the chat was told to follow, with "=" if the process was already running, and with "-" those that
    // it was told not to.
    private List<string> _followed = null!;

    [SetUp]
    public void SetUp()
    {
        _approver = new TestApprover();
        _manager = new ProcessManager(new AppPaths(DataFolder));
        _followed = [];
    }

    // Runs before the one that deletes the folders.
    [TearDown]
    public Task StopProcesses() => _manager.StopAllAsync();

    private string DataFolder => Path.Combine(OuterFolder, "data");

    private protected override ToolContext CreateContext() => TestToolContext.Create(WorkingFolder) with
    {
        Shell = Shell,
        Commands = _approver,
        Processes = new ProcessAccess(
            _manager, (process, isNew) => _followed.Add(isNew ? process.Name : $"={process.Name}"),
            process => _followed.Add($"-{process.Name}")),
    };

    [Test]
    public void StartProcess_WaitsFor3Seconds()
    {
        Assert.That(new StartProcessTool().WaitTime, Is.EqualTo(TimeSpan.FromSeconds(3)));
    }

    [Test]
    public async Task CommandThatGoesOn_IsRunning()
    {
        var command = $"echo hello; {Wait}";

        var result = await RunAsync(_shortStart, new { name = "web", command, prefixes = new[] { "echo" } });

        Assert.That(result.IsError, Is.False);
        Assert.That(result.Content, Does.StartWith("The background process \"web\" is running.\n"));
        Assert.That(_approver.Asked, Is.EqualTo(new[] { ("start_process", command, WorkingFolder, "echo") }));

        WaitForOutput("web", "hello");
        Assert.That(await RunAsync(_get, new { name = "WEB" }),
            Is.EqualTo(ToolResult.Ok("The background process \"web\" is running.\nhello")));
        Assert.That(_followed, Is.EqualTo(new[] { "web" }));
    }

    [Test]
    public async Task CommandThatFails_IsAnErrorAtOnce()
    {
        var result = await RunAsync(_start, new { name = "web", command = "echo broken; exit 3" })
            .WaitAsync(TimeSpan.FromSeconds(25));

        Assert.That(result, Is.EqualTo(
            ToolResult.Error("The background process \"web\" has ended with exit code 3.\nbroken")));
        Assert.That(_followed, Is.EqualTo(new[] { "web", "-web" }));

        // Asking for it isn't an error.
        Assert.That(await RunAsync(_get, new { name = "web" }), Is.EqualTo(ToolResult.Ok(result.Content)));
    }

    [Test]
    public async Task CommandThatEndsWell_IsNoError()
    {
        var result = await RunAsync(_start, new { name = "web", command = "exit 0" });

        Assert.That(result, Is.EqualTo(
            ToolResult.Ok("The background process \"web\" has ended with exit code 0.\n(no output)")));
    }

    [Test]
    public async Task ProcessThatIsStoppedDuringTheStart_IsNoError()
    {
        var starting = RunAsync(_start, new { name = "web", command = Wait });
        Assert.That(() => _manager.Find("web"), Is.Not.Null.After(20_000, 5));

        await _manager.StopAsync(_manager.Find("web")!);

        Assert.That(await starting, Is.EqualTo(
            ToolResult.Ok("The background process \"web\" was stopped.\n(no output)")));
        Assert.That(_followed, Is.EqualTo(new[] { "web", "-web" }));
    }

    [Platform("Win", Reason = "The programs are only found there.")]
    [Test]
    public async Task ProgramThatIsLeftRunning_IsSaidAndCanBeStopped()
    {
        using var programs = new SlowPrograms(Shell.IsPowerShell);
        const string leftRunning =
            "The background process \"game\" has ended with exit code 0, but something it started is still running.";

        var result = await RunAsync(_start, new { name = "game", command = $"{programs.LeaveBehind}; exit 0" });

        Assert.That(result, Is.EqualTo(ToolResult.Ok($"{leftRunning}\n(no output)")));
        Assert.That(_followed, Is.EqualTo(new[] { "game", "-game" }));
        Assert.That((await RunAsync(_get, new { })).Content, Does.StartWith($"{leftRunning} Command in "));
        Assert.That(await RunAsync(_stop, new { name = "game" }),
            Is.EqualTo(ToolResult.Ok("The background process \"game\" was stopped.")));
        Assert.That(programs.FindRunning(), Is.Empty);
    }

    [Test]
    public async Task SameCommand_IsReturnedWithoutAskingOrWaiting()
    {
        var command = $"echo hello; {Wait}";
        await RunAsync(_shortStart, new { name = "web", command });
        WaitForOutput("web", "hello");

        var result = await RunAsync(_start, new { name = "Web", command }).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(result, Is.EqualTo(ToolResult.Ok(
            "The background process \"web\" was already running with this command, so nothing was started.\nhello")));
        Assert.That(_approver.Asked, Has.Count.EqualTo(1));
        Assert.That(_manager.Processes, Has.Count.EqualTo(1));
        Assert.That(_followed, Is.EqualTo(new[] { "web", "=web" }));
    }

    [Test]
    public async Task NameOfAnotherCommand_IsAnErrorWithoutAsking()
    {
        await RunAsync(_shortStart, new { name = "web", command = Wait });

        var result = await RunAsync(_start, new { name = "web", command = "echo b" });

        Assert.That(result, Is.EqualTo(ToolResult.Error(
            $"The name \"web\" is in use. It runs this command in {Slashes(WorkingFolder)}: {Wait}\n"
            + "Choose another name, or stop that process first.")));
        Assert.That(_approver.Asked, Has.Count.EqualTo(1));
        Assert.That(_followed, Is.EqualTo(new[] { "web" }));
    }

    [Test]
    public async Task WorkingDirectory_CanBeRelative()
    {
        WriteFile("sub/a.txt", "inside");

        var result = await RunAsync(_start, new { name = "web", command = "cat a.txt", working_directory = "sub" });

        Assert.That(result.Content, Is.EqualTo("The background process \"web\" has ended with exit code 0.\ninside"));
        Assert.That(_approver.Asked.Single().Directory, Is.EqualTo(Path.Combine(WorkingFolder, "sub")));
    }

    [Test]
    public async Task UnusableArguments_AreErrorsBeforeAsking()
    {
        var errors = new[]
        {
            await RunAsync(_start, new { command = "echo a" }),
            await RunAsync(_start, new { name = "web" }),
            await RunAsync(_start, new { name = " ", command = "echo a" }),
            await RunAsync(_start, new { name = new string('a', 61), command = "echo a" }),
            await RunAsync(_start, new { name = "web", command = " " }),
            await RunAsync(_start, new { name = "web", command = "echo a\0" }),
            await RunAsync(_start, new { name = "web", command = "echo a", working_directory = "gone" }),
            await RunAsync(_get, new { name = 1 }),
            await RunAsync(_stop, new { }),
        };

        Assert.That(errors.Select(result => result.IsError), Is.All.True);
        Assert.That(errors.Select(result => result.Content), Is.EqualTo(new[]
        {
            "Missing required argument 'name'.",
            "Missing required argument 'command'.",
            "The name is empty.",
            "The name is longer than 60 characters.",
            "The command is empty.",
            "The command has a NUL character (\\u0000), which no shell can run. Nothing was run.",
            $"Directory not found: {Slashes(WorkingFolder)}/gone",
            "Argument 'name' must be a string.",
            "Missing required argument 'name'.",
        }));
        Assert.That(_approver.Asked, Is.Empty);
        Assert.That(_manager.Processes, Is.Empty);
    }

    [Test]
    public async Task RefusedCommand_IsNotStarted()
    {
        _approver.Refusal = "No.";

        Assert.That(await RunAsync(_start, new { name = "web", command = "echo a" }),
            Is.EqualTo(ToolResult.Error("No.")));
        Assert.That(_manager.Processes, Is.Empty);
        Assert.That(_followed, Is.Empty);
    }

    [Test]
    public async Task StopWhileWaiting_LeavesTheProcessRunning()
    {
        using var stopping = new CancellationTokenSource();
        var starting = RunAsync(_start, new { name = "web", command = Wait }, stopping.Token);
        Assert.That(() => _followed, Is.EqualTo(new[] { "web" }).After(20_000, 5));

        await stopping.CancelAsync();

        Assert.That(async () => await starting, Throws.InstanceOf<OperationCanceledException>());
        Assert.That(_manager.Find("web")!.Status.State, Is.EqualTo(ProcessState.Running));
        Assert.That(_followed, Is.EqualTo(new[] { "web" }));
    }

    [Test]
    public async Task LongOutput_IsItsEndAfterALineWithTheFile()
    {
        var lines = Enumerable.Range(1, 5_000).Select(i => $"line {i}").ToArray();
        WriteFile("long.txt", string.Join('\n', lines));
        await RunAsync(_start, new { name = "web", command = "cat long.txt" });

        var result = await RunAsync(_get, new { name = "web" });

        var shown = result.Content.Split('\n');
        var output = shown[2..];
        var length = string.Join('\n', output).Length;
        Assert.That(shown[0], Is.EqualTo("The background process \"web\" has ended with exit code 0."));
        Assert.That(shown[1], Is.EqualTo(FormattableString.Invariant(
            $"[{string.Join('\n', lines).Length - length:N0} characters left out. ")
            + $"More of the output is in {Slashes(DataFolder)}/processes/web-1.txt]"));
        Assert.That(output, Is.EqualTo(lines[^output.Length..]));
        Assert.That(length, Is.InRange(11_900, 12_000));
        Assert.That(File.ReadLines(Path.Combine(DataFolder, "processes", "web-1.txt")), Is.EqualTo(lines));
    }

    [Test]
    public async Task OutputThatCannotBeSaved_IsSaid()
    {
        // In place of the folder.
        WriteFile("../data/processes");

        var result = await RunAsync(_start, new { name = "web", command = "echo hello" });

        Assert.That(result.IsError, Is.False);
        Assert.That(Lines(result)[1], Does.StartWith("[The output isn't being saved any more: "));
        Assert.That(Lines(result)[^1], Is.EqualTo("hello"));
    }

    [Test]
    public async Task List_HasEveryProcessWithItsCommand()
    {
        Directory.CreateDirectory(Path.Combine(WorkingFolder, "sub"));
        var longCommand = $"{Wait}\n# {new string('a', 500)}";
        await RunAsync(_start, new { name = "build", command = "exit 3" });
        await RunAsync(_shortStart, new { name = "stopped", command = Wait });
        await RunAsync(_stop, new { name = "stopped" });
        await RunAsync(_shortStart, new { name = "web", command = longCommand, working_directory = "sub" });
        _followed.Clear();

        var result = await RunAsync(_get, new { });

        var folder = Slashes(WorkingFolder);
        Assert.That(result.IsError, Is.False);
        Assert.That(Lines(result), Has.Length.EqualTo(3));
        Assert.That(Lines(result)[0], Does.StartWith(
            $"The background process \"web\" is running. Command in {folder}/sub: {Wait} # aaa").And.EndsWith("a…"));
        Assert.That(Lines(result)[1..], Is.EqualTo(new[]
        {
            $"The background process \"stopped\" was stopped. Command in {folder}: {Wait}",
            $"The background process \"build\" has ended with exit code 3. Command in {folder}: exit 3",
        }));
        Assert.That(_followed, Is.EqualTo(new[] { "-stopped", "-build" }));
    }

    [Test]
    public async Task NoProcesses()
    {
        var expected = ToolResult.Ok("There are no background processes.");

        Assert.That(await RunAsync(_get, new { }), Is.EqualTo(expected));
        Assert.That(await RunAsync(_get, new { name = " " }), Is.EqualTo(expected));
    }

    [Test]
    public async Task UnknownName_IsAnErrorWithTheNamesThereAre()
    {
        const string unknown = "There is no background process named \"api\". ";
        ITool[] tools = [_get, _stop];
        foreach (var tool in tools)
        {
            Assert.That(await RunAsync(tool, new { name = "api" }),
                Is.EqualTo(ToolResult.Error(unknown + "There are no background processes.")));
        }

        await RunAsync(_start, new { name = "build", command = "exit 0" });
        await RunAsync(_shortStart, new { name = "web", command = Wait });

        foreach (var tool in tools)
        {
            Assert.That(await RunAsync(tool, new { name = "api" }),
                Is.EqualTo(ToolResult.Error(unknown + "These are there: \"web\", \"build\"")));
        }
    }

    [Test]
    public async Task StopProcess_StopsItOnce()
    {
        await RunAsync(_shortStart, new { name = "web", command = Wait });

        Assert.That(await RunAsync(_stop, new { name = "WEB" }),
            Is.EqualTo(ToolResult.Ok("The background process \"web\" was stopped.")));
        Assert.That(_manager.Find("web")!.Status, Is.EqualTo(new ProcessStatus(ProcessState.Ended, WasStopped: true)));
        Assert.That(await RunAsync(_stop, new { name = "web" }),
            Is.EqualTo(ToolResult.Ok("The background process \"web\" had already ended.")));
        Assert.That(_followed, Is.EqualTo(new[] { "web", "-web", "-web" }));
    }

    private void WaitForOutput(string name, string text) =>
        Assert.That(() => _manager.Find(name)!.ReadOutput().Text, Is.EqualTo(text).After(20_000, 20));
}
