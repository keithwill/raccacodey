using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.IntegrationTests.Commands;
using Raccacodey.Agent.IntegrationTests.Storage;

namespace Raccacodey.Agent.IntegrationTests.Processes;

/// <summary>Runs real processes in each shell that is installed.</summary>
[TestFixture(ShellKind.Pwsh)]
[TestFixture(ShellKind.WindowsPowerShell)]
[TestFixture(ShellKind.GitBash)]
[TestFixture(ShellKind.Bash)]
[TestFixture(ShellKind.Sh)]
public class BackgroundProcessTests(ShellKind kind)
{
    private static readonly ProcessStatus Running = new(ProcessState.Running);
    private static readonly ProcessStatus Stopped = new(ProcessState.Ended, WasStopped: true);

    private Shell _shell = null!;
    private TemporaryFolder _data = null!;
    private TemporaryFolder _folder = null!;
    private ProcessManager _manager = null!;

    [OneTimeSetUp]
    public void FindShell()
    {
        _shell = new ShellResolver().Resolve(kind);
        if (_shell.Kind != kind) Assert.Ignore($"{kind} isn't offered here.");
    }

    [SetUp]
    public void SetUp()
    {
        _data = new TemporaryFolder();
        _folder = new TemporaryFolder();
        _manager = new ProcessManager(new AppPaths(_data.Path));
    }

    [TearDown]
    public async Task TearDown()
    {
        await _manager.StopAllAsync();
        _folder.Dispose();
        _data.Dispose();
    }

    /// <summary>Waits for input, which it never gets.</summary>
    private string ReadInput => OperatingSystem.IsWindows() && _shell.IsPowerShell ? "findstr x" : "grep x";

    [TestCase(0)]
    [TestCase(3)]
    public async Task OutputAndExitCode(int exitCode)
    {
        _folder.WriteFile("a.txt", "from the file");

        var process = await StartAsync($"cat a.txt; exit {exitCode}");

        Assert.That(process.Started, Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromSeconds(20)));
        WaitForStatus(process, new ProcessStatus(ProcessState.Ended, exitCode));
        Assert.That(process.ReadOutput().Text, Is.EqualTo("from the file"));
        Assert.That(File.ReadAllText(OutputPath(1)), Is.EqualTo("from the file\n"));
        Assert.That(await _manager.StopAsync(process), Is.False);
        Assert.That(process.Status.WasStopped, Is.False);
    }

    [Test]
    public async Task InputStaysOpen()
    {
        var process = await StartAsync($"echo started; {ReadInput}; echo done");
        WaitForOutput(process, "started");

        await Task.Delay(1_000);

        Assert.That(process.Status, Is.EqualTo(Running));
        Assert.That(process.ReadOutput().Text, Is.EqualTo("started"));
    }

    /// <summary>Git Bash gets it through the input, which then has to be closed.</summary>
    [Test]
    public async Task LongCommand()
    {
        var command = kind == ShellKind.GitBash ? $"{ReadInput}; echo done; exit 3" : "echo done; exit 3";

        var process = await StartAsync($"{command} # {new string('x', 10_000)}");

        WaitForStatus(process, new ProcessStatus(ProcessState.Ended, 3));
        Assert.That(process.ReadOutput().Text, Is.EqualTo("done"));
    }

    [Platform("Win", Reason = "Elsewhere a process that has lost its parent isn't found.")]
    [Test]
    public async Task Stop_EndsEverything()
    {
        using var programs = new SlowPrograms(_shell.IsPowerShell);
        var process = await StartAsync($"echo started; {programs.LeaveBehind}; {programs.Wait}; echo x");
        programs.WaitForRunning(2);
        Assert.That(process.Status, Is.EqualTo(Running));

        var wasStopped = await _manager.StopAsync(process);

        Assert.That(wasStopped, Is.True);
        Assert.That(process.Status, Is.EqualTo(Stopped));
        Assert.That(programs.FindRunning(), Is.Empty);
        Assert.That(process.ReadOutput().Text, Is.EqualTo("started"));
        Assert.That(await _manager.StopAsync(process), Is.False, "A second time");
        Assert.That(process.Status, Is.EqualTo(Stopped));
        Assert.That(_manager.Processes, Is.EqualTo(new[] { process }));
    }

    [Test]
    public async Task Restart_KeepsTheProcess()
    {
        var process = await StartAsync($"echo started; {ReadInput}");
        var (id, started) = (process.Id, process.Started);
        WaitForOutput(process, "started");

        Assert.That(await _manager.RestartAsync(process), Is.Null, "While it runs");
        Assert.That(process.Status, Is.EqualTo(Running));
        WaitForOutput(process, "started");
        Assert.That(process.ReadOutput().Files, Is.EqualTo(new[] { OutputPath(2) }));

        await _manager.StopAsync(process);
        Assert.That(await _manager.RestartAsync(process), Is.Null, "After it has ended");
        Assert.That(process.Status, Is.EqualTo(Running));
        WaitForOutput(process, "started");

        Assert.That(process.Id, Is.EqualTo(id));
        Assert.That(process.Started, Is.GreaterThan(started));
        Assert.That(_manager.Processes, Is.EqualTo(new[] { process }));
    }

    [Test]
    public async Task RestartThatFails_LeavesTheProcessInTheList()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder.Path, "sub")).FullName;
        var process = await StartAsync("echo hello; exit 3", folder);
        var ended = new ProcessStatus(ProcessState.Ended, 3);
        WaitForStatus(process, ended);
        Directory.Delete(folder);

        Assert.That(await _manager.RestartAsync(process), Does.StartWith("The command couldn't be started: "));

        Assert.That(process.Status, Is.EqualTo(ended));
        Assert.That(process.ReadOutput().Text, Is.EqualTo("hello"));
        Assert.That(_manager.Processes, Is.EqualTo(new[] { process }));

        // It can be tried again.
        Directory.CreateDirectory(folder);
        Assert.That(await _manager.RestartAsync(process), Is.Null);
        WaitForStatus(process, ended);
    }

    [Test]
    public async Task ShellThatCannotBeStarted()
    {
        var gone = _shell with { Path = Path.Combine(_folder.Path, "gone") };

        var start = await _manager.StartAsync("web", "echo a", _folder.Path, gone, CancellationToken.None);

        Assert.That(start.Process, Is.Null);
        Assert.That(start.Error, Does.StartWith("The command couldn't be started: "));
        Assert.That(_manager.Processes, Is.Empty);
    }

    [Platform("Win", Reason = "The programs are only found there.")]
    [Test]
    public async Task ProgramThatOutlivesTheShell()
    {
        using var programs = new SlowPrograms(_shell.IsPowerShell);
        var command = $"{programs.LeaveBehind}; echo done; exit 3";
        var leftRunning = new ProcessStatus(ProcessState.LeftRunning, 3);

        var first = await StartAsync(command);
        WaitForStatus(first, leftRunning);
        programs.WaitForRunning(1);

        // Also with the same command, it makes way for a new start.
        var second = await StartAsync(command);
        Assert.That(second, Is.Not.SameAs(first));
        Assert.That(first.Status, Is.EqualTo(Stopped));
        Assert.That(_manager.GetStatus(first.Id), Is.EqualTo(Stopped));
        Assert.That(_manager.Processes, Is.EqualTo(new[] { second }));
        WaitForStatus(second, leftRunning);
        programs.WaitForRunning(1);

        Assert.That(await _manager.StopAsync(second), Is.True);
        Assert.That(second.Status, Is.EqualTo(Stopped));
        Assert.That(programs.FindRunning(), Is.Empty);
    }

    [Platform("Win", Reason = "The programs are only found there.")]
    [Test]
    public async Task ProgramThatOutlivesTheShell_EndsByItself()
    {
        using var programs = new SlowPrograms(_shell.IsPowerShell);
        var process = await StartAsync($"{programs.LeaveBehind}; echo done; exit 3");
        WaitForStatus(process, new ProcessStatus(ProcessState.LeftRunning, 3));
        programs.WaitForRunning(1);

        // It doesn't matter how it ends.
        programs.EndAll();

        WaitForStatus(process, new ProcessStatus(ProcessState.Ended, 3));
        Assert.That(process.ReadOutput().Text, Is.EqualTo("done"));
    }

    [Platform("Win", Reason = "The program is only there.")]
    [Test]
    public async Task ProgramWithAWindow()
    {
        using var programs = new SlowPrograms(_shell.IsPowerShell);
        // Git Bash waits for it.
        var expected = _shell.IsPowerShell ? new ProcessStatus(ProcessState.LeftRunning, 0) : Running;

        var first = await StartAsync(programs.Window);
        programs.WaitForRunning(1);
        WaitForStatus(first, expected);

        Assert.That(await _manager.StopAsync(first), Is.True);
        Assert.That(first.Status, Is.EqualTo(Stopped));
        Assert.That(programs.FindRunning(), Is.Empty);

        var second = await StartAsync(programs.Window);
        programs.WaitForRunning(1);
        WaitForStatus(second, expected);
    }

    private async Task<BackgroundProcess> StartAsync(string command, string? folder = null)
    {
        var start = await _manager.StartAsync(
            "web", command, folder ?? _folder.Path, _shell, CancellationToken.None);
        Assert.That(start.Error, Is.Null);
        Assert.That(start.WasRunning, Is.False);
        return start.Process!;
    }

    private string OutputPath(int number) => Path.Combine(_data.Path, "processes", $"web-{number}.txt");

    private static void WaitForStatus(BackgroundProcess process, ProcessStatus status) =>
        Assert.That(() => process.Status, Is.EqualTo(status).After(20_000, 20));

    private static void WaitForOutput(BackgroundProcess process, string text) =>
        Assert.That(() => process.ReadOutput().Text, Is.EqualTo(text).After(20_000, 20));
}
