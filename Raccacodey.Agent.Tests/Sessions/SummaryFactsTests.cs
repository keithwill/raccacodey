using Raccacodey.Agent.Files;
using Raccacodey.Agent.Sessions;

namespace Raccacodey.Agent.Tests.Sessions;

public class SummaryFactsTests
{
    [Test]
    public void TheFoldersAndShellAreAlwaysThere()
    {
        var facts = Build(folders: [Path.Combine("one", "work"), Path.Combine("two", "other")]);

        Assert.That(facts, Is.EqualTo(new[]
        {
            "You can write in: one/work, two/other",
            "Commands run in: PowerShell 7",
        }));
    }

    [Test]
    public void RunningProcessesAreNamed()
    {
        var facts = Build(processes: ["server", "watcher"]);

        Assert.That(facts, Has.Member("Background processes that are running: server, watcher"));
    }

    [Test]
    public void ChangedFilesAreNamedOnceAsTheToolsShowThem()
    {
        var facts = Build(changed: ["C:\\work\\a.txt", "C:\\work\\b.txt", "C:\\work\\a.txt"]);

        // Each where it was changed last.
        Assert.That(facts, Has.Member("Files changed so far: shown:C:\\work\\b.txt, shown:C:\\work\\a.txt"));
    }

    [Test]
    public void FilesThatOnlyDifferInCaseAreOneWhereThatIsTheSamePath()
    {
        var facts = Build(changed: ["C:\\work\\A.txt", "C:\\work\\a.txt"]);

        var line = facts.Single(fact => fact.StartsWith("Files changed so far:", StringComparison.Ordinal));
        var expected = WriteRules.PathComparison == StringComparison.OrdinalIgnoreCase ? 1 : 2;
        Assert.That(line.Split(", "), Has.Length.EqualTo(expected));
    }

    [Test]
    public void OnlyTheLastChangedFilesAreNamed()
    {
        var changed = Enumerable.Range(1, SummaryFacts.MaxChangedFiles + 5).Select(number => $"f{number}").ToArray();

        var line = Build(changed: changed).Single(fact => fact.StartsWith("Files changed so far:", StringComparison.Ordinal));

        var names = line["Files changed so far: ".Length..].Split(", ");
        Assert.Multiple(() =>
        {
            Assert.That(names, Has.Length.EqualTo(SummaryFacts.MaxChangedFiles));
            Assert.That(names[0], Is.EqualTo("shown:f6"));
            Assert.That(names[^1], Is.EqualTo($"shown:f{SummaryFacts.MaxChangedFiles + 5}"));
        });
    }

    [Test]
    public void APausedSubagentIsLast()
    {
        var facts = Build(processes: ["server"], changed: ["a"], isSubagentPaused: true);

        Assert.That(facts[^1], Is.EqualTo(SummaryFacts.PausedSubagent));
    }

    private static string[] Build(
        string[]? folders = null, string[]? processes = null, string[]? changed = null, bool isSubagentPaused = false) =>
        SummaryFacts.Build(
            folders ?? ["C:\\work"], "PowerShell 7", processes ?? [], changed ?? [], path => $"shown:{path}",
            isSubagentPaused);
}
