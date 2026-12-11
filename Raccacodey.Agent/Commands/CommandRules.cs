namespace Raccacodey.Agent.Commands;

/// <summary>Decides which parts of a command run without asking. Like <see cref="CommandSplitter"/>, it
/// only looks at the text.</summary>
/// <param name="isWindows">There the names of programs ignore case, and PowerShell has all its
/// aliases.</param>
internal sealed class CommandRules(ShellSyntax syntax, bool isWindows)
{
    /// <summary>What a word of a prefix can have besides letters and digits. Nothing here separates words
    /// or stands for other text in the middle of one. The backslash does in Bash, see
    /// <see cref="Covers"/>.</summary>
    private const string PlainCharacters = "_-./\\:=+@%~^";

    private static readonly string[] PowerShellFilters =
    [
        "Select-String", "Select-Object", "Sort-Object", "Measure-Object", "Get-Content", "Out-String",
        "Format-Table", "Format-List", "Set-Location", "echo",
    ];

    // On Linux and macOS some of these are programs, and "sort" can then write files.
    private static readonly string[] PowerShellFilterAliases =
        ["sls", "select", "sort", "measure", "gc", "cat", "type", "ft", "fl", "cd", "chdir", "sl"];

    private static readonly string[] BashFilters =
        ["grep", "head", "tail", "wc", "cut", "tr", "cat", "cd", "echo"];

    private readonly StringComparison _programComparison =
        isWindows || syntax == ShellSyntax.PowerShell ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string[] _filters = syntax == ShellSyntax.Bash ? BashFilters
        : isWindows ? [.. PowerShellFilters, .. PowerShellFilterAliases]
        : PowerShellFilters;

    /// <summary>Gives a prefix as it is saved, with single spaces, or null if it isn't valid.</summary>
    public static string? NormalizePrefix(string prefix)
    {
        var words = prefix.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0 && words.All(IsPlain) ? string.Join(' ', words) : null;
    }

    /// <summary>The parts that are neither a built-in filter nor covered by a prefix. The command can run
    /// without asking if there are none. Prefixes that aren't valid are ignored.</summary>
    public IReadOnlyList<CommandPart> FindUncovered(IEnumerable<CommandPart> parts, IEnumerable<string> prefixes)
    {
        var valid = prefixes.Select(NormalizePrefix).OfType<string>().ToList();
        return [.. parts.Where(part => !IsFilter(part) && !valid.Any(prefix => Covers(prefix, part)))];
    }

    /// <summary>The prefixes suggested by the model that are valid and cover at least one of the parts,
    /// as they would be saved. They can be too few: saving them is only enough if
    /// <see cref="FindUncovered"/> then finds nothing.</summary>
    /// <param name="uncovered">The parts that nothing covers yet.</param>
    public IReadOnlyList<string> FitSuggestions(IReadOnlyList<CommandPart> uncovered, IEnumerable<string> suggestions) =>
    [
        .. suggestions.Select(NormalizePrefix).OfType<string>().Distinct()
            .Where(prefix => uncovered.Any(part => Covers(prefix, part))),
    ];

    private static bool IsPlain(string word) =>
        word.All(c => char.IsLetterOrDigit(c) || PlainCharacters.Contains(c));

    private bool IsFilter(CommandPart part) =>
        _filters.Any(filter => part.Words[0].Equals(filter, _programComparison));

    /// <summary>Whether the part starts with the words of a valid prefix. A word with quotes, variables or
    /// escapes never equals one of those, because they can't have any.</summary>
    private bool Covers(string prefix, CommandPart part)
    {
        // Only PowerShell takes a backslash as it is. In Bash it is an escape.
        if (syntax == ShellSyntax.Bash && prefix.Contains('\\')) return false;

        var words = prefix.Split(' ');
        return part.Words.Count >= words.Length
            && part.Words[0].Equals(words[0], _programComparison)
            && part.Words.Skip(1).Take(words.Length - 1).SequenceEqual(words.Skip(1));
    }

    /// <summary>Programs that run the program or command that follows them.</summary>
    private static readonly HashSet<string> Launchers = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "wsl", "winpty", "busybox",
        "npx", "bunx", "uvx", "pipx", "dnx",
        "sudo", "gsudo", "doas", "su", "runas",
        "env", "xargs", "parallel", "nohup", "nice", "time", "timeout", "setsid", "stdbuf", "watch",
        "eval", "exec", "command", "builtin",
        "Invoke-Expression", "iex", "Start-Process", "saps", "start",
    };

    /// <summary>Programs that run code, from a file or from their arguments.</summary>
    private static readonly HashSet<string> Interpreters = new(StringComparer.OrdinalIgnoreCase)
    {
        "python", "pythonw", "py", "pypy", "ipython", "node", "nodejs", "deno", "bun", "tsx", "ts-node",
        "ruby", "perl", "php", "lua", "luajit", "Rscript", "tclsh", "osascript", "cscript", "wscript", "mshta",
        "bash", "sh", "dash", "zsh", "ksh", "fish", "ssh",
        "awk", "gawk", "mawk", "nawk", "find",
        "source", ".", "trap",
        "ForEach-Object", "foreach", "%", "Invoke-Command", "icm", "Start-Job", "sajb", "Start-ThreadJob",
        "Invoke-Item", "ii", "Import-Module", "ipmo", "Add-Type",
        "Invoke-CimMethod", "icim", "Invoke-WmiMethod", "iwmi",
    };

    // With one of these, a program only prints something.
    private static readonly HashSet<string> InformationOptions = ["--version", "--help", "-V", "-v", "-h"];

    /// <summary>Whether a prefix allows nearly anything, because it ends before the program or the code
    /// that is run, such as <c>python</c>, <c>python -c</c> or <c>sudo bash</c>. It is only for a warning,
    /// and can't know every such program.</summary>
    public static bool IsBroad(string prefix) =>
        NormalizePrefix(prefix) is { } valid && IsBroad(valid.Split(' ').AsSpan());

    private static bool IsBroad(ReadOnlySpan<string> words)
    {
        var name = GetProgramName(words[0]);
        var isLauncher = Launchers.Contains(name);
        if (!isLauncher && !Interpreters.Contains(name)) return false;

        var isCmd = name.Equals("cmd", StringComparison.OrdinalIgnoreCase);
        var i = 1;
        for (; i < words.Length; i++)
        {
            var word = words[i];
            if (InformationOptions.Contains(word)) return false;

            // The numbers are for "timeout 60" and "xargs -n 1".
            var isOption = word[0] == '-' || (isCmd && word[0] == '/') || (isLauncher && word.All(char.IsAsciiDigit));
            if (!isOption) break;
            // The only option with a value that often comes before the code.
            if (word.Equals("-ExecutionPolicy", StringComparison.OrdinalIgnoreCase)) i++;
        }
        return i >= words.Length || (isLauncher && IsBroad(words[i..]));
    }

    /// <summary>Leaves out the folder, ".exe" and a version, as in <c>/usr/bin/python3.12</c>.</summary>
    private static string GetProgramName(string word)
    {
        var name = word[(word.LastIndexOfAny(['/', '\\']) + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        var withoutVersion = name.TrimEnd("0123456789.".ToCharArray());
        return withoutVersion.Length > 0 ? withoutVersion : name;
    }
}
