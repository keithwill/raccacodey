using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.IntegrationTests.Commands;
using Raccacodey.Agent.IntegrationTests.Storage;

namespace Raccacodey.Agent.IntegrationTests.Processes;

/// <summary>The names, the list and closing, with real processes in the automatic shell.
/// <see cref="BackgroundProcessTests"/> has what depends on the shell.</summary>
public class ProcessManagerTests
{
    /// <summary>Goes on until it is stopped, because it gets no input.</summary>
    private static readonly string Wait = OperatingSystem.IsWindows() ? "findstr x" : "grep x";

    private static readonly Shell Shell = new ShellResolver().Resolve(null);

    private TemporaryFolder _data = null!;
    private TemporaryFolder _folder = null!;
    private ProcessManager _manager = null!;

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

    private string OutputFolder => Path.Combine(_data.Path, "processes");

    [Test]
    public async Task SameCommand_ReturnsTheRunningProcess([Values("web", "WEB")] string name)
    {
        var first = await StartAsync("web", Wait);
        Assert.That(first.WasRunning, Is.False);

        var expected = new ProcessStart(first.Process, WasRunning: true);
        Assert.That(_manager.Check(name, Wait, _folder.Path), Is.EqualTo(expected));
        Assert.That(await StartAsync(name, Wait), Is.EqualTo(expected));
        Assert.That(_manager.Processes, Is.EqualTo(new[] { first.Process }));
    }

    [Test]
    public async Task NameOfAnotherCommand_IsAnError([Values("web", "WEB")] string name)
    {
        var first = await StartAsync("web", Wait);

        var second = await StartAsync(name, Wait + "y");

        Assert.That(second, Is.EqualTo(new ProcessStart(null, Error:
            $"The name \"web\" is in use. It runs this command in {_folder.Path.Replace('\\', '/')}: {Wait}\n"
            + "Choose another name, or stop that process first.")));
        Assert.That(_manager.Check(name, Wait + "y", _folder.Path), Is.EqualTo(second));
        Assert.That(_manager.Processes, Is.EqualTo(new[] { first.Process }));
        Assert.That(first.Process!.Status.State, Is.EqualTo(ProcessState.Running));
    }

    [Test]
    public async Task LongCommand_IsShortenedInTheError()
    {
        await StartAsync("web", $"{Wait}\n# {new string('a', 296 - Wait.Length)}\U0001F99D{new string('b', 5_000)}");

        var second = await StartAsync("web", Wait);

        // Without the first half of the emoji.
        Assert.That(second.Error, Does.Contain($": {Wait} # {new string('a', 296 - Wait.Length)}…\nChoose"));
    }

    [Test]
    public async Task SameCommandInAnotherDirectory_IsAnError()
    {
        await StartAsync("web", Wait);

        var second = await _manager.StartAsync("web", Wait, _data.Path, Shell, CancellationToken.None);

        Assert.That(second.Process, Is.Null);
        Assert.That(second.Error, Does.StartWith("The name \"web\" is in use."));
        Assert.That(_manager.Processes, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task StartsAtOnce_OnlyOneStarts()
    {
        var starts = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(i => Task.Run(() => StartAsync(i % 2 == 0 ? "web" : "Web", Wait))));

        var process = _manager.Processes.Single();
        Assert.That(starts.Select(start => start.Process), Is.All.SameAs(process));
        Assert.That(starts.Count(start => !start.WasRunning), Is.EqualTo(1));
    }

    [Test]
    public async Task NameIsFreeAfterTheProcessHasEnded()
    {
        var first = (await StartAsync("web", "echo one")).Process!;
        WaitForEnd(first);
        Assert.That(_manager.Processes, Is.EqualTo(new[] { first }), "It stays in the list");
        Assert.That(_manager.Check("web", "echo two", _folder.Path), Is.Null);

        var second = (await StartAsync("Web", "echo two")).Process!;
        WaitForEnd(second);

        Assert.That(_manager.Processes, Is.EqualTo(new[] { second }));
        Assert.That(_manager.Find("web"), Is.SameAs(second));
        Assert.That(second.Id, Is.Not.EqualTo(first.Id));
        Assert.That(second.ReadOutput().Text, Is.EqualTo("two"));
        Assert.That(first.ReadOutput().Text, Is.EqualTo("one"));
        Assert.That(await _manager.RestartAsync(first), Is.EqualTo("Another process has taken the name \"web\"."));
        Assert.That(first.Status.State, Is.EqualTo(ProcessState.Ended));
    }

    [Test]
    public async Task StatusById_IsAlsoKnownAfterAnotherProcessHasTheName()
    {
        var first = (await StartAsync("web", "exit 3")).Process!;
        WaitForEnd(first);
        var second = (await StartAsync("web", "exit 4")).Process!;
        WaitForEnd(second);
        var third = (await StartAsync("web", Wait)).Process!;

        Assert.That(_manager.GetStatus(first.Id), Is.EqualTo(new ProcessStatus(ProcessState.Ended, 3)));
        Assert.That(_manager.GetStatus(second.Id), Is.EqualTo(new ProcessStatus(ProcessState.Ended, 4)));
        Assert.That(_manager.GetStatus(third.Id), Is.EqualTo(new ProcessStatus(ProcessState.Running)));
        Assert.That(_manager.GetStatus(Guid.NewGuid()), Is.Null);
        Assert.That(_manager.Processes, Is.EqualTo(new[] { third }));
    }

    [Test]
    public async Task StartThatFails_LeavesTheEndedProcessInTheList()
    {
        var process = (await StartAsync("web", "echo one")).Process!;
        WaitForEnd(process);

        var start = await _manager.StartAsync(
            "web", "echo two", Path.Combine(_folder.Path, "gone"), Shell, CancellationToken.None);

        Assert.That(start.Error, Does.StartWith("The command couldn't be started: "));
        Assert.That(_manager.Processes, Is.EqualTo(new[] { process }));
    }

    [TestCase("", "The name is empty.")]
    [TestCase(" ", "The name is empty.")]
    [TestCase("a\nb", "The name has a line break or another control character in it.")]
    [TestCase("1234567890123456789012345678901234567890123456789012345678901", "The name is longer than 60 characters.")]
    public async Task NamesThatAreNotValid(string name, string error)
    {
        var expected = new ProcessStart(null, Error: error);

        Assert.That(_manager.Check(name, Wait, _folder.Path), Is.EqualTo(expected));
        Assert.That(await StartAsync(name, Wait), Is.EqualTo(expected));
        Assert.That(_manager.Processes, Is.Empty);
    }

    [TestCase("123456789012345678901234567890123456789012345678901234567890")]
    [TestCase("日本 😀: a/b")]
    public async Task NamesThatAreValid(string name)
    {
        var start = await StartAsync(name, "echo hello");

        WaitForEnd(start.Process!);
        Assert.That(start.Process!.Name, Is.EqualTo(name));
        Assert.That(start.Process.ReadOutput().Files, Has.Count.EqualTo(1));
    }

    [Test]
    public void CancelledStart_StartsNothing()
    {
        Assert.That(
            async () => await _manager.StartAsync("web", Wait, _folder.Path, Shell, new CancellationToken(true)),
            Throws.InstanceOf<OperationCanceledException>());
        Assert.That(_manager.Processes, Is.Empty);
    }

    [Test]
    public async Task List_HasRunningOnesFirstAndThenTheNewest()
    {
        var ended = (await StartAsync("ended", "echo a")).Process!;
        var oldest = (await StartAsync("oldest", Wait)).Process!;
        var newest = (await StartAsync("newest", Wait)).Process!;
        var endedLast = (await StartAsync("ended last", "echo a")).Process!;
        WaitForEnd(ended);
        WaitForEnd(endedLast);
        Assert.That(_manager.Processes, Is.EqualTo(new[] { newest, oldest, endedLast, ended }));

        await _manager.RestartAsync(oldest);

        Assert.That(_manager.Processes, Is.EqualTo(new[] { oldest, newest, endedLast, ended }));
    }

    [Test]
    public async Task Changed_IsRaisedForStatesAndOutput()
    {
        var seen = new List<string>();
        _manager.Changed += () =>
        {
            foreach (var process in _manager.Processes)
            {
                lock (seen) seen.Add($"{process.Status.State} {process.ReadOutput().Text}");
            }
        };

        var process = (await StartAsync("web", $"echo hello; {Wait}")).Process!;
        Assert.That(Seen, Does.Contain("Running ").Or.Contain("Running hello"));
        Assert.That(Seen, Does.Contain("Running hello").After(20_000, 20));
        await _manager.StopAsync(process);
        Assert.That(Seen, Does.Contain("Ended hello"));

        string[] Seen()
        {
            lock (seen) return [.. seen];
        }
    }

    [Platform("Win", Reason = "The programs are only found there.")]
    [Test]
    public async Task StopAll_StopsEverythingForGood()
    {
        using var programs = new SlowPrograms(Shell.IsPowerShell);
        var ended = (await StartAsync("ended", "exit 3")).Process!;
        var leftRunning = (await StartAsync("left", programs.LeaveBehind)).Process!;
        var running = (await StartAsync("one", programs.Wait)).Process!;
        await StartAsync("two", $"{programs.LeaveBehind}; {programs.Wait}");
        WaitForEnd(ended);
        Assert.That(() => leftRunning.Status.State, Is.EqualTo(ProcessState.LeftRunning).After(20_000, 20));
        programs.WaitForRunning(4);

        await _manager.StopAllAsync();

        Assert.That(programs.FindRunning(), Is.Empty);
        Assert.That(_manager.Processes.Select(process => process.Status.State), Is.All.EqualTo(ProcessState.Ended));
        Assert.That(_manager.Processes.Count(process => process.Status.WasStopped), Is.EqualTo(3));
        Assert.That(ended.Status.ExitCode, Is.EqualTo(3));

        var closing = new ProcessStart(null, Error: "Raccacodey is closing.");
        Assert.That(await StartAsync("three", Wait), Is.EqualTo(closing));
        Assert.That(await StartAsync("one", programs.Wait), Is.EqualTo(closing));
        Assert.That(await _manager.RestartAsync(running), Is.EqualTo(closing.Error));
        Assert.That(_manager.Processes, Has.Count.EqualTo(4));
        Assert.That(_manager.StopAllAsync, Throws.Nothing, "A second time");
    }

    [Test]
    public async Task StopAll_DuringStartsAndRestarts()
    {
        var restarted = (await StartAsync("restarted", Wait)).Process!;
        var changes = Enumerable.Range(0, 5).Select(i => Task.Run(() => StartAsync($"web {i}", Wait)))
            .Append<Task>(_manager.RestartAsync(restarted))
            .ToArray();
        // Without a pause, so that the next one is just being started.
        Assert.That(SpinWait.SpinUntil(() => _manager.Processes.Count > 1, 20_000), Is.True);

        await _manager.StopAllAsync();

        await Task.WhenAll(changes);
        Assert.That(_manager.Processes.Select(process => process.Status.State), Is.All.EqualTo(ProcessState.Ended));
    }

    [Test]
    public void OutputOfTheLastRunIsRemoved()
    {
        var old = _data.WriteFile("processes/web-1.txt", "old");
        var other = _data.WriteFile("settings.json", "{}");

        _ = new ProcessManager(new AppPaths(_data.Path));

        Assert.That(File.Exists(old), Is.False);
        Assert.That(File.Exists(other), Is.True);
    }

    [Platform("Win", Reason = "Elsewhere an open file can be deleted.")]
    [Test]
    public async Task OutputThatIsInUse_IsLeft()
    {
        var used = _data.WriteFile("processes/web-1.txt", "old");
        var old = _data.WriteFile("processes/web-2.txt", "old");
        using var reader = new FileStream(used, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        _manager = new ProcessManager(new AppPaths(_data.Path));

        Assert.That(Directory.GetFiles(OutputFolder), Is.EqualTo(new[] { used }));
        var process = (await StartAsync("web", "echo hello")).Process!;
        WaitForEnd(process);
        Assert.That(process.ReadOutput().Files, Is.EqualTo(new[] { old }), "The next number that is free");
    }

    private Task<ProcessStart> StartAsync(string name, string command) =>
        _manager.StartAsync(name, command, _folder.Path, Shell, CancellationToken.None);

    private static void WaitForEnd(BackgroundProcess process) =>
        Assert.That(() => process.Status.State, Is.EqualTo(ProcessState.Ended).After(20_000, 20));
}
