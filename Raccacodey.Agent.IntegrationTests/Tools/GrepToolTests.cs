using System.Diagnostics;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.IntegrationTests.Tools;

public class GrepToolTests : ToolTests
{
    private readonly GrepTool _tool = new();

    [Test]
    public async Task FindsMatchingLines()
    {
        WriteFile("src/a.cs", "one\ntwo needle\nthree\nneedle four\n");
        WriteFile("b.txt", "nothing here\n");

        var result = await RunAsync(_tool, new { pattern = "needle" });

        Assert.That(result.IsError, Is.False, result.Content);
        Assert.That(result.Content, Is.EqualTo("src/a.cs:2:two needle\nsrc/a.cs:4:needle four\n"));
    }

    [Test]
    public async Task PathsAreRelativeToTheWorkingFolderOrAbsolute()
    {
        WriteFile("src/a.cs", "needle");
        var outside = WriteFile("../other/b.cs", "needle");

        Assert.That((await RunAsync(_tool, new { pattern = "needle", path = "src" })).Content,
            Is.EqualTo("src/a.cs:1:needle\n"));
        Assert.That((await RunAsync(_tool, new { pattern = "needle", path = "../other" })).Content,
            Is.EqualTo(Slashes(outside) + ":1:needle\n"));
    }

    [Test]
    public async Task SearchesASingleFile()
    {
        WriteFile("src/.gitignore", "*.log");
        WriteFile("src/a.log", "needle\nother\n");
        WriteFile("src/b.log", "needle\n");

        // The filters don't apply to a file that was named.
        var result = await RunAsync(_tool, new { pattern = "needle", path = "src/a.log", glob = "**/*.cs" });

        Assert.That(result.IsError, Is.False, result.Content);
        Assert.That(result.Content, Is.EqualTo("src/a.log:1:needle\n"));
    }

    [Test]
    public async Task SingleBinaryFileIsAnError()
    {
        WriteFile("data.bin", "needle\0");

        var result = await RunAsync(_tool, new { pattern = "needle", path = "data.bin" });

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.StartWith("Cannot search binary file"));
    }

    [Test]
    public async Task FiltersByGlobAndSkipsBinaryFiles()
    {
        WriteFile("a.cs", "Needle");
        WriteFile("a.txt", "needle");
        WriteFile("b.cs", "needle\0");

        Assert.That((await RunAsync(_tool, new { pattern = "needle", glob = "**/*.cs" })).Content,
            Is.EqualTo("(no matches)\n"));
        foreach (var on in new object[] { true, "true", "True" })
        {
            var result = await RunAsync(_tool, new { pattern = "needle", glob = "**/*.cs", case_insensitive = on });
            Assert.That(result.Content, Is.EqualTo("a.cs:1:Needle\n"));
        }
    }

    [Test]
    [Platform("Win", Reason = "Elsewhere an open file can still be read.")]
    public async Task FileInUseIsSkippedUnlessItWasNamed()
    {
        var path = WriteFile("a.txt", "needle");
        WriteFile("b.txt", "needle");
        using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.That((await RunAsync(_tool, new { pattern = "needle" })).Content, Is.EqualTo("b.txt:1:needle\n"));

        var named = await RunAsync(_tool, new { pattern = "needle", path = "a.txt" });
        Assert.That(named.IsError, Is.True);
        Assert.That(named.Content, Does.StartWith("Failed to search"));
    }

    [TestCase("path", "nope", "File or directory not found")]
    [TestCase("pattern", "(", "Invalid regex")]
    [TestCase("glob", "a/../b", "Invalid glob pattern")]
    [TestCase("max_matches", "many", "Argument 'max_matches' must be a whole number")]
    [TestCase("case_insensitive", "maybe", "Argument 'case_insensitive' must be true or false")]
    public async Task BadArgumentsAreErrors(string name, string value, string expected)
    {
        var arguments = new Dictionary<string, string> { ["pattern"] = "x", [name] = value };

        var result = await RunAsync(_tool, arguments);

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.StartWith(expected));
    }

    [Test]
    public async Task MaxMatchesCanBeQuoted()
    {
        WriteFile("a.txt", "x\nx\nx\n");

        var result = await RunAsync(_tool, new { pattern = "x", max_matches = "2" });

        Assert.That(result.Content, Is.EqualTo(
            "a.txt:1:x\na.txt:2:x\n…[stopped at 2 matches, so there may be more; narrow 'pattern', 'path' or 'glob']\n"));
    }

    [Test]
    public async Task StopsAtTheOutputLimit()
    {
        WriteFile("a.txt", string.Concat(Enumerable.Repeat(new string('x', 3000) + "\n", 100)));

        var result = await RunAsync(_tool, new { pattern = "x", max_matches = 1000 });

        var lines = Lines(result);
        Assert.That(lines[0], Is.EqualTo("a.txt:1:" + new string('x', 1000) + "…"));
        Assert.That(lines[..^1].Sum(line => line.Length + 1), Is.InRange(38_000, GrepTool.MaxOutputLength));
        Assert.That(lines[^1], Is.EqualTo(
            "…[stopped at 40,000 characters, so there may be more; narrow 'pattern', 'path' or 'glob']"));
    }

    [Test]
    public async Task TimeLimitReturnsWhatWasFound()
    {
        // Every line after the first takes the pattern a while, and all of them would take minutes.
        WriteFile("a.txt", "needle\n" + string.Concat(Enumerable.Repeat(new string('x', 22) + "\n", 20_000)));
        var tool = new GrepTool { TimeLimit = TimeSpan.FromSeconds(1) };

        var watch = Stopwatch.StartNew();
        var result = await RunAsync(tool, new { pattern = @"needle|^(x+)+\d" });

        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
        Assert.That(result.IsError, Is.False, result.Content);
        Assert.That(result.Content, Does.StartWith("a.txt:1:needle\n…[incomplete: stopped after 1 seconds"));
    }

    [Test]
    public async Task PatternThatTakesTooLongOnALineIsReported()
    {
        WriteFile("a.txt", "needle\n" + new string('x', 60) + "\nneedle\n");
        var tool = new GrepTool { LineTimeLimit = TimeSpan.FromMilliseconds(100) };

        var result = await RunAsync(tool, new { pattern = @"needle|^(x+)+\d" });

        Assert.That(result.Content, Does.StartWith(
            "a.txt:1:needle\n…[incomplete: the pattern took too long on a line in a.txt"));
    }

    [Test]
    public void CancellingThrows()
    {
        Assert.That(
            () => RunAsync(_tool, new { pattern = "x" }, new CancellationToken(canceled: true)),
            Throws.InstanceOf<OperationCanceledException>());
    }
}
