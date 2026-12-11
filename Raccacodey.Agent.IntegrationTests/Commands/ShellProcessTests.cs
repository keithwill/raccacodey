using System.Diagnostics;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.IntegrationTests.Storage;

namespace Raccacodey.Agent.IntegrationTests.Commands;

/// <summary>Runs real commands in each shell that is installed, with the input left open. The tests of
/// <see cref="CommandRunner"/> have the rest.</summary>
[TestFixture(ShellKind.Pwsh)]
[TestFixture(ShellKind.WindowsPowerShell)]
[TestFixture(ShellKind.GitBash)]
[TestFixture(ShellKind.Bash)]
[TestFixture(ShellKind.Sh)]
public class ShellProcessTests(ShellKind kind)
{
    private Shell _shell = null!;
    private TemporaryFolder _folder = null!;

    [OneTimeSetUp]
    public void FindShell()
    {
        _shell = new ShellResolver().Resolve(kind);
        if (_shell.Kind != kind) Assert.Ignore($"{kind} isn't offered here.");
    }

    [SetUp]
    public void SetUp() => _folder = new TemporaryFolder();

    [TearDown]
    public void TearDown() => _folder.Dispose();

    [Test]
    public async Task InputStaysOpen_AndTheShellEndsWithoutIt()
    {
        var (exitCode, output) = await RunAsync("echo hello; exit 3", _ => { });

        Assert.That(exitCode, Is.EqualTo(3));
        Assert.That(output, Is.EqualTo("hello"));
    }

    [Test]
    public async Task InputStaysOpen_ForAProgramThatReadsIt()
    {
        var program = OperatingSystem.IsWindows() && _shell.IsPowerShell ? "findstr x" : "grep x";

        var (exitCode, output) = await RunAsync($"echo started; {program}; echo done; exit 3", process =>
        {
            Assert.That(process.WaitForExit(1_000), Is.False);
            process.StandardInput.Close();
        });

        Assert.That(exitCode, Is.EqualTo(3));
        Assert.That(output, Is.EqualTo("started\ndone"));
    }

    /// <summary>Git Bash gets it through the input.</summary>
    [Test]
    public async Task LongCommand()
    {
        var (exitCode, output) = await RunAsync($"echo hello; exit 3 # {new string('x', 10_000)}", _ => { });

        Assert.That(exitCode, Is.EqualTo(3));
        Assert.That(output, Is.EqualTo("hello"));
    }

    /// <param name="whenStarted">Is called once there is output.</param>
    private async Task<(int ExitCode, string Output)> RunAsync(string command, Action<Process> whenStarted)
    {
        using var process = ShellProcess.Start(_shell, command, _folder.Path);
        using var group = ProcessGroup.Attach(process, endsWithApp: true);
        ShellProcess.SendInput(process, _shell, command, staysOpen: true);

        var output = new ProcessOutput(Path.Combine(_folder.Path, "processes"), "test");
        try
        {
            var reading = Task.WhenAll(
                ShellProcess.ReadAsync(process.StandardOutput.BaseStream, output.AddStream()),
                ShellProcess.ReadAsync(process.StandardError.BaseStream, output.AddStream()));
            Assert.That(() => output.Read().Text, Is.Not.Empty.After(20_000, 20));
            whenStarted(process);

            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            await reading.WaitAsync(TimeSpan.FromSeconds(20));
            return (process.ExitCode, output.Read().Text);
        }
        finally
        {
            group.Kill();
            // The folder can't be removed while it runs there.
            process.WaitForExit(5_000);
            output.Complete();
        }
    }
}
