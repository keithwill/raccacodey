using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Tests.Storage;

namespace Raccacodey.Agent.Tests.Commands;

/// <summary>Compares the splitter with the real shells, over the examples of
/// <see cref="CommandSplitterTests"/> and random commands built from tricky pieces. A command that it
/// doesn't accept isn't looked at, because the user is asked about it.</summary>
public class CommandSplitterShellTests
{
    private const int Seed = 20261210;

    private static readonly ShellResolver Shells = new();

    // The spaces and words are there more than once so that enough commands are accepted.
    private static readonly string[] CommonPieces =
    [
        " ", " ", " ", " ", " ", " ", " ", "\t", "a", "a", "a", "b", "b", "c", "a ", " b", " -c", "dotnet build",
        "1", "2", "\"", "\"", "'", "'", "\"a;b\"", "'a|b'", "\"a b\"", "''", "\"\"", "\\", "`", ";", "; ", ";", "|",
        " | ", "||", "&&", " && ", "&", "$", "$a", "$b", "$(", "${", "(", ")", "{", "}", "[", "]", "#", " #", ">", "<",
        " 2>&1", " >&2", "2>&1", " 1>&2", "=", "A=1", "!", "*", "?", ",", ":", "+", "^", "%", "-", "--", "@", "if ",
        "time ", "\u00A0", "\u200B", "\u0085", "\u00E0",
    ];

    private static readonly string[] PowerShellPieces =
    [
        .. CommonPieces, "--%", " --%", " --% ", "`--%", "-p", " -p:", " -p:", "-p:A=1", "`\"", "`$", "`;", " 2>$null",
        " >$null", "> $null", " *>$null", " *>&1", " 3>$null", "$null", "$NULL", ".", ".b", "::", "/", "~", "$a.b", "$a[1]",
        "$env:a", "@a", "@'", "return ", "exit ", "type ", "\u201C", "\u201D", "\u2018", "\u2019", "\u2013", "\u2014",
    ];

    private static readonly string[] BashPieces =
    [
        .. CommonPieces, "\\\"", "\\'", "\\$", "\\;", "\\#", "\\\\", "$'", "$'\\'", "$\"", "$[", "$$", "$#", "$@", "$0",
        "[[ ", " ]]",
        " 2>/dev/null", " >/dev/null", "> /dev/null", " 3>/dev/null", " &>/dev/null", ">/dev/null ", "a[", "A+=1", "! ",
        "then ", "else ", "fi", "export ",
    ];

    /// <summary>What the commands for Bash may be made of. Each is a function there.</summary>
    private static readonly string[] HarmlessWords =
    [
        "a", "b", "c", "d", "e", "A", "B", "p", "m", "x", "dotnet", "build", "buildx", "test", "git", "stash", "commit",
        "grep", "head", "echo", "error", "del", "export", "s", "If", "iffy", "foreach", "DOTNET", "Release", "net", "tnet",
    ];

    private static readonly string[] HarmlessKeywords = ["if", "then", "else", "fi", "time"];

    /// <summary>Nothing runs here. PowerShell only parses the commands.</summary>
    [TestCase(ShellKind.Pwsh)]
    [TestCase(ShellKind.WindowsPowerShell)]
    public void PowerShellFindsTheSameParts(ShellKind kind)
    {
        var shell = Find(kind);
        var commands = Accepted(ShellSyntax.PowerShell, PowerShellPieces, 20_000, _ => true);

        var lines = Parse(shell, commands.Select(command => command.Text));

        Assert.That(lines, Has.Length.EqualTo(commands.Count));
        var valid = lines.Count(line => line != "error");
        TestContext.Out.WriteLine($"{valid} of them are valid.");
        Assert.That(valid, Is.GreaterThan(1000));
        AssertNone(commands.Zip(lines, (command, line) => FindDifference(command, line)));
    }

    /// <summary>The commands run with an empty PATH and in an empty folder, and only those that
    /// <see cref="IsHarmless"/>.</summary>
    [Test]
    public void BashCallsOnlyTheParts()
    {
        var shell = Find(OperatingSystem.IsWindows() ? ShellKind.GitBash : ShellKind.Bash);
        var commands = Accepted(ShellSyntax.Bash, BashPieces, 5_000, IsHarmless);

        var runs = Run(shell, commands.Select(command => command.Text));

        var calling = runs.Count(run => run.Calls.Count > 0);
        TestContext.Out.WriteLine($"{calling} of {runs.Count} runs called something.");
        AssertNone(runs.Select(run => FindDifference(commands[run.Command], run)));
        Assert.That(runs, Has.Count.EqualTo(2 * commands.Count));
        Assert.That(calling, Is.GreaterThan(500));
    }

    /// <summary>Bash reads its arguments in its own way on Windows, so a command could be another one by the
    /// time it is looked at. A script that Bash reads first writes down what it got, and ends before
    /// anything of the command runs. If it didn't, the limits of the check above would still hold.</summary>
    [Test]
    public async Task CommandsReachBashUnchanged()
    {
        var shell = Find(OperatingSystem.IsWindows() ? ShellKind.GitBash : ShellKind.Bash);
        // The program in "bin" only starts this one, after adding folders to the PATH.
        if (OperatingSystem.IsWindows())
            shell = shell with { Path = Path.GetFullPath(@"..\..\usr\bin\bash.exe", shell.Path) };
        using var folder = new TemporaryFolder();
        using var empty = new TemporaryFolder();
        var script = folder.WriteFile("start.sh", "mapfile -d '' args < /proc/$$/cmdline; printf '[%s]' \"${args[-1]}\"; exit");
        // One without a space isn't put in quotes, and can lose its own. No prefix covers it then, because
        // the word that has the quotes is the name of the program.
        var commands = Accepted(ShellSyntax.Bash, BashPieces, 2_000, command => IsHarmless(command) && command.Contains(' '))
            .Take(150).ToList();

        var differences = new List<string?>();
        var path = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("BASH_ENV", script);
        Environment.SetEnvironmentVariable("PATH", empty.Path);
        try
        {
            foreach (var (text, _) in commands)
            {
                var result = await CommandRunner.RunAsync(
                    shell, text, empty.Path, folder.Path, TimeSpan.FromMinutes(1), CancellationToken.None);
                if (result.Output != $"[{text}]") differences.Add($"{text}   {result.Output}");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("BASH_ENV", null);
            Environment.SetEnvironmentVariable("PATH", path);
        }

        Assert.That(commands, Has.Count.EqualTo(150));
        AssertNone(differences);
    }

    private sealed record AcceptedCommand(string Text, IReadOnlyList<CommandPart> Parts);

    private static Shell Find(ShellKind kind)
    {
        var shell = Shells.Resolve(kind);
        if (shell.Kind != kind) Assert.Ignore($"{kind} isn't offered here.");
        return shell;
    }

    /// <summary>The examples and random commands that the splitter accepts.</summary>
    private static List<AcceptedCommand> Accepted(
        ShellSyntax syntax, string[] pieces, int count, Func<string, bool> isSafe)
    {
        var random = new Random(Seed);
        var made = Enumerable.Range(0, count)
            .Select(_ => string.Concat(random.GetItems(pieces, random.Next(1, 9))))
            // Most would otherwise not start with a program.
            .Select((text, i) => i % 2 == 0 ? "a " + text : text);

        // The examples for the other syntax are just as tricky.
        var examples = CommandSplitterTests.Examples.Where(isSafe).ToList();
        var candidates = examples.Concat(made.Where(isSafe)).Distinct().ToList();
        var accepted = candidates
            .Select(text => (text, CommandSplitter.Split(text, syntax).Parts))
            .Where(split => split.Parts is not null)
            .Select(split => new AcceptedCommand(split.text, split.Parts!))
            .ToList();
        TestContext.Out.WriteLine(
            $"{count} random commands and {examples.Count} examples gave {candidates.Count} different ones to check, " +
            $"and {accepted.Count} of those were accepted.");
        return accepted;
    }

    private static void AssertNone(IEnumerable<string?> differences)
    {
        var found = differences.OfType<string>().ToList();
        Assert.That(found, Is.Empty, $"{found.Count} differences");
    }

    // PowerShell

    /// <summary>Writes a line for each command: "error" for a syntax error, or where its parts, their
    /// elements and the targets of their redirections are. The command is parsed with the lines that
    /// <see cref="CommandRunner"/> adds to it.</summary>
    private const string ParseScript =
        """
        $lines = foreach ($line in [IO.File]::ReadAllLines($env:RACCACODEY_TEST_COMMANDS)) {
            $start, $end, $text = $line -split ' '
            $text = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($text))
            $tokens = $errors = $null
            $ast = [Management.Automation.Language.Parser]::ParseInput($text, [ref]$tokens, [ref]$errors)
            if ($errors.Count) { 'error'; continue }

            $statements = $ast.EndBlock.Statements
            $last = $statements[$statements.Count - 1]
            if ($last -isnot [Management.Automation.Language.IfStatementAst] -or $last.Extent.StartOffset -lt $end) {
                'reaches into the next line'; continue
            }
            $found = foreach ($node in $ast.FindAll({ $true }, $true)) {
                if ($node.Extent.StartOffset -lt $start -or $node.Extent.StartOffset -ge $last.Extent.StartOffset) { continue }
                $at = { param($extent) '' + ($extent.StartOffset - $start) + '-' + ($extent.EndOffset - $start) }
                if ($node -is [Management.Automation.Language.CommandAst]) {
                    if ($node.InvocationOperator -ne 'Unknown') { 'operator'; continue }
                    $elements = foreach ($element in $node.CommandElements) { & $at $element.Extent }
                    'command,' + (& $at $node.Extent) + ',' + ($elements -join ',')
                }
                elseif ($node -is [Management.Automation.Language.FileRedirectionAst]) {
                    'file,' + (& $at $node.Location.Extent)
                }
                elseif ($node -is [Management.Automation.Language.PipelineAst]) {
                    if ($node.Background) { 'background' }
                }
                elseif ($node -is [Management.Automation.Language.CommandExpressionAst] -or
                    ($node -is [Management.Automation.Language.StatementAst] -and
                    $node.GetType().Name -notin 'PipelineChainAst', 'CommandAst', 'MergingRedirectionAst')) {
                    $node.GetType().Name
                }
            }
            'ok ' + ($found -join ' ')
        }
        [IO.File]::WriteAllLines($env:RACCACODEY_TEST_RESULT, [string[]]$lines)
        """;

    private static string[] Parse(Shell shell, IEnumerable<string> commands)
    {
        using var folder = new TemporaryFolder();
        var input = folder.WriteFile("commands.txt", string.Concat(commands.Select(command =>
        {
            var text = CommandRunner.WrapForPowerShell(command);
            var start = text.IndexOf('\n') + 1;
            return $"{start} {start + command.Length} {Convert.ToBase64String(Encoding.Unicode.GetBytes(text))}\n";
        })));
        var result = Path.Combine(folder.Path, "result.txt");

        Start(shell, folder.Path, ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", ParseScript],
            new() { ["RACCACODEY_TEST_COMMANDS"] = input, ["RACCACODEY_TEST_RESULT"] = result });
        return File.ReadAllLines(result);
    }

    /// <summary>What is wrong, or null. A syntax error is fine, because then nothing runs.</summary>
    private static string? FindDifference(AcceptedCommand command, string line)
    {
        if (line == "error") return null;
        var difference = $"{command.Text}   {Describe(command)}   {line}";
        if (!line.StartsWith("ok ", StringComparison.Ordinal)) return difference;

        var found = new List<(string Text, int Start, string[] Elements)>();
        foreach (var item in line[3..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = item.Split(',');
            if (fields[0] == "file")
            {
                if (!At(fields[1]).Text.Equals("$null", StringComparison.OrdinalIgnoreCase)) return difference;
            }
            else if (fields[0] == "command")
            {
                var (start, text) = At(fields[1]);
                found.Add((text, start, [.. fields[2..].Select(field => At(field).Text)]));
            }
            else
            {
                return difference;
            }
        }

        var isSame = found.OrderBy(part => part.Start).Select(part => (part.Start, part.Text.Length))
            .SequenceEqual(command.Parts.Select(part => (part.Start, part.Length)));
        return isSame && found.OrderBy(part => part.Start).Zip(command.Parts).All(pair =>
            HasWords(pair.First.Elements, pair.Second.Words)) ? null : difference;

        (int Start, string Text) At(string range)
        {
            var ends = range.Split('-').Select(int.Parse).ToArray();
            // It can reach beyond the command, into the added lines.
            return (ends[0], command.Text.PadRight(ends[1])[ends[0]..ends[1]]);
        }
    }

    /// <summary>Whether the plain words at the start of a part are what PowerShell read. Only those can be
    /// covered by a prefix.</summary>
    private static bool HasWords(string[] elements, IReadOnlyList<string> words)
    {
        if (elements[0] != words[0]) return false;
        for (var i = 1; i < words.Count && Regex.IsMatch(words[i], @"^[\w\-./\\:=+*?]+$"); i++)
        {
            if (i >= elements.Length) return false;
            if (elements[i] == words[i]) continue;
            // A parameter such as -a.b is two elements.
            if (words[i][0] == '-' && string.Concat(elements[i..]).StartsWith(words[i], StringComparison.Ordinal)) return true;
            // A list, or a parameter with its value after a space, is one element with several words.
            return elements[i].StartsWith(words[i], StringComparison.Ordinal)
                && (words[i].EndsWith(':') || elements[i][words[i].Length..].TrimStart().StartsWith(','));
        }
        return true;
    }

    // Bash

    /// <summary>Whether Bash can run a command without any harm, even if the splitter is wrong about it:
    /// no path but /dev/null, no words but ours, and nothing that could make a path out of them.</summary>
    private static bool IsHarmless(string command)
    {
        var rest = Regex.Replace(command, @"/dev/null(?=$|[ \t;|&])", "");
        return !rest.Contains('/')
            && !rest.Any(c => c < ' ' && c != '\t')
            && Regex.Matches(rest, "[A-Za-z]+").All(word =>
                HarmlessWords.Contains(word.Value) || HarmlessKeywords.Contains(word.Value))
            && !(rest.AsSpan().ContainsAny('<', '>') && rest.AsSpan().ContainsAny("\\.~_"));
    }

    /// <summary>Runs each command twice, with programs that all succeed and that all fail, so that what
    /// follows "&amp;&amp;" and "||" is called too. Every call is written to the trace, also that of a
    /// name that isn't known.</summary>
    private const string TraceScript =
        """
        mapfile -d '' commands < "$1"
        exec 9>> "$2"
        words=$3
        PATH=
        FUNCNEST=5
        record() { local IFS=$'\x1f'; printf '%s\x1e' "$*" >&9; return $status; }
        command_not_found_handle() { record "$@"; }
        for word in $words; do
          unset -v "$word"
          eval "$word() { record $word \"\$@\"; }"
        done
        for status in 0 1; do
          for i in "${!commands[@]}"; do
            printf '\x1d%s\x1e' "$i" >&9
            ( eval -- "${commands[i]}" ) < /dev/null > /dev/null 2>&1
            if compgen -G '*' > /dev/null; then
              printf '\x1c\x1e' >&9
              exit
            fi
          done
        done
        """;

    private sealed record BashRun(int Command, List<string[]> Calls)
    {
        public bool CreatedFile { get; set; }
    }

    private static List<BashRun> Run(Shell shell, IEnumerable<string> commands)
    {
        using var folder = new TemporaryFolder();
        using var empty = new TemporaryFolder();
        var input = folder.WriteFile("commands.txt", string.Concat(commands.Select(command => command + '\0')));
        var trace = Path.Combine(folder.Path, "trace.txt");

        Start(shell, empty.Path, ["--noprofile", "--norc", "-c", TraceScript.ReplaceLineEndings("\n"), "bash", input, trace,
            string.Join(' ', HarmlessWords)], []);

        var runs = new List<BashRun>();
        foreach (var record in File.ReadAllText(trace).Split('\x1e')[..^1])
        {
            if (record.StartsWith('\x1d')) runs.Add(new BashRun(int.Parse(record[1..]), []));
            else if (record == "\x1c") runs[^1].CreatedFile = true;
            else runs[^1].Calls.Add(record.Split('\x1f'));
        }
        return runs;
    }

    /// <summary>What is wrong, or null. Each part can be called once, or not at all.</summary>
    private static string? FindDifference(AcceptedCommand command, BashRun run)
    {
        var parts = command.Parts.Select(part => part.Words.Select(Unquote).ToArray()).ToList();
        var isSame = !run.CreatedFile;
        foreach (var call in run.Calls)
        {
            // The one that says the most about the call.
            var part = parts
                .Where(words => Fits(call, words))
                .MaxBy(words => words.TakeWhile(word => word is not null).Count());
            isSame &= part is not null && parts.Remove(part);
        }
        return isSame ? null
            : $"{command.Text}   {Describe(command)}   {(run.CreatedFile ? "created a file" : "")} "
                + string.Join(" ", run.Calls.Select(call => $"<{string.Join('^', call)}>"));
    }

    private static bool Fits(string[] call, string?[] words)
    {
        var known = words.TakeWhile(word => word is not null).ToArray();
        return known.Length == words.Length ? call.SequenceEqual(known) : call.Take(known.Length).SequenceEqual(known);
    }

    /// <summary>What Bash makes of a word, or null if there is a variable in it. Wildcards stay as they
    /// are in an empty folder.</summary>
    private static string? Unquote(string word)
    {
        var result = new StringBuilder();
        char? quote = null;
        for (var i = 0; i < word.Length; i++)
        {
            var c = word[i];
            if (c == quote) quote = null;
            else if (quote is null && c is ('\'' or '"')) quote = c;
            else if (quote == '\'') result.Append(c);
            else if (c == '$') return null;
            // In double quotes, it stays in front of anything else.
            else if (c == '\\' && (quote is null || word[i + 1] is '\\' or '"' or '$')) result.Append(word[++i]);
            else result.Append(c);
        }
        return result.ToString();
    }

    private static string Describe(AcceptedCommand command) =>
        string.Join(" ", command.Parts.Select(part => $"<{string.Join('^', part.Words)}>"));

    private static void Start(Shell shell, string folder, string[] arguments, Dictionary<string, string> environment)
    {
        var start = new ProcessStartInfo(shell.Path, arguments) { WorkingDirectory = folder, CreateNoWindow = true };
        foreach (var (name, value) in environment) start.Environment[name] = value;

        using var process = Process.Start(start)!;
        if (!process.WaitForExit(TimeSpan.FromMinutes(5)))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            Assert.Fail("The shell didn't end.");
        }
        Assert.That(process.ExitCode, Is.Zero);
    }
}
