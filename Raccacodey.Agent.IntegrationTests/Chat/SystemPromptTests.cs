using System.Text;
using Raccacodey.Agent.Chat;
using Raccacodey.Agent.IntegrationTests.Storage;

namespace Raccacodey.Agent.IntegrationTests.Chat;

public class SystemPromptTests
{
    private const string CutNote = "\n\n[AGENTS.md was cut here, because it is longer than 32 KB. Use read_file to see the rest.]";

    private TemporaryFolder _folder = null!;

    [SetUp]
    public void SetUp() => _folder = new TemporaryFolder();

    [TearDown]
    public void TearDown() => _folder.Dispose();

    [Test]
    public void WithoutInstructions_EndsWithTheFolderAndTheShell()
    {
        var sections = Build(_folder.Path).Split("\n\n");

        Assert.That(sections, Has.Length.EqualTo(5));
        Assert.That(sections[0], Is.EqualTo("You are a coding assistant."));
        Assert.That(sections[1], Does.Contain("Markdown"));
        Assert.That(sections[2], Does.Contain("run_subagent"));
        Assert.That(sections[3], Is.EqualTo("Working folder: " + _folder.Path.Replace(Path.DirectorySeparatorChar, '/')));
        Assert.That(sections[4], Is.EqualTo("Commands run in: PowerShell 7"));
    }

    [Test]
    public void EditedText_ReplacesOnlyTheBuiltInText()
    {
        _folder.WriteFile("AGENTS.md", "Use tabs.");
        var builtIn = Build(_folder.Path);

        var prompt = Build(_folder.Path, "\nYou write games.\n\nBe brief.\n");

        Assert.That(builtIn, Does.StartWith(SystemPrompt.BuiltInText + "\n\nWhen a task has several parts"));
        Assert.That(prompt, Is.EqualTo("You write games.\n\nBe brief." + builtIn[SystemPrompt.BuiltInText.Length..]));
    }

    [TestCase("")]
    [TestCase(" \n")]
    public void BlankText_MeansTheBuiltInText(string text)
    {
        Assert.That(Build(_folder.Path, text), Is.EqualTo(Build(_folder.Path)));
    }

    [Test]
    public void OtherFoldersAndTheScratchFolder_ComeAfterTheWorkingFolder()
    {
        _folder.WriteFile("AGENTS.md", "Use tabs.");
        var assets = Path.Combine(_folder.Path, "assets, old");
        var tools = Path.Combine(_folder.Path, "tools");
        Directory.CreateDirectory(assets);
        File.WriteAllText(Path.Combine(assets, "AGENTS.md"), "Use spaces.");
        var root = _folder.Path.Replace(Path.DirectorySeparatorChar, '/');

        var prompt = SystemPrompt.Build(
            null, _folder.Path, [assets, tools], Path.Combine(_folder.Path, "scratch"), "Git Bash");

        Assert.That(prompt.Split("\n\n")[3..], Is.EqualTo(new[]
        {
            $"Working folder: {root}",
            $"You can also write in:\n- {root}/assets, old\n- {root}/tools",
            $"Put temporary files in: {root}/scratch",
            "Commands run in: Git Bash",
            "Use tabs.",
        }));
    }

    [Test]
    public void FolderThatDoesNotExistYet_Works()
    {
        Assert.That(Build(Path.Combine(_folder.Path, "scratch")), Does.EndWith("/scratch\n\nCommands run in: PowerShell 7"));
    }

    [Test]
    public void IncludesInstructions()
    {
        var without = Build(_folder.Path);
        _folder.WriteFile("AGENTS.md", "# Rules\n\nUse tabs. Être bref.\n");

        Assert.That(Build(_folder.Path), Is.EqualTo(without + "\n\n# Rules\n\nUse tabs. Être bref."));
    }

    [Test]
    public void BlankInstructions_AreLeftOut()
    {
        var without = Build(_folder.Path);
        _folder.WriteFile("AGENTS.md", " \n");

        Assert.That(Build(_folder.Path), Is.EqualTo(without));
    }

    [Test]
    public void InstructionsThatCanNotBeRead_AreLeftOut()
    {
        var without = Build(_folder.Path);
        var path = _folder.WriteFile("AGENTS.md", "Use tabs.");

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.That(Build(_folder.Path), Is.EqualTo(without));
    }

    [TestCase("AGENTS.md")]
    [TestCase("agents.md")]
    [TestCase("AGENT.md")]
    [TestCase("CLAUDE.md")]
    [TestCase("Claude.md")]
    public void InstructionsFile_CanHaveAnyOfTheNames(string name)
    {
        _folder.WriteFile(name, "Use tabs.");

        Assert.That(Build(_folder.Path), Does.EndWith("\n\nUse tabs."));
    }

    [Test]
    public void OnlyTheFirstInstructionsFile_IsUsed()
    {
        var without = Build(_folder.Path);
        _folder.WriteFile("CLAUDE.md", "From CLAUDE.");
        _folder.WriteFile("AGENT.md", "From AGENT.");
        Assert.That(Build(_folder.Path), Is.EqualTo(without + "\n\nFrom AGENT."));

        _folder.WriteFile("AGENTS.md", "From AGENTS.");
        Assert.That(Build(_folder.Path), Is.EqualTo(without + "\n\nFrom AGENTS."));
    }

    [Test]
    public void BlankInstructionsFile_IsPassedOver()
    {
        _folder.WriteFile("AGENTS.md", " \n");
        _folder.WriteFile("CLAUDE.md", "Use tabs.");

        Assert.That(Build(_folder.Path), Does.EndWith("\n\nUse tabs."));
    }

    [Test]
    public void InstructionsFileThatCanNotBeRead_IsPassedOver()
    {
        var path = _folder.WriteFile("AGENTS.md", "Use spaces.");
        _folder.WriteFile("CLAUDE.md", "Use tabs.");

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.That(Build(_folder.Path), Does.EndWith("\n\nUse tabs."));
    }

    [Test]
    public void NoteAboutTheCut_NamesTheFile()
    {
        _folder.WriteFile("CLAUDE.md", new string('a', SystemPrompt.MaxInstructionsLength) + "b");

        Assert.That(Build(_folder.Path), Does.EndWith(CutNote.Replace("AGENTS.md", "CLAUDE.md")));
    }

    [Test]
    public void InstructionsOfExactlyTheLimit_AreNotCut()
    {
        var text = new string('a', SystemPrompt.MaxInstructionsLength);
        _folder.WriteFile("AGENTS.md", text);

        Assert.That(Build(_folder.Path), Does.EndWith("\n\n" + text));
    }

    [Test]
    public void LongInstructions_AreCutWithANote()
    {
        _folder.WriteFile("AGENTS.md", new string('a', SystemPrompt.MaxInstructionsLength) + "b");

        Assert.That(Build(_folder.Path),
            Does.EndWith("\n\n" + new string('a', SystemPrompt.MaxInstructionsLength) + CutNote));
    }

    [Test]
    public void LongInstructions_AreNotCutInsideACharacter()
    {
        // Each is three bytes, and the limit isn't a multiple of three.
        _folder.WriteFile("AGENTS.md", new string('€', SystemPrompt.MaxInstructionsLength));

        var prompt = Build(_folder.Path);

        Assert.That(prompt, Does.EndWith("€" + CutNote));
        Assert.That(prompt, Does.Not.Contain("�"));
        Assert.That(prompt.Count(c => c == '€'), Is.EqualTo(SystemPrompt.MaxInstructionsLength / Encoding.UTF8.GetByteCount("€")));
    }

    /// <summary>For a chat that works in its scratch folder.</summary>
    private static string Build(string folder, string? text = null) =>
        SystemPrompt.Build(text, folder, [], folder, "PowerShell 7");
}
