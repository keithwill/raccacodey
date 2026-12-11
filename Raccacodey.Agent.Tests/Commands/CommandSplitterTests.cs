using Raccacodey.Agent.Commands;

namespace Raccacodey.Agent.Tests.Commands;

/// <summary>Every rule of the splitter, and the examples of the design and the plan.
/// <see cref="CommandSplitterShellTests"/> compares the same commands with the real shells.</summary>
internal class CommandSplitterTests
{
    // The parts are divided by " / " and their words by a caret.

    private static readonly (string Command, string Parts)[] AcceptedByBoth =
    [
        ("dotnet build", "dotnet^build"),
        ("  dotnet \t build  ", "dotnet^build"),
        ("dotnet build -c Release", "dotnet^build^-c^Release"),
        ("dotnet buildx", "dotnet^buildx"),
        ("DOTNET build", "DOTNET^build"),
        ("dotnet build; del *", "dotnet^build / del^*"),
        ("a | b", "a / b"),
        ("a || b", "a / b"),
        ("a && b", "a / b"),
        ("a ; b", "a / b"),
        ("a|b||c&&d;e", "a / b / c / d / e"),
        ("a;", "a"),
        ("a b ; ", "a^b"),

        // Quotes
        ("git commit -m \"a | b; c && d\"", "git^commit^-m^\"a | b; c && d\""),
        ("git commit -m 'a | b; c && d'; e", "git^commit^-m^'a | b; c && d' / e"),
        ("a \"it's\" 'a \"b\" c' ; d", "a^\"it's\"^'a \"b\" c' / d"),
        ("a '$(b)' '${b}' | c", "a^'$(b)'^'${b}' / c"),
        ("a \"(b) {c} <d> & # e\"", "a^\"(b) {c} <d> & # e\""),
        ("a \"\" ''; b", "a^\"\"^'' / b"),
        ("a b\"c; d\"e", "a^b\"c; d\"e"),
        ("a b''c", "a^b''c"),
        ("dotnet \"build\"", "dotnet^\"build\""),

        // Other characters that mean nothing on their own
        ("a $b \"$b\"", "a^$b^\"$b\""),
        ("a b#c d#", "a^b#c^d#"),
        ("a *.cs b?c ~ [b] ! % ^ + = : ,b", "a^*.cs^b?c^~^[b]^!^%^^^+^=^:^,b"),
        ("a -p:A=1 --b=2 -- c/d", "a^-p:A=1^--b=2^--^c/d"),
        ("a \u00E9 \u65E5\u672C \U0001F600", "a^\u00E9^\u65E5\u672C^\U0001F600"),
        ("./build.sh a", "./build.sh^a"),
        ("../build.sh", "../build.sh"),
        ("a if time", "a^if^time"),
        ("iffy a", "iffy^a"),

        // "&" for streams
        ("dotnet build 2>&1 | error", "dotnet^build / error"),
        ("a 2>&1; b", "a / b"),
        ("a 2>&1 b", "a^b"),
        ("a >&2", "a"),
        ("a 1>&2", "a"),
    ];

    private static readonly (string Command, string Parts)[] AcceptedByPowerShell =
    [
        ("dotnet build src/Game.csproj 2>&1 | Select-String error", "dotnet^build^src/Game.csproj / Select-String^error"),
        ("a 2>$null", "a"),
        ("a >$null 2>&1 | b", "a / b"),
        ("a 2> $NULL; b", "a / b"),
        ("a 3>$null 4>$null 5>$null 6>$null", "a"),
        ("a *>$null", "a"),
        ("a *>&1 | b", "a / b"),
        ("a -p:A=1;B=2", "a^-p:A=1 / B=2"),
        ("a `; b`;c `\"d; e", "a^`;^b`;c^`\"d / e"),
        ("a \"b`\"; c\"; d", "a^\"b`\"; c\" / d"),
        ("a \"b\"\"; c\" 'd''; e'", "a^\"b\"\"; c\"^'d''; e'"),
        ("a 'b`'; c", "a^'b`' / c"),
        ("a \"b\\\"; c", "a^\"b\\\" / c"),
        ("a b\\; c", "a^b\\ / c"),
        ("dot\"net\" a", "dot\"net\"^a"),
        ("do`tnet a", "do`tnet^a"),
        ("a $env:TEMP\\b $c.d $?", "a^$env:TEMP\\b^$c.d^$?"),
        ("a \"b\",'c',$d", "a^\"b\",'c',$d"),
        ("a -p:\"b; c\" -p:$d", "a^-p:\"b; c\"^-p:$d"),
        ("a b--% ; c", "a^b--% / c"),
        ("a '--%'; b", "a^'--%' / b"),
        ("a b@c \"@\"", "a^b@c^\"@\""),
        (".\\build.ps1 a", ".\\build.ps1^a"),
        ("..\\build.ps1", "..\\build.ps1"),
        ("% a", "%^a"),
        ("type a", "type^a"),
        ("then a", "then^a"),
        ("time a", "time^a"),
    ];

    private static readonly (string Command, string Parts)[] AcceptedByBash =
    [
        ("dotnet build src/Game.csproj 2>&1 | grep error", "dotnet^build^src/Game.csproj / grep^error"),
        ("dotnet build 2>/dev/null | grep error", "dotnet^build / grep^error"),
        ("a 2> /dev/null; b", "a / b"),
        ("a >/dev/null 2>&1 | b", "a / b"),
        ("a 3>/dev/null", "a"),
        ("a *>/dev/null", "a^*"),
        (">/dev/null a b", "a^b"),
        ("a>/dev/null", "a"),
        ("a b>&2; c", "a^b / c"),
        ("a \\; b\\;c \\\"d; e", "a^\\;^b\\;c^\\\"d / e"),
        ("a \\#b \\>c \\& \\| \\(; d", "a^\\#b^\\>c^\\&^\\|^\\( / d"),
        ("a b\\ c", "a^b\\ c"),
        ("a \"b\\\"; c\"; d", "a^\"b\\\"; c\" / d"),
        ("a 'b\\'; c", "a^'b\\' / c"),
        ("a '`b`' '$[b]'", "a^'`b`'^'$[b]'"),
        ("a \"b$\" \"$'\"", "a^\"b$\"^\"$'\""),
        ("a $b$c $$ $# $@", "a^$b$c^$$^$#^$@"),
        ("a \u201Cb; c\u201D", "a^\u201Cb / c\u201D"),
        ("a --% ; b", "a^--% / b"),
        ("a @b -b", "a^@b^-b"),
        ("\"a\" b", "\"a\"^b"),
        ("$a b", "$a^b"),
        ("[ a ]", "[^a^]"),
        ("2a", "2a"),
        ("If a", "If^a"),
        ("foreach a", "foreach^a"),
        ("a A=1", "a^A=1"),
        ("a\\=1", "a\\=1"),
    ];

    private static readonly (string Command, string Reason)[] RefusedByBoth =
    [
        // Parts
        ("", CommandSplitter.EmptyPart),
        (" \t", CommandSplitter.EmptyPart),
        (";", CommandSplitter.EmptyPart),
        ("; a", CommandSplitter.EmptyPart),
        ("a;; b", CommandSplitter.EmptyPart),
        ("a; ;", CommandSplitter.EmptyPart),
        ("a |", CommandSplitter.EmptyPart),
        ("a ||", CommandSplitter.EmptyPart),
        ("a &&", CommandSplitter.EmptyPart),
        ("a && ; b", CommandSplitter.EmptyPart),
        ("a ||| b", CommandSplitter.EmptyPart),
        ("| a", CommandSplitter.EmptyPart),

        // Redirections
        ("a > b", CommandSplitter.Redirection),
        ("a >> b", CommandSplitter.Redirection),
        ("a 2> b", CommandSplitter.Redirection),
        ("a >", CommandSplitter.Redirection),
        ("a < b", CommandSplitter.Redirection),
        ("a << b", CommandSplitter.Redirection),
        ("a >&1", CommandSplitter.Redirection),
        ("a 2>&2", CommandSplitter.Redirection),
        ("a 2>&3", CommandSplitter.Redirection),
        ("a 3>&1", CommandSplitter.Redirection),
        ("a 2>&1b", CommandSplitter.Redirection),
        ("a 2>&12", CommandSplitter.Redirection),
        ("a 2>&1#b", CommandSplitter.Redirection),
        ("a 2>&1>b", CommandSplitter.Redirection),
        ("a 2>&1& b", CommandSplitter.Redirection),
        ("a 2>& 1", CommandSplitter.Redirection),
        ("a 12>&1", CommandSplitter.Redirection),
        ("a >| b", CommandSplitter.Redirection),
        ("a <(b)", CommandSplitter.Redirection),
        ("a \"b\" > \"c\"", CommandSplitter.Redirection),

        // Characters outside quotes
        ("a & b", CommandSplitter.Background),
        ("a &", CommandSplitter.Background),
        ("& a", CommandSplitter.Background),
        ("a &&& b", CommandSplitter.Background),
        ("a |& b", CommandSplitter.Background),
        ("a &> b", CommandSplitter.Background),
        ("(a)", CommandSplitter.Block),
        ("a (b)", CommandSplitter.Block),
        ("a b)", CommandSplitter.Block),
        ("a { b }", CommandSplitter.Block),
        ("{ a; }", CommandSplitter.Block),
        ("a b{c,d}", CommandSplitter.Block),
        ("git stash@{0}", CommandSplitter.Block),
        ("# a", CommandSplitter.Comment),
        ("a # b; c", CommandSplitter.Comment),
        ("a #b", CommandSplitter.Comment),
        ("a;#b", CommandSplitter.Comment),

        // Characters anywhere
        ("a\nb", CommandSplitter.SeveralLines),
        ("a\r\nb", CommandSplitter.SeveralLines),
        ("a\rb", CommandSplitter.SeveralLines),
        ("a 'b\nc'", CommandSplitter.SeveralLines),
        ("a\n", CommandSplitter.SeveralLines),
        ("a \0", CommandSplitter.InvisibleCharacter),
        ("a '\u001B'", CommandSplitter.InvisibleCharacter),
        ("a \u0007", CommandSplitter.InvisibleCharacter),
        ("a\u007F", CommandSplitter.InvisibleCharacter),
        ("a\u0085b", CommandSplitter.InvisibleCharacter),
        ("a\u00A0b", CommandSplitter.InvisibleCharacter),
        ("a '\u00A0'", CommandSplitter.InvisibleCharacter),
        ("a\u3000b", CommandSplitter.InvisibleCharacter),
        ("a\u2028b", CommandSplitter.InvisibleCharacter),
        ("a\u200Bb", CommandSplitter.InvisibleCharacter),
        ("a \"\u202Eb\"", CommandSplitter.InvisibleCharacter),
        ("\uFEFFa", CommandSplitter.InvisibleCharacter),
        ("a \U000E0041", CommandSplitter.InvisibleCharacter),
        ("a \uD83D", CommandSplitter.InvisibleCharacter),
        ("a $(b)", CommandSplitter.Substitution),
        ("a b$(c)", CommandSplitter.Substitution),
        ("a \"$(b)\"", CommandSplitter.Substitution),
        ("a ${b}", CommandSplitter.Substitution),
        ("a \"c ${b}\"", CommandSplitter.Substitution),
        ("a \"b", CommandSplitter.OpenQuote),
        ("a 'b", CommandSplitter.OpenQuote),
        ("a b'", CommandSplitter.OpenQuote),
        ("a \"", CommandSplitter.OpenQuote),
        ("a 'b\"; c", CommandSplitter.OpenQuote),

        // Keywords
        ("if a", CommandSplitter.Keyword),
        ("a; if b", CommandSplitter.Keyword),
        ("a && for b", CommandSplitter.Keyword),
        ("while a", CommandSplitter.Keyword),
        ("function a", CommandSplitter.Keyword),
        ("else a", CommandSplitter.Keyword),
    ];

    private static readonly (string Command, string Reason)[] RefusedByPowerShell =
    [
        ("foreach a", CommandSplitter.Keyword),
        ("ForEach a", CommandSplitter.Keyword),
        ("return a", CommandSplitter.Keyword),
        ("a; Return b", CommandSplitter.Keyword),
        ("exit", CommandSplitter.Keyword),
        ("a || throw b", CommandSplitter.Keyword),
        ("trap a", CommandSplitter.Keyword),
        ("using a", CommandSplitter.Keyword),

        ("\"a\" b", CommandSplitter.UnknownProgram),
        ("'a'", CommandSplitter.UnknownProgram),
        ("$a", CommandSplitter.UnknownProgram),
        ("a; $b = 1", CommandSplitter.UnknownProgram),
        ("[a]::b", CommandSplitter.UnknownProgram),
        ("-a", CommandSplitter.UnknownProgram),
        ("\u2013a", CommandSplitter.UnknownProgram),
        ("1", CommandSplitter.UnknownProgram),
        ("7z a", CommandSplitter.UnknownProgram),
        ("2>&1 a", CommandSplitter.Redirection),
        (". a", CommandSplitter.UnknownProgram),
        (".1", CommandSplitter.UnknownProgram),
        ("!a", CommandSplitter.UnknownProgram),
        ("+a", CommandSplitter.UnknownProgram),
        (",a", CommandSplitter.UnknownProgram),
        (":a b", CommandSplitter.UnknownProgram),
        ("]a", CommandSplitter.UnknownWord),
        (".\"a\"", CommandSplitter.UnknownWord),
        (".$a", CommandSplitter.UnknownWord),

        ("a \u201Cb\u201D", CommandSplitter.CurlyQuote),
        ("a \"b\u201D; c", CommandSplitter.CurlyQuote),
        ("a \u2018b\u2019", CommandSplitter.CurlyQuote),
        ("a '\u201A \u201B \u201E'", CommandSplitter.CurlyQuote),
        ("a `", CommandSplitter.OpenEscape),
        ("a b`", CommandSplitter.OpenEscape),
        ("a \"b`", CommandSplitter.OpenQuote),
        ("a \"b`\"", CommandSplitter.OpenQuote),
        ("a \"`$(b)\"", CommandSplitter.Substitution),

        ("a --% ; b", CommandSplitter.UnknownWord),
        ("a --%b", CommandSplitter.UnknownWord),
        ("a @b", CommandSplitter.UnknownWord),
        ("a @'b'", CommandSplitter.UnknownWord),
        ("a @(b)", CommandSplitter.UnknownWord),

        // Found with the real shell. Each is read in another way than it looks.
        ("a `--% ; b", CommandSplitter.UnknownWord),
        ("a -`-% ; b", CommandSplitter.UnknownWord),
        ("a \"b\"#c; d", CommandSplitter.UnknownWord),
        ("a \"b\"c", CommandSplitter.UnknownWord),
        ("a 'b'--% ; c", CommandSplitter.UnknownWord),
        ("a -p:\"b\"#c; d", CommandSplitter.UnknownWord),
        ("a b,\"c\"#d; e", CommandSplitter.UnknownWord),
        ("a b,#c", CommandSplitter.Comment),
        ("a .'b'#c; d", CommandSplitter.UnknownWord),
        ("a $b[0]#c; d", CommandSplitter.UnknownWord),
        ("a $b.c\"d\"#e; f", CommandSplitter.UnknownWord),
        ("a ]#b; c", CommandSplitter.UnknownWord),
        ("a -p`;b", CommandSplitter.UnknownWord),
        ("a b,-p`;c", CommandSplitter.UnknownWord),
        ("a :b`;c", CommandSplitter.UnknownWord),
        ("a ` #b; c", CommandSplitter.UnknownWord),
        ("a b>$null", CommandSplitter.Redirection),
        ("a b2>&1", CommandSplitter.Redirection),
        (">$null a", CommandSplitter.Redirection),

        ("a 2>/dev/null", CommandSplitter.Redirection),
        ("a 2>$nullb", CommandSplitter.Redirection),
        ("a 2>$null.b", CommandSplitter.Redirection),
        ("a 7>$null", CommandSplitter.Redirection),
        ("a *>&2", CommandSplitter.Redirection),
        ("a *> b", CommandSplitter.Redirection),
        ("a *>", CommandSplitter.Redirection),
    ];

    private static readonly (string Command, string Reason)[] RefusedByBash =
    [
        ("then a", CommandSplitter.Keyword),
        ("a; fi", CommandSplitter.Keyword),
        ("time a", CommandSplitter.Keyword),
        ("until a", CommandSplitter.Keyword),
        ("coproc a", CommandSplitter.Keyword),
        ("[[ a || b ]]", CommandSplitter.Keyword),

        ("! a", CommandSplitter.UnknownProgram),
        ("!a", CommandSplitter.UnknownProgram),
        ("A=1", CommandSplitter.UnknownProgram),
        ("A=1 a", CommandSplitter.UnknownProgram),
        ("a; _b2+=\"c\" d", CommandSplitter.UnknownProgram),
        ("-a", CommandSplitter.UnknownProgram),

        // Git Bash would get only one of two backslashes.
        ("a \\\\\\;b", CommandSplitter.UnknownWord),
        ("a \\\\; b", CommandSplitter.UnknownWord),
        ("a \"b\\\\\"; c", CommandSplitter.UnknownWord),
        (">/dev/null A=1 a", CommandSplitter.UnknownProgram),
        (">/dev/null", CommandSplitter.EmptyPart),

        ("a `b`", CommandSplitter.Substitution),
        ("a \"`b`\"", CommandSplitter.Substitution),
        ("a $'b\\'; c'", CommandSplitter.UnknownWord),
        ("a $'\\''; b '\\'", CommandSplitter.UnknownWord),
        ("a $\"b\"", CommandSplitter.UnknownWord),
        ("a $$'b'", CommandSplitter.UnknownWord),
        ("a \\", CommandSplitter.OpenEscape),
        ("a \"b\\", CommandSplitter.OpenQuote),
        ("a \"b\\\"", CommandSplitter.OpenQuote),
        ("a \"\\$(b)\"", CommandSplitter.Substitution),

        // The words and separators in the brackets are a part of them.
        ("a $[1 | 2]", CommandSplitter.Substitution),
        ("a \"$[1]\"", CommandSplitter.Substitution),
        ("a[1;b]=2", CommandSplitter.UnknownWord),
        ("export a[1;b]=2", CommandSplitter.UnknownWord),

        ("a 2>$null", CommandSplitter.Redirection),
        ("a 2>/dev/nullb", CommandSplitter.Redirection),
        ("a 2>/dev/null/b", CommandSplitter.Redirection),
        ("a 12>/dev/null", CommandSplitter.Redirection),
        ("a >>/dev/null", CommandSplitter.Redirection),
        ("a &>/dev/null", CommandSplitter.Background),
        ("a *>&1", CommandSplitter.Redirection),
    ];

    /// <summary>All of them, whatever the shell.</summary>
    internal static IEnumerable<string> Examples =>
        AcceptedByBoth.Concat(AcceptedByPowerShell).Concat(AcceptedByBash).Select(example => example.Command)
            .Concat(RefusedByBoth.Concat(RefusedByPowerShell).Concat(RefusedByBash).Select(example => example.Command));

    private static IEnumerable<TestCaseData> Accepted() =>
        Cases(AcceptedByBoth, ShellSyntax.PowerShell).Concat(Cases(AcceptedByBoth, ShellSyntax.Bash))
            .Concat(Cases(AcceptedByPowerShell, ShellSyntax.PowerShell)).Concat(Cases(AcceptedByBash, ShellSyntax.Bash));

    private static IEnumerable<TestCaseData> Refused() =>
        Cases(RefusedByBoth, ShellSyntax.PowerShell).Concat(Cases(RefusedByBoth, ShellSyntax.Bash))
            .Concat(Cases(RefusedByPowerShell, ShellSyntax.PowerShell)).Concat(Cases(RefusedByBash, ShellSyntax.Bash));

    // The name is written out, because a test whose name has a control character in it is never run.
    private static IEnumerable<TestCaseData> Cases((string, string)[] examples, ShellSyntax syntax) =>
        examples.Select((example, i) => new TestCaseData(syntax, example.Item1, example.Item2)
            .SetArgDisplayNames(syntax.ToString(), $"{i + 1}: {Escape(example.Item1)}"));

    private static string Escape(string command) => string.Concat(
        command.Select(c => c is >= ' ' and <= '~' ? c.ToString() : $"\\u{(int)c:X4}"));

    [TestCaseSource(nameof(Accepted))]
    public void Accepts(ShellSyntax syntax, string command, string parts)
    {
        var split = CommandSplitter.Split(command, syntax);

        Assert.That(split.Reason, Is.Null);
        Assert.That(string.Join(" / ", split.Parts!.Select(part => string.Join('^', part.Words))), Is.EqualTo(parts));
    }

    [TestCaseSource(nameof(Refused))]
    public void CanOnlyBeRunOnce(ShellSyntax syntax, string command, string reason)
    {
        var split = CommandSplitter.Split(command, syntax);

        Assert.That(split.Parts, Is.Null);
        Assert.That(split.Reason, Is.EqualTo(reason));
    }

    [TestCase(ShellSyntax.PowerShell)]
    [TestCase(ShellSyntax.Bash)]
    public void PartsSayWhereTheyAre(ShellSyntax syntax)
    {
        const string command = "  a 'b; c' 2>&1 |b;  c  d\t; ";

        var parts = CommandSplitter.Split(command, syntax).Parts!;

        Assert.That(parts.Select(part => command.Substring(part.Start, part.Length)),
            Is.EqualTo(new[] { "a 'b; c' 2>&1", "b", "c  d" }));
    }

    [Test]
    public void PartStartsAtARedirectionBeforeTheProgram()
    {
        var part = CommandSplitter.Split("a; >/dev/null b c", ShellSyntax.Bash).Parts![1];

        Assert.That((part.Start, part.Length), Is.EqualTo((3, 14)));
    }
}
