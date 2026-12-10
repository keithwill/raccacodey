using Raccacodey.Agent.Chat;

namespace Raccacodey.Agent.Tests.Chat;

public class DiffModelBuilderTests
{
    [TestCase("a\nb\nc\n", "a\nb\nc\n")]
    [TestCase("a\nb\nc\n", "a\r\nb\r\nc\r\n")]
    [TestCase("", "")]
    public void SameLines_AreNotADiff(string oldText, string newText)
    {
        var diff = DiffModelBuilder.Build(oldText, newText);

        Assert.That(diff.IsEmpty, Is.True);
        Assert.That(diff.IsTooLarge, Is.False);
    }

    [TestCase("", "a\n\nb\n", "+ 1 a", "+ 2 ", "+ 3 b")]
    [TestCase("", "a\r\nb", "+ 1 a", "+ 2 b")]
    [TestCase("a\nb\n", "", "- 1 a", "- 2 b")]
    [TestCase("a\n", "a\nb\n", "  1 1 a", "+ 2 b")]
    [TestCase("a\nb\nc\n", "a\nc\n", "  1 1 a", "- 2 b", "  3 2 c")]
    // The only difference is the end of the last line, which counts as one more line.
    [TestCase("a", "a\n", "  1 1 a", "+ 2 ")]
    public void Lines_HaveTheNumbersOfTheirOwnText(string oldText, string newText, params string[] expected)
    {
        var diff = DiffModelBuilder.Build(oldText, newText);

        Assert.That(Describe(diff), Is.EqualTo(expected));
        Assert.That(diff.Added, Is.EqualTo(expected.Count(line => line[0] == '+')));
        Assert.That(diff.Removed, Is.EqualTo(expected.Count(line => line[0] == '-')));
    }

    [Test]
    public void ChangedLines_AreRemovedFirstAndThenAdded()
    {
        var diff = DiffModelBuilder.Build("start\none\ntwo\nend\n", "start\nred\nblue\nend\n");

        Assert.That(Describe(diff), Is.EqualTo(new[] { "  1 1 start", "- 2 one", "- 3 two", "+ 2 red", "+ 3 blue", "  4 4 end" }));
        Assert.That(diff.Blocks.Select(block => block.IsUnchanged), Is.EqualTo(new[] { true, false, true }));
    }

    [Test]
    public void ChangedLine_MarksTheWordsThatDiffer()
    {
        var diff = DiffModelBuilder.Build("the quick brown fox\n", "the quick red fox\n");

        Assert.That(Describe(diff), Is.EqualTo(new[] { "- 1 the quick brown fox", "+ 1 the quick red fox" }));
        Assert.That(Changed(diff.Blocks[0].Lines[0]), Is.EqualTo(new[] { "brown" }));
        Assert.That(Changed(diff.Blocks[0].Lines[1]), Is.EqualTo(new[] { "red" }));
    }

    [Test]
    public void AddedLine_MarksNoWords() =>
        Assert.That(Changed(DiffModelBuilder.Build("", "some words").Blocks[0].Lines[0]), Is.Empty);

    [Test]
    public void LongUnchangedRun_IsABlockOfItsOwn()
    {
        var unchanged = string.Concat(Enumerable.Range(0, 30).Select(i => $"line{i}\n"));

        var diff = DiffModelBuilder.Build(unchanged, unchanged + "added\n");

        Assert.That(diff.Blocks.Select(block => (block.IsUnchanged, block.Lines.Count)), Is.EqualTo(new[] { (true, 30), (false, 1) }));
    }

    [TestCase(4, 100_001)] // Characters
    [TestCase(4001, 1)]    // Lines
    [TestCase(1, 20_001)]  // One line
    public void LargeText_IsTooLarge(int lines, int length)
    {
        var text = string.Concat(Enumerable.Repeat(new string('x', length) + "\n", lines));

        foreach (var diff in new[] { DiffModelBuilder.Build("", text), DiffModelBuilder.Build(text, "y") })
        {
            Assert.That(diff.IsTooLarge, Is.True);
            Assert.That(diff.IsEmpty, Is.False);
        }
    }

    private static string[] Describe(DiffDocument diff) =>
    [
        .. diff.Blocks.SelectMany(block => block.Lines).Select(line =>
        {
            var text = string.Concat(line.Segments.Select(segment => segment.Text));
            return line.Kind switch
            {
                DiffLineKind.Added => $"+ {line.NewNumber} {text}",
                DiffLineKind.Removed => $"- {line.OldNumber} {text}",
                _ => $"  {line.OldNumber} {line.NewNumber} {text}",
            };
        }),
    ];

    private static IEnumerable<string> Changed(DiffLine line) =>
        line.Segments.Where(segment => segment.IsChanged).Select(segment => segment.Text);
}
