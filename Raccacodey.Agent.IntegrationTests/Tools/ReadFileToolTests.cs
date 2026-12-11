using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.IntegrationTests.Tools;

public class ReadFileToolTests : ToolTests
{
    private readonly ReadFileTool _tool = new();

    [Test]
    public async Task ReadsExistingFile()
    {
        WriteFile("hello.txt", "hello world");

        var result = await RunAsync(_tool, new { path = "hello.txt" });

        Assert.That(result.IsError, Is.False, result.Content);
        Assert.That(result.Content, Is.EqualTo("     1\thello world\n"));
    }

    [Test]
    public async Task MissingFileIsAnError()
    {
        var result = await RunAsync(_tool, new { path = "missing.txt" });

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.Contain("File not found"));
    }

    [Test]
    public async Task MissingPathIsAnError()
    {
        var result = await RunAsync(_tool, new { });

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.Contain("Missing required argument 'path'"));
    }

    [Test]
    public async Task ReadsOutsideTheWorkingFolder()
    {
        var outside = WriteFile("../outside.txt", "outside content");

        foreach (var path in new[] { "../outside.txt", outside, Slashes(outside) })
        {
            var result = await RunAsync(_tool, new { path });

            Assert.That(result.IsError, Is.False, result.Content);
            Assert.That(result.Content, Is.EqualTo("     1\toutside content\n"));
        }
    }

    [Test]
    public async Task FolderSuggestsListDirectory()
    {
        var result = await RunAsync(_tool, new { path = "." });

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.Contain("list_directory"));
    }

    [Test]
    public async Task BinaryFileIsRefused()
    {
        WriteFile("data.bin", "a\0b");

        var result = await RunAsync(_tool, new { path = "data.bin" });

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.Contain("Cannot read binary file"));
    }

    [Test]
    [Platform("Win", Reason = "Elsewhere an open file can still be read.")]
    public async Task FileInUseIsNotCalledBinary()
    {
        var path = WriteFile("locked.txt", "text");
        using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var result = await RunAsync(_tool, new { path = "locked.txt" });

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.StartWith("Failed to read"));
    }

    [Test]
    public async Task OffsetAndLimitCanBeQuoted()
    {
        WriteFile("lines.txt", "one\ntwo\nthree\nfour\n");
        const string Expected = "     2\ttwo\n     3\tthree\n…[showing lines 2-3 of 4; use offset=4 to continue]\n";

        Assert.That((await RunAsync(_tool, new { path = "lines.txt", offset = 2, limit = 2 })).Content, Is.EqualTo(Expected));
        Assert.That((await RunAsync(_tool, new { path = "lines.txt", offset = "2", limit = "2" })).Content, Is.EqualTo(Expected));
    }

    [Test]
    public async Task OffsetOfTheWrongTypeIsAnError()
    {
        WriteFile("lines.txt", "one\ntwo\n");

        var result = await RunAsync(_tool, new { path = "lines.txt", offset = "second" });

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Is.EqualTo("Argument 'offset' must be a whole number."));
    }

    [Test]
    public async Task OffsetPastTheEndSaysHowLongTheFileIs()
    {
        WriteFile("lines.txt", "one\ntwo\n");

        var result = await RunAsync(_tool, new { path = "lines.txt", offset = 5 });

        Assert.That(result.Content, Is.EqualTo("(file has 2 lines; offset 5 is past end)"));
    }

    [Test]
    public async Task StopsAtTheLineLimit()
    {
        WriteFile("long.txt", string.Concat(Enumerable.Repeat("x\n", 2500)));

        var result = await RunAsync(_tool, new { path = "long.txt" });

        Assert.That(result.Content, Does.EndWith("  2000\tx\n…[showing lines 1-2000 of 2500; use offset=2001 to continue]\n"));
    }

    [Test]
    public async Task LongFileCanBeReadInPartsWithinTheOutputLimit()
    {
        // The short lines would still fit when a long one no longer does, and must not be returned
        // without it.
        var lines = Enumerable.Range(1, 100)
            .Select(i => i % 5 == 0 ? $"short {i}" : $"{i} " + new string('x', 3000))
            .ToArray();
        WriteFile("wide.txt", string.Join('\n', lines));

        var seen = new List<string>();
        var parts = 0;
        for (int? offset = 1; offset is not null; parts++)
        {
            var output = Lines(await RunAsync(_tool, new { path = "wide.txt", offset }));
            var more = output[^1].StartsWith("…[", StringComparison.Ordinal);

            var content = more ? output[..^1] : output;
            Assert.That(content.Sum(line => line.Length + 1), Is.LessThanOrEqualTo(ReadFileTool.MaxOutputLength));
            seen.AddRange(content.Select(line => line.Split('\t')[1]));

            offset = more ? int.Parse(output[^1].Split("offset=")[1].Split(' ')[0]) : null;
        }

        Assert.That(parts, Is.GreaterThan(1));
        Assert.That(seen, Is.EqualTo(lines.Select(line => line.Length > 2000 ? line[..2000] + "…" : line)));
    }
}
