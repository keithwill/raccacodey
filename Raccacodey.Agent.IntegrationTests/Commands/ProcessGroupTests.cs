using System.Diagnostics;
using Raccacodey.Agent.Commands;

namespace Raccacodey.Agent.IntegrationTests.Commands;

/// <summary>Runs real commands in each shell that is installed on Windows.</summary>
[TestFixture(ShellKind.Pwsh)]
[TestFixture(ShellKind.WindowsPowerShell)]
[TestFixture(ShellKind.GitBash)]
[Platform("Win", Reason = "Elsewhere there is only the process tree.")]
public class ProcessGroupTests(ShellKind kind)
{
    private Shell _shell = null!;
    private SlowPrograms _programs = null!;

    [OneTimeSetUp]
    public void FindShell()
    {
        _shell = new ShellResolver().Resolve(kind);
        if (_shell.Kind != kind) Assert.Ignore($"{kind} isn't offered here.");
    }

    [SetUp]
    public void SetUp() => _programs = new SlowPrograms(_shell.IsPowerShell);

    [TearDown]
    public void TearDown() => _programs.Dispose();

    [Test]
    public void HasRunning_WhileTheShellRuns()
    {
        using var process = Start("exit 3");
        using var group = ProcessGroup.Attach(process, endsWithApp: false);
        Assert.That(group.HasRunning, Is.True);

        process.StandardInput.Close();
        process.WaitForExit();

        Assert.That(() => group.HasRunning, Is.False.After(5_000, 20));
        Assert.That(process.ExitCode, Is.EqualTo(3));
    }

    [Test]
    public void Kill_EndsWhatTheShellLeftBehind()
    {
        using var process = Start(_programs.LeaveBehind);
        using var group = ProcessGroup.Attach(process, endsWithApp: false);
        process.StandardInput.Close();
        process.WaitForExit();
        _programs.WaitForRunning(1);
        Assert.That(group.HasRunning, Is.True);

        group.Kill();

        Assert.That(() => group.HasRunning, Is.False.After(5_000, 20));
        Assert.That(_programs.FindRunning(), Is.Empty);
        Assert.That(group.Kill, Throws.Nothing, "With nothing left");
    }

    [Test]
    public void Dispose_EndsEverythingOnlyIfItEndsWithTheApp([Values] bool endsWithApp)
    {
        using var process = Start($"{_programs.LeaveBehind}; {_programs.Wait}");
        var group = ProcessGroup.Attach(process, endsWithApp);
        process.StandardInput.Close();
        _programs.WaitForRunning(2);

        group.Dispose();

        if (endsWithApp)
        {
            Assert.That(process.WaitForExit(5_000), Is.True);
            _programs.WaitForRunning(0);
        }
        else
        {
            Assert.That(process.WaitForExit(1_000), Is.False);
            Assert.That(_programs.FindRunning(), Has.Length.EqualTo(2));
        }
    }

    [Test]
    public void ProcessThatHasEnded()
    {
        using var process = Start("exit 3");
        process.StandardInput.Close();
        process.WaitForExit();

        using var group = ProcessGroup.Attach(process, endsWithApp: true);

        Assert.That(group.HasRunning, Is.Null);
        Assert.That(group.Kill, Throws.Nothing);
    }

    /// <summary>Starts the shell. The command only runs once its input is closed, so that the process can be
    /// put in a group before.</summary>
    private Process Start(string command)
    {
        var start = new ProcessStartInfo(_shell.Path) { RedirectStandardInput = true, CreateNoWindow = true };
        string[] arguments = _shell.IsPowerShell
            ? ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", $"[void][Console]::In.ReadToEnd(); {command}"]
            : ["-c", $"read -r; {command}"];
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start)!;
    }
}
