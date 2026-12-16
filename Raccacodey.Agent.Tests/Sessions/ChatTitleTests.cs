using Raccacodey.Agent.Sessions;

namespace Raccacodey.Agent.Tests.Sessions;

public class ChatTitleTests
{
    [Test]
    public void TheUsersNameComesFirst()
    {
        Assert.That(ChatTitle.Get("Mine", "Hello"), Is.EqualTo("Mine"));
    }

    [Test]
    public void BeforeTheFirstMessageItIsANewChat()
    {
        Assert.That(ChatTitle.Get(null, null), Is.EqualTo("New chat"));
    }

    [TestCase("")]
    [TestCase("  \n ")]
    public void AMessageOfOnlyImagesIsANewChat(string message)
    {
        Assert.That(ChatTitle.Get(null, message), Is.EqualTo("New chat"));
    }

    [TestCase("Hello", "Hello")]
    [TestCase("  Hello  ", "Hello")]
    [TestCase("\n\nFirst line\nSecond line", "First line")]
    [TestCase("First line\r\nSecond line", "First line")]
    public void ItIsTheFirstLineOfTheMessage(string message, string title)
    {
        Assert.That(ChatTitle.Get(null, message), Is.EqualTo(title));
    }

    [Test]
    public void ALineOfTheLimitIsKeptWhole()
    {
        var line = new string('a', ChatTitle.MaxLength);

        Assert.That(ChatTitle.Get(null, line), Is.EqualTo(line));
    }

    [Test]
    public void ALongerLineIsCut()
    {
        var line = new string('a', ChatTitle.MaxLength - 2) + "  bcd";

        Assert.That(ChatTitle.Get(null, line), Is.EqualTo(new string('a', ChatTitle.MaxLength - 2) + "…"));
    }

    [Test]
    public void AnEmojiIsNotCutInHalf()
    {
        var line = new string('a', ChatTitle.MaxLength - 1) + "😀 more";

        Assert.That(ChatTitle.Get(null, line), Is.EqualTo(new string('a', ChatTitle.MaxLength - 1) + "…"));
    }

    [TestCase(null, null)]
    [TestCase("  ", null)]
    [TestCase("  Mine ", "Mine")]
    public void NormalizeTrimsAndTakesBlankAsNoName(string? entered, string? kept)
    {
        Assert.That(ChatTitle.Normalize(entered), Is.EqualTo(kept));
    }
}
