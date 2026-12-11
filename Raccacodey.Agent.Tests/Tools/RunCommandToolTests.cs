using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Tests.Tools;

/// <summary>The tool without a chat. What it asks is tested in <c>ChatCommandTests</c>.</summary>
public class RunCommandToolTests : ToolTests
{
    private readonly RunCommandTool _tool = new();
    private Approver _approver = null!;
    private Shell _shell = null!;

    [SetUp]
    public void SetUp()
    {
        _approver = new Approver();
        _shell = new ShellResolver().Resolve(null);
    }

    private string ScratchFolder => Path.Combine(OuterFolder, "scratch");

    private protected override ToolContext CreateContext() =>
        new(WorkingFolder, ScratchFolder, Files, _shell, _approver, _ => { });

    [Test]
    public async Task Success_HasTheExitCodeAndTheOutput()
    {
        var result = await RunAsync(_tool, new { command = "echo hello", prefixes = new[] { "echo" } });

        Assert.That(result, Is.EqualTo(ToolResult.Ok("Exit code: 0\nhello")));
        Assert.That(_approver.Asked, Is.EqualTo(new[] { ("run_command", "echo hello", WorkingFolder, "echo") }));
    }

    [Test]
    public async Task NoOutput_IsSaid()
    {
        Assert.That(await RunAsync(_tool, new { command = "exit 0" }), Is.EqualTo(ToolResult.Ok("Exit code: 0\n(no output)")));
    }

    [Test]
    public async Task Failure_IsAnErrorWithItsCode()
    {
        var result = await RunAsync(_tool, new { command = "echo hello; exit 3" });

        Assert.That(result, Is.EqualTo(ToolResult.Error("Exit code: 3\nhello")));
    }

    [Test]
    public async Task FailureWithoutOutputInPowerShell7_MentionsAMissingQuote()
    {
        if (_shell.Kind != ShellKind.Pwsh) Assert.Ignore("PowerShell 7 isn't the automatic shell here.");

        var result = await RunAsync(_tool, new { command = "echo \"a" });

        Assert.That(result, Is.EqualTo(ToolResult.Error(
            "Exit code: 1\n(no output)\nPowerShell also says nothing when a quote or bracket is missing.")));
    }

    [Test]
    public async Task Timeout_IsAnErrorWithTheOutputSoFar()
    {
        var result = await RunAsync(_tool, new { command = LongCommand, timeout_seconds = 4 });

        Assert.That(result, Is.EqualTo(ToolResult.Error(
            "The command was stopped, because it took longer than 4 seconds.\nstarted")));
    }

    [Test]
    public async Task WorkingDirectory_CanBeRelativeAndOutsideTheWorkingFolder()
    {
        WriteFile("sub/a.txt", "inside");
        WriteFile("../other/a.txt", "outside");

        var inside = await RunAsync(_tool, new { command = "cat a.txt", working_directory = "sub" });
        var outside = await RunAsync(_tool, new { command = "cat a.txt", working_directory = "../other" });

        Assert.That(inside.Content, Is.EqualTo("Exit code: 0\ninside"));
        Assert.That(outside.Content, Is.EqualTo("Exit code: 0\noutside"));
        Assert.That(_approver.Asked.Select(asked => asked.Directory),
            Is.EqualTo(new[] { Path.Combine(WorkingFolder, "sub"), Path.Combine(OuterFolder, "other") }));
    }

    [Test]
    public async Task MissingWorkingDirectory_IsAnErrorBeforeAsking()
    {
        var result = await RunAsync(_tool, new { command = "echo hello", working_directory = "gone" });

        Assert.That(result, Is.EqualTo(ToolResult.Error($"Directory not found: {Slashes(WorkingFolder)}/gone")));
        Assert.That(_approver.Asked, Is.Empty);
    }

    /// <summary>The shell would run only what comes before it.</summary>
    [Test]
    public async Task NulCharacter_IsAnErrorBeforeAsking()
    {
        // Not test cases, because those with such a character in them are never run.
        foreach (var command in new[] { "mkdir made\0", "mkdir made; echo '\0'", "\0mkdir made" })
        {
            var result = await RunAsync(_tool, new { command });
            Assert.That(result.IsError, Is.True);
            Assert.That(result.Content, Does.StartWith("The command has a NUL character"));
        }

        Assert.That(_approver.Asked, Is.Empty);
        Assert.That(Directory.EnumerateFileSystemEntries(WorkingFolder), Is.Empty);
    }

    [Test]
    public async Task UnusableArguments_AreErrorsBeforeAsking()
    {
        var errors = new[]
        {
            await RunAsync(_tool, new { }),
            await RunAsync(_tool, new { command = " " }),
            await RunAsync(_tool, new { command = "echo a", prefixes = new[] { 1 } }),
            await RunAsync(_tool, new { command = "echo a", timeout_seconds = "soon" }),
        };

        Assert.That(errors.Select(result => result.IsError), Is.All.True);
        Assert.That(errors.Select(result => result.Content), Is.EqualTo(new[]
        {
            "Missing required argument 'command'.",
            "The command is empty.",
            "Argument 'prefixes' must be a list of strings.",
            "Argument 'timeout_seconds' must be a whole number.",
        }));
        Assert.That(_approver.Asked, Is.Empty);
    }

    [Test]
    public async Task SinglePrefix_CanBeAString()
    {
        await RunAsync(_tool, new { command = "echo a", prefixes = "echo" });

        Assert.That(_approver.Asked.Single().Suggestions, Is.EqualTo("echo"));
    }

    [Test]
    public async Task RefusedCommand_DoesNotRun()
    {
        _approver.Refusal = "No.";

        Assert.That(await RunAsync(_tool, new { command = "mkdir made" }), Is.EqualTo(ToolResult.Error("No.")));
        Assert.That(Directory.EnumerateFileSystemEntries(WorkingFolder), Is.Empty);
    }

    [Test]
    public async Task ShellThatCannotBeStarted_IsAnError()
    {
        _shell = _shell with { Path = Path.Combine(OuterFolder, "gone") };

        var result = await RunAsync(_tool, new { command = "echo a" });

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.StartWith("The command couldn't be started: "));
    }

    /// <summary>Writes "started", and then goes on for a minute unless it is killed.</summary>
    internal static string LongCommand =>
        OperatingSystem.IsWindows() ? "echo started; ping -n 60 127.0.0.1 > $null" : "echo started; sleep 60";

    private sealed class Approver : ICommandApprover
    {
        public string? Refusal { get; set; }

        public List<(string Tool, string Command, string Directory, string Suggestions)> Asked { get; } = [];

        public Task<string?> ApproveAsync(
            string toolName, string command, string workingDirectory, IReadOnlyList<string> suggestions,
            CancellationToken cancellationToken)
        {
            Asked.Add((toolName, command, workingDirectory, string.Join(", ", suggestions)));
            return Task.FromResult(Refusal);
        }
    }
}
