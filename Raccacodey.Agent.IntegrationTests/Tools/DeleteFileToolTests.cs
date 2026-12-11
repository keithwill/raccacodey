using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.IntegrationTests.Tools;

public class DeleteFileToolTests : WriteToolTests
{
    private readonly DeleteFileTool _tool = new();

    [Test]
    public async Task DeletesExistingFile()
    {
        var path = WriteFile("sub/doomed.txt", "x");

        var result = await RunAsync(_tool, new { path = "sub/doomed.txt" });

        Assert.That(result, Is.EqualTo(ToolResult.Ok("Deleted sub/doomed.txt")));
        Assert.That(File.Exists(path), Is.False);
        Assert.That(Recorded[^1]!.IsFinished, Is.True);
    }

    [Test]
    public async Task MissingFile_ReturnsError()
    {
        Assert.That(await RunAsync(_tool, new { path = "missing.txt" }), Is.EqualTo(ToolResult.Error("File not found: missing.txt")));
    }

    [Test]
    public async Task RefusesDirectory()
    {
        Directory.CreateDirectory(FullPath("subdir"));

        var result = await RunAsync(_tool, new { path = "subdir" });

        Assert.That(result, Is.EqualTo(ToolResult.Error("This is a folder, which can't be deleted: subdir")));
        Assert.That(Directory.Exists(FullPath("subdir")), Is.True);
    }

    [Test]
    public async Task OutsideTheFoldersIsAnError()
    {
        var outside = WriteFile("../outside.txt", "x");

        var result = await RunAsync(_tool, new { path = "../outside.txt" });

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.Contain("isn't in one of this chat's folders"));
        Assert.That(File.Exists(outside), Is.True);
    }

    [TestCase("link")]
    [TestCase("link/")]
    public async Task RefusesLink(string path)
    {
        var file = WriteFile("sub/a.txt", "x");
        using var link = new FolderLink(FullPath("link"), FullPath("sub"));

        var result = await RunAsync(_tool, new { path });

        Assert.That(result, Is.EqualTo(ToolResult.Error("This is a link, which can't be deleted: link")));
        Assert.That(new DirectoryInfo(link.Path).LinkTarget, Is.Not.Null);
        Assert.That(File.Exists(file), Is.True);
    }

    [Test]
    public async Task RefusesLinkWhoseTargetIsGone()
    {
        Directory.CreateDirectory(FullPath("sub"));
        using var link = new FolderLink(FullPath("link"), FullPath("sub"));
        Directory.Delete(FullPath("sub"));

        Assert.That((await RunAsync(_tool, new { path = "link" })).Content, Does.StartWith("This is a link"));
        Assert.That(new DirectoryInfo(link.Path).LinkTarget, Is.Not.Null);
    }

    [Test]
    public async Task DeletesFileInALinkedFolder()
    {
        var file = WriteFile("sub/a.txt", "x");
        using var link = new FolderLink(FullPath("link"), FullPath("sub"));

        var result = await RunAsync(_tool, new { path = "link/a.txt" });

        Assert.That(result, Is.EqualTo(ToolResult.Ok("Deleted link/a.txt")));
        Assert.That(File.Exists(file), Is.False);
    }
}
