using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Tests.Llm;

/// <summary>The rules for a server's words. <c>ServerProbeTests</c> has whole answers.</summary>
[TestFixture]
public class ReasoningLevelsTests
{
    [TestCase("max high low", "low high max", TestName = "Read_KnownLevels_AreSorted")]
    [TestCase("zeta high alpha none", "none high zeta alpha", TestName = "Read_UnknownNames_ComeLastInTheServersOrder")]
    [TestCase("off false low low", "none low", TestName = "Read_Repeated_CountsOnce")]
    [TestCase("on off high", "none high", TestName = "Read_OnWithNamedLevels_IsLeftOut")]
    [TestCase("off", "none", TestName = "Read_OnlyOff")]
    public void Read_NamedLevels(string words, string expected)
    {
        var levels = ReasoningLevels.Read(words.Split(' '), null)!;

        Assert.That(string.Join(' ', levels.Levels), Is.EqualTo(expected));
        Assert.That(levels.IsSwitch, Is.False);
        Assert.That(levels.Default, Is.Null);
    }

    [TestCase("on off", "none medium")]
    [TestCase("false true", "none medium")]
    [TestCase("on", "", Description = "always on, so there is nothing to choose")]
    public void Read_OnAndOff_IsASwitch(string words, string expected)
    {
        var levels = ReasoningLevels.Read(words.Split(' '), "on")!;

        Assert.That(string.Join(' ', levels.Levels), Is.EqualTo(expected));
        Assert.That(levels.IsSwitch, Is.True);
        Assert.That(levels.Default, Is.EqualTo("medium"));
    }

    [TestCase("off", "none")]
    [TestCase("high", "high")]
    [TestCase("true", null, Description = "doesn't say which level")]
    [TestCase(" ", null)]
    public void Read_Default_WithNamedLevels(string word, string? expected)
    {
        Assert.That(ReasoningLevels.Read(["off", "on", "low", "high"], word)!.Default, Is.EqualTo(expected));
    }

    [Test]
    public void Read_NoWords_SaysNothing()
    {
        Assert.That(ReasoningLevels.Read([], "high"), Is.Null);
        Assert.That(ReasoningLevels.Read(["", " "], "high"), Is.Null);
    }

    [Test]
    public void Names()
    {
        Assert.That(
            ReasoningLevels.Common.Select(level => ReasoningLevels.GetName(level)),
            Is.EqualTo(new[] { "Off", "Minimal", "Low", "Medium", "High", "Extra high", "Max" }));
        Assert.That(ReasoningLevels.GetName("ultra"), Is.EqualTo("ultra"), "as the server wrote it");
    }

    [Test]
    public void Names_OfASwitch_AreOffAndOn()
    {
        var levels = ReasoningLevels.Read(["on", "off"], null)!;

        Assert.That(levels.Levels.Select(level => ReasoningLevels.GetName(level, levels)), Is.EqualTo(new[] { "Off", "On" }));
    }
}
