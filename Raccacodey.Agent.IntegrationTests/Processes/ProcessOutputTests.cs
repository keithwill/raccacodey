using System.Text.Json;
using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.IntegrationTests.Tools;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Tests.Tools;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.IntegrationTests.Processes;

public class ProcessOutputTests
{
    private TemporaryFolder _data = null!;
    private List<ProcessOutput> _outputs = null!;

    [SetUp]
    public void SetUp()
    {
        _data = new TemporaryFolder();
        _outputs = [];
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var output in _outputs) output.Complete();
        _data.Dispose();
    }

    private string Folder => Path.Combine(_data.Path, "processes");

    private string FilePath(int number, string name = "web") => Path.Combine(Folder, $"{name}-{number}.txt");

    private string[] FileNames => [.. Directory.GetFiles(Folder).Select(path => Path.GetFileName(path)).Order()];

    [Test]
    public void ShortOutput_IsReturnedWholeAndSaved()
    {
        var output = Create();
        var write = output.AddStream();
        Assert.That(output.Read(), Is.EqualTo(new OutputSnapshot("", 0, [], null)).UsingPropertiesComparer());
        Assert.That(Directory.Exists(Folder), Is.False);

        write("\n\e[32mé → 日本 😀\e[0m\r\n10%\r");
        write("100%\n\n");

        Assert.That(output.Read(),
            Is.EqualTo(new OutputSnapshot("\né → 日本 😀\n100%\n", 0, [FilePath(1)], null)).UsingPropertiesComparer());
        Assert.That(Read(1), Is.EqualTo("\né → 日本 😀\n100%\n\n"));
    }

    [Test]
    public void LongOutput_OnlyTheLastIsReturned()
    {
        var output = Create();
        var write = output.AddStream();
        for (var i = 0; i < 3_000; i++) write(Line(i) + "\n");

        var all = output.Read();
        var end = output.Read(1_000);

        Assert.Multiple(() =>
        {
            // 1,001 lines would be 100,099 characters, without a line break at the end.
            Assert.That(all.Text, Is.EqualTo(string.Join('\n', Enumerable.Range(2_000, 1_000).Select(Line))));
            Assert.That(all.LeftOut, Is.EqualTo(200_000));
            Assert.That(end.Text, Is.EqualTo(string.Join('\n', Enumerable.Range(2_990, 10).Select(Line))));
            Assert.That(end.LeftOut, Is.EqualTo(299_000));
            Assert.That(Read(1).TrimEnd('\n').Split('\n'), Is.EqualTo(Enumerable.Range(0, 3_000).Select(Line)));
        });
    }

    [Test]
    public void UpToTheLimit_IsReturnedWhole()
    {
        var output = Create();
        var write = output.AddStream();
        write(new string('a', 49_999) + "\n" + new string('b', 50_000) + "\n");
        Assert.That(output.Read().Text, Has.Length.EqualTo(100_000));
        Assert.That(output.Read().LeftOut, Is.Zero);

        write("c");

        // The first line doesn't fit any more.
        Assert.That(output.Read().Text, Is.EqualTo(new string('b', 50_000) + "\nc"));
        Assert.That(output.Read().LeftOut, Is.EqualTo(50_000));
    }

    [Test]
    public void EmojiAtTheCut_IsLeftOutWhole()
    {
        var output = Create();
        var write = output.AddStream();
        var end = new string('b', 99_999);
        // Half of an emoji at a time.
        foreach (var character in new string('a', 150_000) + "😀" + end) write([character]);

        Assert.That(output.Read().Text == end, Is.True);
        Assert.That(output.Read().LeftOut, Is.EqualTo(150_002));
        Assert.That(output.Read(100).Text, Is.EqualTo(end[..100]));
    }

    [Test]
    public void UnfinishedLinesOfBothStreams_AreReturned()
    {
        var output = Create();
        var write = output.AddStream();
        var writeError = output.AddStream();

        writeError("Use another port? ");
        Assert.That(output.Read().Text, Is.EqualTo("Use another port? "));

        write("one\ntw");
        writeError("(y/n) ");
        Assert.That(output.Read().Text, Is.EqualTo("one\ntw\nUse another port? (y/n) "));
        Assert.That(output.Read(10), Is.EqualTo(
            new OutputSnapshot("rt? (y/n) ", 21, [FilePath(1)], null)).UsingPropertiesComparer());
        Assert.That(Read(1), Is.EqualTo("one\n"), "Only finished lines are saved");

        write("o\n");
        Assert.That(output.Read().Text, Is.EqualTo("one\ntwo\nUse another port? (y/n) "));

        output.Complete();
        Assert.That(output.Read().Text, Is.EqualTo("one\ntwo\nUse another port? (y/n) "));
        Assert.That(Read(1), Is.EqualTo("one\ntwo\nUse another port? (y/n) \n"));
    }

    /// <summary>The start of such a line is passed on before its end.</summary>
    [Test]
    public void VeryLongUnfinishedLine_StaysTogether()
    {
        var output = Create();
        var writeError = output.AddStream();
        var write = output.AddStream();
        var line = string.Concat(Enumerable.Range(0, 20_000).Select(i => (char)('a' + i % 26)));

        writeError("error");
        write(line);
        Assert.That(output.Read().Text, Is.EqualTo(line + "\nerror"));

        write("\n");
        Assert.That(output.Read().Text, Is.EqualTo(line + "\nerror"));
        Assert.That(Read(1), Is.EqualTo(line + "\n"));
    }

    [Test]
    public void ThirdFileRemovesTheFirst()
    {
        // Full after two lines.
        var output = Create(maxFileLength: 150);
        var write = output.AddStream();

        for (var i = 0; i < 4; i++) write(Line(i) + "\n");
        Assert.That(FileNames, Is.EqualTo(new[] { "web-1.txt", "web-2.txt" }));

        write(Line(4) + "\n");
        Assert.Multiple(() =>
        {
            Assert.That(FileNames, Is.EqualTo(new[] { "web-2.txt", "web-3.txt" }));
            Assert.That(output.Read().Files, Is.EqualTo(new[] { FilePath(2), FilePath(3) }));
            Assert.That(Read(2), Is.EqualTo($"{Line(2)}\n{Line(3)}\n"));
            Assert.That(Read(3), Is.EqualTo($"{Line(4)}\n"));
            Assert.That(output.Read().Text, Does.StartWith(Line(0)), "All of it is still in memory");
        });
    }

    [Test]
    public void FileIsFullAt10Megabytes()
    {
        const int limit = 10 * 1024 * 1024;
        var output = Create(maxFileLength: null);
        var write = output.AddStream();
        // Three bytes each.
        var line = new string('日', 1_000) + "\n";

        for (var i = 0; i < 3_600; i++) write(line);

        Assert.That(FileNames, Is.EqualTo(new[] { "web-1.txt", "web-2.txt" }));
        Assert.That(new FileInfo(FilePath(1)).Length, Is.InRange(limit, limit + 3_000));
    }

    [Test]
    public void LineWithoutEnd_IsSplitBetweenFiles()
    {
        var output = Create(maxFileLength: 10_000);
        var write = output.AddStream();

        write(new string('a', 100_000));

        // It arrives in pieces of 8,000.
        Assert.That(output.Read().Files, Has.Count.EqualTo(2));
        Assert.That(new FileInfo(output.Read().Files[0]).Length, Is.EqualTo(24_000));
    }

    [Test]
    [Platform("Win", Reason = "Elsewhere an open file can be deleted.")]
    public void FileThatIsBeingRead_IsDeletedLater()
    {
        // Full after every line.
        var output = Create(maxFileLength: 50);
        var write = output.AddStream();
        write(Line(1) + "\n" + Line(2) + "\n");

        // As read_file and grep do it.
        using (new FileStream(FilePath(1), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            write(Line(3) + "\n" + Line(4) + "\n");
            Assert.That(FileNames, Is.EqualTo(new[] { "web-1.txt", "web-3.txt", "web-4.txt" }));
            Assert.That(output.Read().Files, Is.EqualTo(new[] { FilePath(1), FilePath(3), FilePath(4) }));
            Assert.That(output.Read().FileError, Is.Null);
        }

        write(Line(5) + "\n");
        Assert.That(FileNames, Is.EqualTo(new[] { "web-4.txt", "web-5.txt" }));
    }

    [TestCase("a/b", "a-b")]
    [TestCase(@"..\a:b*", "..-a-b-", IncludePlatform = "Win")]
    [TestCase(".", ".")]
    [TestCase("..", "..")]
    [TestCase("con", "con")]
    [TestCase("日本 😀", "日本 😀")]
    public void NamesThatAreNotFileNames(string name, string expected)
    {
        var output = Create(name);

        output.AddStream()("text\n");

        Assert.That(FileNames, Is.EqualTo(new[] { expected + "-1.txt" }));
        Assert.That(output.Read().Files, Is.EqualTo(new[] { FilePath(1, expected) }));
        Assert.That(Read(1, expected), Is.EqualTo("text\n"));
    }

    [Test]
    public void NumbersThatAreInUse_AreSkipped()
    {
        // Full after every line.
        var first = Create("a/b", maxFileLength: 1);
        var second = Create("a-b", maxFileLength: 1);
        Directory.CreateDirectory(FilePath(2, "a-b"));
        var write = first.AddStream();

        write("1\n");
        second.AddStream()("2\n");
        write("3\n");

        Assert.That(first.Read().Files, Is.EqualTo(new[] { FilePath(1, "a-b"), FilePath(4, "a-b") }));
        Assert.That(second.Read().Files, Is.EqualTo(new[] { FilePath(3, "a-b") }));
        Assert.That(Read(1, "a-b") + Read(3, "a-b") + Read(4, "a-b"), Is.EqualTo("1\n2\n3\n"));
    }

    [Test]
    public void FolderThatCannotBeWritten_IsSaid()
    {
        // A file where the folder should be.
        _data.WriteFile("processes", "");
        var output = Create();
        var write = output.AddStream();

        write("one\n");
        write("two\n");

        var snapshot = output.Read();
        Assert.That(snapshot.Text, Is.EqualTo("one\ntwo"));
        Assert.That(snapshot.Files, Is.Empty);
        Assert.That(snapshot.FileError, Is.Not.Empty);
        Assert.That(output.Complete, Throws.Nothing);
    }

    [Test]
    public async Task GrepFindsALineThatWasJustWritten()
    {
        var output = Create();
        var write = output.AddStream();
        write("one\n");
        write("needle\n");

        var result = await new GrepTool().ExecuteAsync(
            JsonSerializer.SerializeToElement(new { pattern = "needle", path = Folder }),
            TestToolContext.Create(_data.Path), CancellationToken.None);

        Assert.That(result.Content, Is.EqualTo("processes/web-1.txt:2:needle\n"));
    }

    [Test]
    public void Changed_IsRaisedForEveryPieceUntilTheEnd()
    {
        var output = Create();
        var write = output.AddStream();
        var texts = new List<string>();
        output.Changed += () => texts.Add(output.Read().Text);

        write("a");
        write("");
        write("b\nc\n");
        output.Complete();
        write("d\n");

        Assert.That(texts, Is.EqualTo(new[] { "a", "ab\nc" }));
        Assert.That(output.Read().Text, Is.EqualTo("ab\nc"));
        Assert.That(Read(1), Is.EqualTo("ab\nc\n"));
    }

    [Test]
    public void StreamsOnSeveralThreads()
    {
        var output = Create();
        var writers = new[] { output.AddStream(), output.AddStream() };

        Parallel.For(0, 2, index =>
        {
            for (var i = 0; i < 2_000; i++)
            {
                writers[index]($"{index} ");
                writers[index]($"{i}\n");
                if (i % 100 == 0) output.Read();
            }
        });

        var expected = Enumerable.Range(0, 2_000).SelectMany(i => new[] { $"0 {i}", $"1 {i}" });
        Assert.That(output.Read().Text.Split('\n'), Is.EquivalentTo(expected));
        Assert.That(Read(1).TrimEnd('\n').Split('\n'), Is.EquivalentTo(expected));
    }

    private ProcessOutput Create(string name = "web", long? maxFileLength = 1_000_000)
    {
        var output = maxFileLength is { } length
            ? new ProcessOutput(Folder, name, length)
            : new ProcessOutput(Folder, name);
        _outputs.Add(output);
        return output;
    }

    /// <summary>What is in a file that can still be written to.</summary>
    private string Read(int number, string name = "web")
    {
        using var file = new FileStream(FilePath(number, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }

    /// <summary>99 characters, so 100 with a line break.</summary>
    private static string Line(int number) => $"line {number} ".PadRight(99, '.');
}
