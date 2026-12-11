using Raccacodey.Agent.Commands;

namespace Raccacodey.Agent.Tests.Commands;

public class CommandTextTests
{
    [Test]
    public void MarkedParts_AreSegmentsOfTheirOwn() =>
        Assert.That(
            CommandText.Split("git status; dotnet build | cat", [0..10, 12..24]),
            Is.EqualTo(new[]
            {
                new CommandSegment("git status", true, false),
                new CommandSegment("; ", false, false),
                new CommandSegment("dotnet build", true, false),
                new CommandSegment(" | cat", false, false),
            }));

    [Test]
    public void InvisibleCharacters_AreCodes_AndKeepTheMark() =>
        Assert.That(
            CommandText.Split("a ‮b", [0..4]),
            Is.EqualTo(new[]
            {
                new CommandSegment("a ", true, false),
                new CommandSegment("U+202E", true, true),
                new CommandSegment("b", true, false),
            }));

    // As numbers, because a test with a control character in its arguments may never run.
    [TestCase(0x00, "U+0000")]
    [TestCase(0x1B, "U+001B")]
    [TestCase(0x0D, "U+000D")]
    [TestCase(0x85, "U+0085")]
    [TestCase(0xA0, "U+00A0")]
    [TestCase(0x200B, "U+200B")]
    [TestCase(0x2028, "U+2028")]
    [TestCase(0x2800, "U+2800")]
    [TestCase(0x3164, "U+3164")]
    [TestCase(0xFE0F, "U+FE0F")]
    [TestCase(0xD83D, "U+D83D")]
    [TestCase(0xE0041, "U+E0041")]
    public void Show_WritesOutWhatCannotBeSeen(int character, string code)
    {
        var text = character > char.MaxValue ? char.ConvertFromUtf32(character) : ((char)character).ToString();
        Assert.That(CommandText.Show($"a{text}b"), Is.EqualTo($"a{code}b"));
    }

    [Test]
    public void Show_LeavesTheRestAsItIs()
    {
        const string text = "echo \"é 日本 😀\"\t'x'\r\necho é\n";
        Assert.That(CommandText.Show(text), Is.EqualTo(text));
        Assert.That(CommandText.Split("", []), Is.Empty);
    }
}
