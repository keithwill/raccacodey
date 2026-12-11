using Raccacodey.Agent.Commands;

namespace Raccacodey.Agent.Tests.Commands;

internal class CommandRulesTests
{
    private const ShellSyntax PowerShell = ShellSyntax.PowerShell;
    private const ShellSyntax Bash = ShellSyntax.Bash;

    // Prefixes

    [TestCase("dotnet build", "dotnet build")]
    [TestCase("  dotnet \t  build ", "dotnet build")]
    [TestCase("sed", "sed")]
    [TestCase(@".\build.ps1 -p:A=1", @".\build.ps1 -p:A=1")]
    [TestCase("./build.sh --a_b=c+d", "./build.sh --a_b=c+d")]
    [TestCase("npx prettier@3", "npx prettier@3")]
    [TestCase("git diff HEAD~1 HEAD^", "git diff HEAD~1 HEAD^")]
    [TestCase("%", "%")]
    [TestCase("\u00E9diteur", "\u00E9diteur")]
    public void PlainWordsAreAValidPrefix(string prefix, string expected) =>
        Assert.That(CommandRules.NormalizePrefix(prefix), Is.EqualTo(expected));

    [TestCase("")]
    [TestCase(" \t ")]
    [TestCase("dotnet \"build\"")]
    [TestCase("dotnet 'build'")]
    [TestCase("dotnet \u201Cbuild\u201D")]
    [TestCase("$a build")]
    [TestCase("dotnet $a")]
    [TestCase("dotnet *")]
    [TestCase("dotnet buil?")]
    [TestCase("dotnet [b]uild")]
    [TestCase("do`tnet build")]
    [TestCase("dotnet;")]
    [TestCase("dotnet | b")]
    [TestCase("dotnet && b")]
    [TestCase("dotnet > b")]
    [TestCase("dotnet 2>&1")]
    [TestCase("dotnet < b")]
    [TestCase("dotnet (b)")]
    [TestCase("dotnet {b}")]
    [TestCase("dotnet # b")]
    [TestCase("dotnet a,b")]
    [TestCase("dotnet\nbuild")]
    [TestCase("dotnet\u00A0build")]
    [TestCase("dotnet bu\u200Bild")]
    public void AnythingElseIsNotAValidPrefix(string prefix)
    {
        Assert.Multiple(() =>
        {
            Assert.That(CommandRules.NormalizePrefix(prefix), Is.Null);
            Assert.That(CommandRules.IsBroad(prefix), Is.False);
        });
    }

    // Matching

    [TestCase("dotnet build", "dotnet build")]
    [TestCase("dotnet build -c Release", "dotnet build")]
    [TestCase("dotnet   build", "dotnet build")]
    [TestCase("dotnet build", "  dotnet   build ")]
    [TestCase("dotnet build", "dotnet")]
    [TestCase("dotnet build 2>&1", "dotnet build")]
    [TestCase("dotnet build \"a b\" $c", "dotnet build")]
    [TestCase("dotnet build; dotnet test", "dotnet build", "dotnet test")]
    [TestCase("sed a", "sed")]
    public void PrefixCoversWhatStartsWithItsWords(string command, params string[] prefixes) =>
        AssertUncoveredInBoth(command, prefixes);

    [TestCase("dotnet buildx", "dotnet build")]
    [TestCase("dotnet Build", "dotnet build")]
    [TestCase("dotnet \"build\"", "dotnet build")]
    [TestCase("dotnet 'build'", "dotnet build")]
    [TestCase("dotnet b\"uil\"d", "dotnet build")]
    [TestCase("dotnet $build", "dotnet build")]
    [TestCase("dotnet", "dotnet build")]
    [TestCase("dotnet -v build", "dotnet build")]
    [TestCase("dotnet.exe build", "dotnet build")]
    [TestCase("./dotnet build", "dotnet build")]
    [TestCase("dotnet build")]
    public void PrefixDoesNotCoverOtherWords(string command, params string[] prefixes) =>
        AssertUncoveredInBoth(command, prefixes, command);

    [Test]
    public void EveryPartCounts()
    {
        AssertUncoveredInBoth("dotnet build; del *", ["dotnet build"], "del *");
        AssertUncoveredInBoth("a && dotnet build | b c || d", ["dotnet build", "d"], "a", "b c");
    }

    [Test]
    public void InvalidPrefixIsIgnored()
    {
        AssertUncoveredInBoth("dotnet $a", ["dotnet $a", "", "*"], "dotnet $a");
        AssertUncoveredInBoth("dotnet $a", ["dotnet $a", "dotnet"]);
    }

    [TestCase(PowerShell, true, true)]
    [TestCase(PowerShell, false, true)]
    [TestCase(Bash, true, true)]
    [TestCase(Bash, false, false)]
    public void ProgramIgnoresCaseOnWindowsAndInPowerShell(ShellSyntax syntax, bool isWindows, bool isCovered)
    {
        string[] uncovered = isCovered ? [] : ["DOTNET build"];
        Assert.That(FindUncovered(syntax, isWindows, "DOTNET build", "dotnet build"), Is.EqualTo(uncovered));
    }

    [Test]
    public void EscapedWordIsNotCovered()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FindUncovered(PowerShell, true, "dotnet bu`ild", "dotnet build"), Has.Count.EqualTo(1));
            Assert.That(FindUncovered(Bash, true, @"dotnet bu\ild", "dotnet build"), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void BackslashIsPlainOnlyInPowerShell()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FindUncovered(PowerShell, true, @".\build.ps1 a", @".\build.ps1"), Is.Empty);
            Assert.That(FindUncovered(Bash, true, @".\build.ps1 a", @".\build.ps1"), Has.Count.EqualTo(1));
        });
    }

    // Built-in filters

    private static readonly string[] PowerShellFilters =
    [
        "Select-String", "Select-Object", "Sort-Object", "Measure-Object", "Get-Content", "Out-String",
        "Format-Table", "Format-List", "Set-Location", "echo",
    ];

    private static readonly string[] PowerShellAliases =
        ["sls", "select", "sort", "measure", "gc", "cat", "type", "ft", "fl", "cd", "chdir", "sl"];

    private static readonly string[] BashFilters = ["grep", "head", "tail", "wc", "cut", "tr", "cat", "cd", "echo"];

    private static readonly string[] NoFilters =
    [
        "sed", "awk", "tee", "xargs", "find", "ForEach-Object", "%", "Where-Object", "Write-Output", "Tee-Object",
        "Out-File", "Set-Content", "sort.exe", "./cat",
    ];

    [TestCase(PowerShell, true)]
    [TestCase(PowerShell, false)]
    [TestCase(Bash, true)]
    [TestCase(Bash, false)]
    public void OnlyTheFiltersOfTheShellAreCovered(ShellSyntax syntax, bool isWindows)
    {
        string[] expected = syntax == Bash ? BashFilters
            : isWindows ? [.. PowerShellFilters, .. PowerShellAliases]
            : PowerShellFilters;
        // In Bash, "select" is a keyword, so the splitter doesn't accept it.
        var all = PowerShellFilters.Concat(PowerShellAliases).Concat(BashFilters).Concat(NoFilters).Distinct()
            .Where(name => syntax != Bash || name != "select");

        var covered = all.Where(name => FindUncovered(syntax, isWindows, name + " a").Count == 0);

        Assert.That(covered, Is.EquivalentTo(expected));
    }

    [TestCase("\"cat\" a")]
    [TestCase("c\"a\"t a")]
    [TestCase(@"c\at a")]
    [TestCase("$cat a")]
    public void FilterWithQuotesOrEscapesIsNotCovered(string command) =>
        Assert.That(FindUncovered(Bash, true, command), Is.EqualTo(new[] { command }));

    [Test]
    public void ExampleOfTheDesignNeedsOnlyOnePrefix()
    {
        const string command = "dotnet build src/Game.csproj 2>&1 | Select-String error";
        Assert.Multiple(() =>
        {
            Assert.That(FindUncovered(PowerShell, true, command), Is.EqualTo(new[] { "dotnet build src/Game.csproj 2>&1" }));
            Assert.That(FindUncovered(PowerShell, true, command, "dotnet build"), Is.Empty);
            Assert.That(FindUncovered(Bash, true, command, "dotnet build"), Is.EqualTo(new[] { "Select-String error" }));
        });
    }

    // Suggestions

    [Test]
    public void SuggestionsThatFitAreKept()
    {
        var (fitting, isEnough) = Fit("dotnet build | grep a && npm  test", [], " npm   test", "dotnet build", "npm test");
        Assert.Multiple(() =>
        {
            Assert.That(fitting, Is.EqualTo(new[] { "npm test", "dotnet build" }));
            Assert.That(isEnough, Is.True);
        });
    }

    [Test]
    public void SuggestionsForSomePartsAreNotEnough()
    {
        var (fitting, isEnough) = Fit("dotnet build; del a", [], "dotnet build");
        Assert.Multiple(() =>
        {
            Assert.That(fitting, Is.EqualTo(new[] { "dotnet build" }));
            Assert.That(isEnough, Is.False);
        });
    }

    [Test]
    public void SuggestionsThatDoNotFitAreDropped()
    {
        // Invalid, for no part, for a filter, and for a part that is already covered.
        var (fitting, isEnough) = Fit(
            "dotnet build; npm test | grep a", ["dotnet build"], "npm *", "npm run", "grep", "dotnet build", "npm test");
        Assert.Multiple(() =>
        {
            Assert.That(fitting, Is.EqualTo(new[] { "npm test" }));
            Assert.That(isEnough, Is.True);
        });
    }

    [Test]
    public void NoSuggestionsAreNotEnough()
    {
        var (fitting, isEnough) = Fit("dotnet build", []);
        Assert.Multiple(() =>
        {
            Assert.That(fitting, Is.Empty);
            Assert.That(isEnough, Is.False);
        });
    }

    // Broad prefixes

    [TestCase("python")]
    [TestCase("node")]
    [TestCase("powershell")]
    [TestCase("pwsh")]
    [TestCase("cmd")]
    [TestCase("bash")]
    [TestCase("sh")]
    [TestCase("npx")]
    [TestCase("sudo")]
    [TestCase("env")]
    [TestCase("xargs")]
    [TestCase("eval")]
    [TestCase("exec")]
    [TestCase("command")]
    [TestCase("source")]
    [TestCase(".")]
    [TestCase("Invoke-Expression")]
    [TestCase("iex")]
    [TestCase("Start-Process")]
    [TestCase("saps")]
    [TestCase("start")]
    [TestCase("ForEach-Object")]
    [TestCase("foreach")]
    [TestCase("%")]
    [TestCase("python -c")]
    [TestCase("node -e")]
    [TestCase("cmd /c")]
    [TestCase("cmd //c")]
    [TestCase("bash -c")]
    [TestCase("pwsh -Command")]
    [TestCase("powershell -NoProfile -ExecutionPolicy Bypass -Command")]
    [TestCase("powershell -ExecutionPolicy")]
    [TestCase("npx --yes")]
    [TestCase("timeout 60")]
    [TestCase("sudo bash -c")]
    [TestCase("cmd /c python")]
    [TestCase("  PYTHON ")]
    [TestCase("python3.12")]
    [TestCase("/usr/bin/python3")]
    [TestCase(@"C:\Python\python.exe -c")]
    public void BroadPrefixGetsAWarning(string prefix) => Assert.That(CommandRules.IsBroad(prefix), Is.True);

    [TestCase("dotnet")]
    [TestCase("dotnet build")]
    [TestCase("git")]
    [TestCase("sed")]
    [TestCase("python build.py")]
    [TestCase("python -m pytest")]
    [TestCase("python --version")]
    [TestCase("node .")]
    [TestCase("node -v")]
    [TestCase("npx prettier")]
    [TestCase("bash ./build.sh")]
    [TestCase("pwsh -File build.ps1")]
    [TestCase("cmd /c build.cmd")]
    [TestCase("sudo apt update")]
    [TestCase("command -v")]
    [TestCase("pythonic")]
    [TestCase("./")]
    [TestCase(@".\start.cmd")]
    public void OtherPrefixesGetNone(string prefix) => Assert.That(CommandRules.IsBroad(prefix), Is.False);

    private static void AssertUncoveredInBoth(string command, string[] prefixes, params string[] expected)
    {
        Assert.Multiple(() =>
        {
            Assert.That(FindUncovered(PowerShell, true, command, prefixes), Is.EqualTo(expected), "PowerShell");
            Assert.That(FindUncovered(Bash, true, command, prefixes), Is.EqualTo(expected), "Bash");
        });
    }

    private static List<string> FindUncovered(
        ShellSyntax syntax, bool isWindows, string command, params string[] prefixes) =>
        [
            .. new CommandRules(syntax, isWindows).FindUncovered(Split(command, syntax), prefixes)
                .Select(part => command.Substring(part.Start, part.Length)),
        ];

    private static (IReadOnlyList<string> Fitting, bool IsEnough) Fit(
        string command, string[] saved, params string[] suggestions)
    {
        var rules = new CommandRules(Bash, isWindows: true);
        var uncovered = rules.FindUncovered(Split(command, Bash), saved);
        var fitting = rules.FitSuggestions(uncovered, suggestions);
        return (fitting, rules.FindUncovered(uncovered, fitting).Count == 0);
    }

    private static IReadOnlyList<CommandPart> Split(string command, ShellSyntax syntax)
    {
        var split = CommandSplitter.Split(command, syntax);
        Assert.That(split.Parts, Is.Not.Null, split.Reason);
        return split.Parts!;
    }
}
