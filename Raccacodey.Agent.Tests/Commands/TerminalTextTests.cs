using Raccacodey.Agent.Commands;

namespace Raccacodey.Agent.Tests.Commands;

public class TerminalTextTests
{
    /// <summary>Is never made, because only output above <see cref="CommandOutput.MaxWholeLength"/> is saved.</summary>
    private static readonly string NoFolder = Path.Combine(Path.GetTempPath(), "raccacodey-no-such-folder");

    [TestCase("a\r\nb\n\nc", "a\nb\n\nc")]
    [TestCase("a\r\r\nb", "a\nb")]
    [TestCase("10%\r50%\r100%\ndone", "100%\ndone")]
    [TestCase("long line\rshort", "short")]
    [TestCase("100%\r", "100%")]
    [TestCase("␛[31mred␛[0m ␛[1;38;5;12mbold␛[m", "red bold")]
    [TestCase("␛]0;title␇a␛]8;;https://example.com␛\\link␛]8;;␛\\", "alink")]
    [TestCase("␛(Ba␛=b", "ab")]
    [TestCase("a␛[31\nb␛]0;title\nc", "a\nb\nc")]
    [TestCase("50%␛[K\r␛[32m100%", "100%")]
    [TestCase("a\tb", "a\tb")]
    [TestCase("", "")]
    public void GivesPlainLines(string written, string expected)
    {
        // The real characters in the name of a test would keep it from running.
        written = written.Replace('␛', '\e').Replace('␇', '\a');
        Assert.Multiple(() =>
        {
            Assert.That(Read([written]), Is.EqualTo(expected));
            // However it arrives.
            Assert.That(Read(written.Select(character => character.ToString())), Is.EqualTo(expected));
        });
    }

    [Test]
    public void VeryLongLineStaysWhole()
    {
        var line = string.Concat(Enumerable.Repeat("😀", 5_000));

        Assert.That(Read([line + "\nb"]), Is.EqualTo(line + "\nb"));
    }

    [Test]
    public void RedrawingAVeryLongLineStartsANewOne()
    {
        var start = new string('a', 8_000);

        // Only what is still held can be replaced.
        Assert.That(Read([start + "bcd\r100%"]), Is.EqualTo(start + "bcd\n100%"));
    }

    [Test]
    public void TwoStreamsDoNotShareLines()
    {
        var output = new CommandOutput(NoFolder);
        var first = new TerminalText(output.Append);
        var second = new TerminalText(output.Append);

        first.Append("one, ");
        second.Append("error\npart");
        first.Append("two\n");
        first.Complete();
        second.Complete();

        Assert.That(output.Complete(), Is.EqualTo("error\none, two\npart"));
    }

    private string Read(IEnumerable<string> chunks)
    {
        var output = new CommandOutput(NoFolder);
        var text = new TerminalText(output.Append);
        foreach (var chunk in chunks) text.Append(chunk);
        text.Complete();
        return output.Complete();
    }
}
