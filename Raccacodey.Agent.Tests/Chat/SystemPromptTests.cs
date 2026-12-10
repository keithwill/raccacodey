using System.Text;
using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Tests.Storage;

namespace Raccacodey.Agent.Tests.Chat;

public class SystemPromptTests
{
    private const string CutNote = "\n\n[AGENTS.md was cut here, because it is longer than 32 KB. Use read_file to see the rest.]";

    private TemporaryFolder _folder = null!;

    [SetUp]
    public void SetUp() => _folder = new TemporaryFolder();

    [TearDown]
    public void TearDown() => _folder.Dispose();

    [Test]
    public void WithoutInstructions_EndsWithTheWorkingFolder()
    {
        var sections = Build(_folder.Path).Split("\n\n");

        Assert.That(sections, Has.Length.EqualTo(3));
        Assert.That(sections[0], Is.EqualTo("You are a coding assistant."));
        Assert.That(sections[1], Does.Contain("Markdown"));
        Assert.That(sections[2], Is.EqualTo("Working folder: " + _folder.Path.Replace(Path.DirectorySeparatorChar, '/')));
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

        var prompt = SystemPrompt.Build(_folder.Path, [assets, tools], Path.Combine(_folder.Path, "scratch"));

        Assert.That(prompt.Split("\n\n")[2..], Is.EqualTo(new[]
        {
            $"Working folder: {root}",
            $"You can also write in:\n- {root}/assets, old\n- {root}/tools",
            $"Put temporary files in: {root}/scratch",
            "Use tabs.",
        }));
    }

    [Test]
    public void FolderThatDoesNotExistYet_Works()
    {
        Assert.That(Build(Path.Combine(_folder.Path, "scratch")), Does.EndWith("/scratch"));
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
    private static string Build(string folder) => SystemPrompt.Build(folder, [], folder);
}
