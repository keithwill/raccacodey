using System.ComponentModel;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.IntegrationTests.Storage;

namespace Raccacodey.Agent.IntegrationTests.Commands;

/// <summary>Runs real commands in each shell that is installed.</summary>
[TestFixture(ShellKind.Pwsh)]
[TestFixture(ShellKind.WindowsPowerShell)]
[TestFixture(ShellKind.GitBash)]
[TestFixture(ShellKind.Bash)]
[TestFixture(ShellKind.Sh)]
public class CommandRunnerTests(ShellKind kind)
{
    private static readonly ShellResolver Shells = new();

    private Shell _shell = null!;
    private TemporaryFolder _folder = null!;

    private bool IsPowerShell => _shell.IsPowerShell;

    [OneTimeSetUp]
    public void FindShell()
    {
        _shell = Shells.Resolve(kind);
        if (_shell.Kind != kind) Assert.Ignore($"{kind} isn't offered here.");
    }

    [SetUp]
    public void SetUp() => _folder = new TemporaryFolder();

    [TearDown]
    public void TearDown() => _folder.Dispose();

    /// <summary>A program that fails with 7.</summary>
    private string Exit7 => OperatingSystem.IsWindows() && IsPowerShell ? "cmd /c exit 7" : "sh -c 'exit 7'";

    [Test]
    public async Task Success()
    {
        var result = await RunAsync("echo hello");

        Assert.That(result, Is.EqualTo(new CommandResult(0, "hello", IsStillWriting: false)));
        Assert.That(result.TimedOut, Is.False);
    }

    [Test]
    public async Task RunsInTheWorkingDirectory()
    {
        _folder.WriteFile("a.txt", "from the file");

        Assert.That((await RunAsync("cat a.txt")).Output, Is.EqualTo("from the file"));
    }

    [Test]
    public async Task ExitCode()
    {
        Assert.That((await RunAsync(Exit7)).ExitCode, Is.EqualTo(7));
        Assert.That((await RunAsync("exit 7")).ExitCode, Is.EqualTo(7));
    }

    [Test]
    public async Task ExitCode_ThroughAFilter()
    {
        if (IsPowerShell)
        {
            var command = OperatingSystem.IsWindows()
                ? "cmd /c 'echo found& exit 7' | Select-String found"
                : "sh -c 'echo found; exit 7' | Select-String found";
            var result = await RunAsync(command);
            Assert.That(result.ExitCode, Is.EqualTo(7));
            Assert.That(result.Output, Does.Contain("found"));
        }
        else
        {
            // The code of a pipe is that of its last program, which is how these shells work.
            var result = await RunAsync("sh -c 'echo found; exit 7' | grep found");
            Assert.That(result, Is.EqualTo(new CommandResult(0, "found", IsStillWriting: false)));
        }
    }

    [Test]
    public async Task FailureFollowedByASuccess()
    {
        Assert.That(
            await RunAsync(Exit7 + "; echo ok"), Is.EqualTo(new CommandResult(0, "ok", IsStillWriting: false)));
    }

    [Test]
    public async Task TextThatIsNotAscii()
    {
        Assert.That((await RunAsync("echo 'é → 日本 😀'")).Output, Is.EqualTo("é → 日本 😀"));
    }

    [Test]
    public async Task BothStreams()
    {
        var result = await RunAsync(IsPowerShell
            ? "[Console]::Out.WriteLine('out'); [Console]::Error.WriteLine('err')"
            : "echo out; echo err >&2");

        Assert.That(result.ExitCode, Is.Zero);
        Assert.That(result.Output.Split('\n'), Is.EquivalentTo(new[] { "out", "err" }));
    }

    [Test]
    public async Task Quotes()
    {
        Assert.That((await RunAsync("""echo "a  'b'" 'c "d"  e'""")).Output.ReplaceLineEndings(" "),
            Is.EqualTo("""a  'b' c "d"  e"""));
    }

    [TestCase(@"\ \\ \\\; \\\\ C:\a\")]
    [TestCase(@""" \"" \\"" """" '""' \")]
    [TestCase(@"' 'a' ''b'' \' `c`")]
    [TestCase("* ? [a-z]* {a,b} ~ @a $HOME %PATH% !! ^")]
    [TestCase("é → 日本 😀 “a” \u00A0\u200B.")]
    [TestCase("\ta  b \n# c\n\n#\td\\\\\n# e")]
    public async Task CommandReachesTheShellUnchanged(string text)
    {
        Assert.That((await RunAsync(Write(text))).Output, Is.EqualTo(text));
    }

    /// <summary>Git Bash gets a command in another way from 8,000 bytes on.</summary>
    [TestCase(900)]
    [TestCase(1_100)]
    [TestCase(3_500)]
    [TestCase(12_000)]
    public async Task LongCommandReachesTheShellUnchanged(int count)
    {
        // Windows allows 32,767 characters in a command line.
        if (IsPowerShell && count > 3_500) Assert.Ignore("Too long for PowerShell.");
        var text = string.Concat(Enumerable.Repeat(@"a\\ 'b' ", count)) + "end";

        var output = (await RunAsync(Write(text))).Output;

        var saved = Path.Combine(_folder.Path, "output", "command-1.txt");
        if (File.Exists(saved)) output = File.ReadAllText(saved).TrimEnd();
        Assert.That(output == text, Is.True);
    }

    [Test]
    public async Task LongCommand_HasItsExitCodeAndNoInput()
    {
        var program = OperatingSystem.IsWindows() && IsPowerShell ? "findstr x" : "grep x";

        var result = await RunAsync($"{program}; echo done; {Exit7} # {new string('x', 10_000)}");

        Assert.That(result, Is.EqualTo(new CommandResult(7, "done", IsStillWriting: false)));
    }

    [Test]
    public async Task OnlyBashReadsItsCommand()
    {
        if (IsPowerShell) Assert.Ignore("These commands are for Bash.");
        _folder.WriteFile("a.txt", "echo wrong");

        Assert.That((await RunAsync(@"echo \\\;echo")).Output, Is.EqualTo(@"\;echo"));
        // Without a space or a double quote.
        Assert.That((await RunAsync("printf${IFS}%s${IFS}'$NO_COLOR'")).Output, Is.EqualTo("$NO_COLOR"));
        // Not the content of the file.
        Assert.That((await RunAsync("@a.txt")).Output, Does.Contain("@a.txt").And.Not.Contain("wrong"));
        Assert.That((await RunAsync("~/gone")).ExitCode, Is.EqualTo(127));
    }

    [Test]
    public async Task CommentAtTheEnd()
    {
        Assert.That((await RunAsync("echo ok # a comment")).Output, Is.EqualTo("ok"));
        Assert.That((await RunAsync(Exit7 + " # a comment")).ExitCode, Is.EqualTo(7));
    }

    [Test]
    public async Task BacktickAtTheEnd()
    {
        var result = await RunAsync("echo ok `");

        if (IsPowerShell) Assert.That(result, Is.EqualTo(new CommandResult(0, "ok", IsStillWriting: false)));
        else Assert.That(result.ExitCode, Is.Not.Zero);
    }

    [TestCase("&&")]
    [TestCase("|")]
    public async Task SeparatorAtTheEnd_IsAnErrorInTheCommand(string separator)
    {
        var result = await RunAsync("echo started " + separator);

        Assert.Multiple(() =>
        {
            Assert.That(result.ExitCode, Is.Not.Zero);
            Assert.That(result.Output, Is.Not.Empty);
            Assert.That(result.Output, Does.Not.Contain("LASTEXITCODE"), "The added line");
            Assert.That(result.Output.Split('\n'), Has.None.EqualTo("started"), "Nothing runs");
        });
    }

    [Test]
    public async Task UnclosedQuote()
    {
        var result = await RunAsync("echo \"a");

        Assert.That(result.ExitCode, Is.Not.Zero);
        // PowerShell 7 says nothing at all.
        Assert.That(result.Output, kind == ShellKind.Pwsh ? Is.Empty : Is.Not.Empty);
    }

    [Test]
    public async Task ProgramThatReadsInput_GetsNone()
    {
        var program = OperatingSystem.IsWindows() && IsPowerShell ? "findstr x" : "grep x";

        Assert.That(
            await RunAsync(program + "; echo done"), Is.EqualTo(new CommandResult(0, "done", IsStillWriting: false)));
    }

    [Test]
    public async Task ColorsAndRedrawnLines()
    {
        var result = await RunAsync(IsPowerShell
            ? "$e = [char]27; [Console]::Write(\"10%`r100%`n$e[31mred$e[0m`n\")"
            : @"printf '10%%\r100%%\n\033[31mred\033[0m\n'");

        Assert.That(result.Output, Is.EqualTo("100%\nred"));
    }

    [Test]
    public async Task ProgramsAreAskedNotToUseColors()
    {
        Assert.That((await RunAsync(IsPowerShell ? "$env:NO_COLOR" : "echo $NO_COLOR")).Output, Is.EqualTo("1"));
    }

    [Test]
    public async Task LongOutputIsSavedInTheScratchFolder()
    {
        var result = await RunAsync(IsPowerShell
            ? "1..5000 | ForEach-Object { \"line $_\" }"
            : "i=0; while [ $i -lt 5000 ]; do i=$((i+1)); echo \"line $i\"; done");

        var saved = File.ReadAllLines(Path.Combine(_folder.Path, "output", "command-1.txt"));
        Assert.That(saved, Is.EqualTo(Enumerable.Range(1, 5000).Select(i => $"line {i}")));
        Assert.That(result.Output, Does.StartWith("line 1\n"));
        Assert.That(result.Output, Does.Contain("The full output is in "));
        Assert.That(result.Output, Does.EndWith("\nline 5000"));
    }

    [Test]
    public async Task Timeout_KillsTheCommandAndReturnsItsOutput()
    {
        var result = await RunAsync($"echo started; {LongWait}", TimeSpan.FromSeconds(4));

        Assert.That(result, Is.EqualTo(new CommandResult(null, "started", IsStillWriting: false)));
        Assert.That(result.TimedOut, Is.True);
    }

    [Test]
    public async Task Stop_KillsTheCommandAndThrows()
    {
        using var stop = new CancellationTokenSource();
        var run = CommandRunner.RunAsync(
            _shell, $"echo a > started.txt; {LongWait}", _folder.Path, _folder.Path, TimeSpan.FromMinutes(1), _ => { }, stop.Token);
        var marker = Path.Combine(_folder.Path, "started.txt");
        Assert.That(() => File.Exists(marker), Is.True.After(20_000, 50));

        await stop.CancelAsync();

        // Well before the command would end. On Windows, the folder can also only be removed after the
        // test if nothing runs in it any more.
        Assert.That(async () => await run.WaitAsync(TimeSpan.FromSeconds(10)), Throws.InstanceOf<OperationCanceledException>());
    }

    [Test]
    public void StoppedBefore_StartsNothing()
    {
        Assert.That(
            async () => await CommandRunner.RunAsync(
                _shell, "echo a > started.txt", _folder.Path, _folder.Path, TimeSpan.FromMinutes(1), _ => { },
                new CancellationToken(true)),
            Throws.InstanceOf<OperationCanceledException>());
        Assert.That(Directory.EnumerateFileSystemEntries(_folder.Path), Is.Empty);
    }

    [Test]
    public async Task ProcessLeftBehind_DoesNotHoldUpTheResult()
    {
        // It ends by itself after the test. It doesn't run in the folder of the test, which could then
        // not be removed.
        var command = !IsPowerShell ? "sleep 8 & printf done"
            : OperatingSystem.IsWindows() ? "Start-Process -NoNewWindow ping '-n 9 127.0.0.1'; [Console]::Write('done')"
            : "Start-Process sleep 8; [Console]::Write('done')";

        var result = await CommandRunner.RunAsync(
            _shell, command, Path.GetTempPath(), _folder.Path, TimeSpan.FromMinutes(1), _ => { }, CancellationToken.None);

        Assert.That(result.ExitCode, Is.Zero);
        Assert.That(result.IsStillWriting, Is.True);
        Assert.That(result.Output, Does.Contain("done"));
    }

    [Platform("Win", Reason = "Elsewhere a process that has lost its parent isn't found.")]
    [Test]
    public async Task TimeoutAndStop_EndEverything([Values] bool stops)
    {
        using var programs = new SlowPrograms(IsPowerShell);
        // In Git Bash, the program also loses its parent in the first two.
        List<string> commands =
        [
            $"{programs.Wait}; echo x",
            $"{programs.Wait} | cat",
            $"{programs.LeaveBehind}; {programs.Wait}",
        ];
        // Git Bash gets a command in another way from 8,000 bytes on.
        if (kind == ShellKind.GitBash)
            commands.AddRange([.. commands.Select(command => $"{command} # {new string('x', 10_000)}")]);
        using var stop = new CancellationTokenSource();

        // At once, so that there is only one timeout to wait for.
        var runs = Task.WhenAll(commands.Select(command => CommandRunner.RunAsync(
            _shell, command, _folder.Path, _folder.Path, TimeSpan.FromSeconds(stops ? 60 : 10), _ => { }, stop.Token)));
        programs.WaitForRunning(commands.Count / 3 * 4);
        Assert.That(runs.IsCompleted, Is.False);
        if (stops)
        {
            await stop.CancelAsync();
            Assert.That(async () => await runs, Throws.InstanceOf<OperationCanceledException>());
        }
        else
        {
            Assert.That(await runs, Is.All.EqualTo(new CommandResult(null, "", IsStillWriting: false)));
        }

        Assert.That(programs.FindRunning(), Is.Empty);
    }

    [Platform("Win", Reason = "The programs are only found there.")]
    [Test]
    public async Task ProcessLeftBehind_GoesOnAfterTheCommandHasEnded()
    {
        using var programs = new SlowPrograms(IsPowerShell);

        var result = await RunAsync($"{programs.LeaveBehind}; echo done");

        Assert.That(result.ExitCode, Is.Zero);
        Assert.That(result.Output, Is.EqualTo("done"));
        Assert.That(programs.FindRunning(), Has.Length.EqualTo(1));
    }

    [Test]
    public void ShellThatCannotBeStarted_Throws()
    {
        var gone = _shell with { Path = Path.Combine(_folder.Path, "gone") };

        Assert.That(
            async () => await CommandRunner.RunAsync(
                gone, "echo a", _folder.Path, _folder.Path, TimeSpan.FromMinutes(1), _ => { }, CancellationToken.None),
            Throws.InstanceOf<Win32Exception>());
    }

    /// <summary>A command that writes the text, which is in it as it is.</summary>
    private string Write(string text) =>
        IsPowerShell ? $"[Console]::Write(@'\n{text}\n'@)" : $"cat <<'END'\n{text}\nEND";

    /// <summary>A program, so that there is something to kill besides the shell.</summary>
    private string LongWait => OperatingSystem.IsWindows() && IsPowerShell ? "ping -n 60 127.0.0.1 > $null" : "sleep 60";

    private Task<CommandResult> RunAsync(string command, TimeSpan? timeout = null) => CommandRunner.RunAsync(
        _shell, command, _folder.Path, _folder.Path, timeout ?? TimeSpan.FromMinutes(1), _ => { },
        CancellationToken.None);
}
