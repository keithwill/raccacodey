using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.IntegrationTests.Tools;

public class FindFilesToolTests : ToolTests
{
    private readonly FindFilesTool _tool = new();

    [Test]
    public async Task FindsFilesByGlob()
    {
        WriteFile("b.cs");
        WriteFile("src/deep/a.cs");
        WriteFile("src/readme.md");

        var result = await RunAsync(_tool, new { pattern = "**/*.cs" });

        Assert.That(result.IsError, Is.False, result.Content);
        Assert.That(result.Content, Is.EqualTo("b.cs\nsrc/deep/a.cs\n"));
    }

    [Test]
    public async Task PathsAreRelativeToTheWorkingFolderAndNotTheFolderSearched()
    {
        WriteFile("src/deep/a.cs", "content");

        var result = await RunAsync(_tool, new { pattern = "**/*.cs", path = "src" });

        Assert.That(result.Content, Is.EqualTo("src/deep/a.cs\n"));
        var read = await RunAsync(new ReadFileTool(), new { path = result.Content.Trim() });
        Assert.That(read.Content, Does.Contain("content"));
    }

    [Test]
    public async Task PathsOutsideTheWorkingFolderAreAbsolute()
    {
        var outside = WriteFile("../other/a.cs", "content");

        var result = await RunAsync(_tool, new { pattern = "*.cs", path = "../other" });

        Assert.That(result.Content, Is.EqualTo(Slashes(outside) + "\n"));
        var read = await RunAsync(new ReadFileTool(), new { path = result.Content.Trim() });
        Assert.That(read.Content, Does.Contain("content"));
    }

    [Test]
    public async Task NothingFound()
    {
        var result = await RunAsync(_tool, new { pattern = "**/*.cs" });

        Assert.That(result.IsError, Is.False);
        Assert.That(result.Content, Is.EqualTo("(no matches)\n"));
    }

    [Test]
    public async Task MissingFolderIsAnError()
    {
        var result = await RunAsync(_tool, new { pattern = "*", path = "nope" });

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.Contain("Directory not found"));
    }

    [Test]
    public async Task InvalidGlobIsAnError()
    {
        var result = await RunAsync(_tool, new { pattern = "src/../*.cs" });

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.StartWith("Invalid glob pattern"));
    }

    [Test]
    public async Task GitignoreIsHonoredUnlessTurnedOff()
    {
        // The second rule isn't valid, and must not stop the others from working.
        WriteFile(".gitignore", "# comment\n[z-a].txt\n*.log\n/generated/\n");
        WriteFile("a.log");
        WriteFile("a.txt");
        WriteFile("generated/b.txt");

        Assert.That((await RunAsync(_tool, new { pattern = "**/*.*" })).Content, Is.EqualTo(".gitignore\na.txt\n"));
        foreach (var off in new object[] { false, "false" })
        {
            var all = await RunAsync(_tool, new { pattern = "**/*.*", respect_gitignore = off });
            Assert.That(all.Content, Is.EqualTo(".gitignore\na.log\na.txt\ngenerated/b.txt\n"));
        }
    }

    [Test]
    public async Task BuildFoldersAreSkippedButNotFilesWithTheirNames()
    {
        WriteFile("bin/a.txt");
        WriteFile("src/node_modules/a.txt");
        WriteFile("src/out");

        Assert.That((await RunAsync(_tool, new { pattern = "**/*" })).Content, Is.EqualTo("src/out\n"));
        Assert.That((await RunAsync(_tool, new { pattern = "**/*", path = "bin" })).Content, Is.EqualTo("bin/a.txt\n"));
    }

    [Test]
    public async Task MaxResultsCanBeQuoted()
    {
        foreach (var name in new[] { "a", "b", "c" }) WriteFile(name);

        var result = await RunAsync(_tool, new { pattern = "*", max_results = "2" });

        Assert.That(Lines(result), Has.Length.EqualTo(3));
        Assert.That(result.Content, Does.EndWith("…[truncated at 2 matches; narrow 'path' or 'pattern']\n"));
    }

    [Test]
    public async Task TimeLimitReturnsAnIncompleteResult()
    {
        WriteFile("a.txt");

        var result = await RunAsync(new FindFilesTool { TimeLimit = TimeSpan.Zero }, new { pattern = "**/*" });

        Assert.That(result.IsError, Is.False, result.Content);
        Assert.That(result.Content, Does.StartWith("(no matches so far)\n…[incomplete: stopped after 0 seconds"));
    }

    [Test]
    public void CancellingThrows()
    {
        Assert.That(
            () => RunAsync(_tool, new { pattern = "**/*" }, new CancellationToken(canceled: true)),
            Throws.InstanceOf<OperationCanceledException>());
    }
}
