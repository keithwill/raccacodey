using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.IntegrationTests.Tools;

public class ListDirectoryToolTests : ToolTests
{
    private readonly ListDirectoryTool _tool = new();

    [Test]
    public async Task ListsDirectoriesFirstAndMarksThem()
    {
        WriteFile("b.txt");
        WriteFile("a.txt");
        WriteFile("sub/inner.txt");

        var result = await RunAsync(_tool, new { path = "." });

        Assert.That(result.IsError, Is.False, result.Content);
        Assert.That(Lines(result), Is.EqualTo(new[] { WorkingFolder + ":", "sub/", "a.txt", "b.txt" }));
    }

    [Test]
    public async Task EmptyDirectoryIsReported()
    {
        var result = await RunAsync(_tool, new { path = "." });

        Assert.That(result.IsError, Is.False);
        Assert.That(result.Content, Does.Contain("(empty)"));
    }

    [Test]
    public async Task MissingDirectoryIsAnError()
    {
        var result = await RunAsync(_tool, new { path = "nope" });

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.Contain("Directory not found"));
    }

    [Test]
    public async Task ListsOutsideTheWorkingFolder()
    {
        var result = await RunAsync(_tool, new { path = ".." });

        Assert.That(result.IsError, Is.False, result.Content);
        Assert.That(Lines(result), Is.EqualTo(new[] { OuterFolder + ":", "work/" }));
    }

    [Test]
    public async Task MaxResultsCanBeQuoted()
    {
        foreach (var name in new[] { "a", "b", "c" }) WriteFile(name);

        var result = await RunAsync(_tool, new { path = ".", max_results = "2" });

        Assert.That(result.Content, Does.EndWith("a\nb\n…[truncated at 2 entries; narrow with find_files or grep]\n"));
    }
}
