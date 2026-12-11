using System.Text;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.IntegrationTests.Storage;

namespace Raccacodey.Agent.IntegrationTests.Commands;

public class CommandOutputTests
{
    private TemporaryFolder _scratch = null!;
    private CommandOutput _output = null!;

    [SetUp]
    public void SetUp()
    {
        _scratch = new TemporaryFolder();
        _output = new CommandOutput(_scratch.Path);
    }

    [TearDown]
    public void TearDown()
    {
        _output.Complete();
        _scratch.Dispose();
    }

    private string OutputFolder => Path.Combine(_scratch.Path, "output");

    private string FilePath(int number = 1) => Path.Combine(OutputFolder, $"command-{number}.txt");

    private static string Shown(string path) => path.Replace('\\', '/');

    [Test]
    public void UpToTheLimit_IsReturnedWhole()
    {
        // 120 lines of 100 characters with their line breaks, and no line break at the end.
        for (var i = 0; i < 119; i++) _output.Append(Line(i), endsLine: true);
        _output.Append(Line(119) + "!", endsLine: true);

        var result = _output.Complete();

        Assert.That(result, Has.Length.EqualTo(12_000));
        Assert.That(result.Split('\n'), Has.Length.EqualTo(120));
        Assert.That(result, Does.EndWith(Line(119) + "!"));
        Assert.That(Directory.Exists(OutputFolder), Is.False);
    }

    [Test]
    public void OneMore_IsShortenedAtLineEndsAndSaved()
    {
        for (var i = 0; i < 119; i++) _output.Append(Line(i), endsLine: true);
        _output.Append(Line(119) + "!?", endsLine: true);

        var lines = _output.Complete().Split('\n');

        var saved = File.ReadAllLines(FilePath());
        Assert.Multiple(() =>
        {
            Assert.That(saved, Has.Length.EqualTo(120));
            Assert.That(lines[..30], Is.EqualTo(saved[..30]));
            // 9,000 characters back from the end is just inside line 30.
            Assert.That(lines[30], Is.EqualTo($"[100 characters left out. The full output is in {Shown(FilePath())}]"));
            Assert.That(lines[31..], Is.EqualTo(saved[31..]));
        });
    }

    [Test]
    public void LinesThatFitExactlyAreKept()
    {
        for (var i = 0; i < 200; i++) _output.Append(Line(i), endsLine: true);
        _output.Append(Line(200) + "!", endsLine: true);

        var lines = _output.Complete().Split('\n');

        Assert.That(lines[29], Is.EqualTo(Line(29)));
        Assert.That(lines[30], Does.StartWith("[8,100 characters left out."));
        Assert.That(lines[31], Is.EqualTo(Line(111)));
    }

    [Test]
    public void VeryLongLine_IsCutInside()
    {
        _output.Append("short", endsLine: true);
        var line = string.Concat(Enumerable.Range(0, 100_000).Select(i => (char)('a' + i % 26)));
        _output.Append(line, endsLine: true);

        var lines = _output.Complete().Split('\n');

        Assert.Multiple(() =>
        {
            Assert.That(lines, Has.Length.EqualTo(4));
            Assert.That(lines[0] + "\n" + lines[1], Is.EqualTo("short\n" + line[..2_994]));
            Assert.That(lines[2], Does.StartWith("[88,006 characters left out."));
            Assert.That(lines[3], Is.EqualTo(line[^9_000..]));
            Assert.That(File.ReadAllText(FilePath()), Is.EqualTo("short\n" + line));
        });
    }

    [Test]
    public void EmojiAtACut_IsLeftOutWhole()
    {
        // Of each emoji, one half is on either side of the cut.
        var start = new string('a', 2_999) + "😀";
        var end = "😀" + new string('b', 8_999);
        var text = start + new string('-', 1_000) + end;
        // Half of an emoji at a time.
        foreach (var character in text) _output.Append([character], endsLine: false);

        var result = _output.Complete();

        Assert.Multiple(() =>
        {
            Assert.That(result, Does.StartWith(new string('a', 2_999) + "\n[1,004 characters left out."));
            Assert.That(result, Does.EndWith("]\n" + new string('b', 8_999)));
            Assert.That(File.ReadAllText(FilePath()), Is.EqualTo(text));
        });
    }

    [Test]
    public void FileStopsAt20Megabytes()
    {
        const int limit = 20 * 1024 * 1024;
        // Three bytes each, so the limit is inside one.
        var line = new string('日', 10_000);
        for (var i = 0; i < 800; i++) _output.Append(line, endsLine: false);
        _output.Append("the end", endsLine: true);

        var result = _output.Complete();

        var saved = File.ReadAllBytes(FilePath());
        Assert.Multiple(() =>
        {
            Assert.That(saved, Has.Length.EqualTo(limit - limit % 3));
            Assert.That(Encoding.UTF8.GetString(saved).All(character => character == '日'));
            Assert.That(result, Does.Contain(
                $"The output was too long to save all of it. Its first 20 MB are in {Shown(FilePath())}]"));
            Assert.That(result, Does.EndWith("the end"));
            Assert.That(result, Has.Length.LessThan(12_500));
        });
    }

    [Test]
    public void FileThatCannotBeWritten_IsSaid()
    {
        // A file where the folder should be.
        _scratch.WriteFile("output", "");
        for (var i = 0; i < 200; i++) _output.Append(Line(i), endsLine: true);

        var result = _output.Complete();

        Assert.Multiple(() =>
        {
            Assert.That(result, Does.Contain("characters left out. The full output couldn't be saved: "));
            Assert.That(result, Does.Not.Contain("command-1.txt"));
            Assert.That(result, Does.StartWith(Line(0)));
            Assert.That(result, Does.EndWith(Line(199)));
        });
    }

    [Test]
    public void EachLongOutputGetsItsOwnFile()
    {
        var other = new CommandOutput(_scratch.Path);
        foreach (var output in new[] { _output, other }) output.Append(new string('a', 12_001), endsLine: true);

        Assert.That(_output.Complete(), Does.Contain(Shown(FilePath(1))));
        Assert.That(other.Complete(), Does.Contain(Shown(FilePath(2))));
    }

    /// <summary>99 characters, so 100 with a line break.</summary>
    private static string Line(int number) => $"line {number} ".PadRight(99, '.');
}
