using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.IntegrationTests.Tools;

/// <summary>Searches in a folder that has a link to its own parent.</summary>
public class FolderLinkTests : ToolTests
{
    private FolderLink _link = null!;

    [SetUp]
    public void CreateLink()
    {
        WriteFile("sub/a.txt", "needle");
        _link = new FolderLink(Path.Combine(WorkingFolder, "sub", "loop"), WorkingFolder);

        // The link works, so a search that followed it would find the file again.
        Assert.That(File.Exists(Path.Combine(_link.Path, "sub", "loop", "sub", "a.txt")), Is.True);
    }

    /// <summary>Removes only the link. This runs before the base class deletes the folders, so
    /// deleting them can't follow it.</summary>
    [TearDown]
    public void DeleteLink() => _link.Dispose();

    [Test]
    public async Task FindFilesEndsAndFindsEachFileOnce()
    {
        var result = await RunAsync(new FindFilesTool(), new { pattern = "**/*" });

        Assert.That(result.Content, Is.EqualTo("sub/a.txt\n"));
    }

    [Test]
    public async Task GrepEndsAndFindsEachMatchOnce()
    {
        var result = await RunAsync(new GrepTool(), new { pattern = "needle" });

        Assert.That(result.Content, Is.EqualTo("sub/a.txt:1:needle\n"));
    }

    [Test]
    public async Task LinkCanBeSearchedWhenItIsNamed()
    {
        var result = await RunAsync(new FindFilesTool(), new { pattern = "**/*", path = "sub/loop" });

        Assert.That(result.Content, Is.EqualTo("sub/loop/sub/a.txt\n"));
    }
}
