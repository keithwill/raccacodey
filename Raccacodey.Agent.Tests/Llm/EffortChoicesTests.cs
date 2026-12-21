using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Tests.Llm;

public class EffortChoicesTests
{
    private static readonly ReasoningLevels Three = new(["low", "medium", "high"], "medium");
    private static readonly ReasoningLevels Switch = new([ReasoningLevels.Off, ReasoningLevels.On], ReasoningLevels.On, IsSwitch: true);

    private static EffortChoices Answered(
        ReasoningLevels? levels, string? chosen = null, string? settings = null, bool isRunning = false) =>
        new(chosen, settings, isAnswered: true, levels, isRunning);

    private static string[] Names(EffortChoices choices) => [.. choices.Choices.Select(choice => choice.Name)];

    private static string? Chosen(EffortChoices choices) => choices.Choices.Single(choice => choice.IsChosen).Level;

    [Test]
    public void ReportedLevels_FollowDefault()
    {
        var choices = Answered(Three, chosen: "high");

        Assert.Multiple(() =>
        {
            Assert.That(choices.Choices, Is.EqualTo(new EffortChoice[]
            {
                new(null, "Default (Medium)", false),
                new("low", "Low", false),
                new("medium", "Medium", false),
                new("high", "High", true),
            }));
            Assert.That(choices.Note, Is.Null);
        });
    }

    [Test]
    public void WithoutAReport_HasTheCommonLevelsAndSaysSo()
    {
        var choices = Answered(null);

        Assert.Multiple(() =>
        {
            Assert.That(Names(choices), Is.EqualTo(
                new[] { "Default", "Off", "Minimal", "Low", "Medium", "High", "Extra high", "Max" }));
            Assert.That(Chosen(choices), Is.Null);
            Assert.That(choices.Note, Is.EqualTo(
                "The server doesn't say which levels this model has. It may refuse or ignore some."));
        });
    }

    [Test]
    public void ModelWithoutLevels_HasOnlyDefault()
    {
        var choices = Answered(ReasoningLevels.None);

        Assert.Multiple(() =>
        {
            Assert.That(Names(choices), Is.EqualTo(new[] { "Default" }));
            Assert.That(choices.Note, Is.EqualTo("This model has no levels to choose."));
        });
    }

    [Test]
    public void ModelThatIsAlwaysOn_HasOnlyDefault()
    {
        var choices = Answered(new ReasoningLevels([], ReasoningLevels.On, IsSwitch: true));

        Assert.Multiple(() =>
        {
            Assert.That(Names(choices), Is.EqualTo(new[] { "Default (On)" }));
            Assert.That(choices.Note, Is.EqualTo("This model has no levels to choose."));
        });
    }

    [Test]
    public void ModelThatIsOnlyOnOrOff_HasThoseNames()
    {
        var choices = Answered(Switch, chosen: ReasoningLevels.On);

        Assert.Multiple(() =>
        {
            Assert.That(Names(choices), Is.EqualTo(new[] { "Default (On)", "Off", "On" }));
            Assert.That(Chosen(choices), Is.EqualTo(ReasoningLevels.On));
            Assert.That(choices.ButtonText, Is.EqualTo("Reasoning effort: On, for this chat"));
        });
    }

    [Test]
    public void ChosenLevelThatIsntListed_IsAtTheEnd()
    {
        var choices = Answered(Three, chosen: "minimal");

        Assert.Multiple(() =>
        {
            Assert.That(choices.Choices, Has.Count.EqualTo(5));
            Assert.That(choices.Choices[^1], Is.EqualTo(
                new EffortChoice("minimal", "Minimal", true, "not listed by the server")));
            Assert.That(Chosen(choices), Is.EqualTo("minimal"));
        });
    }

    [Test]
    public void BeforeTheFirstAnswer_OffersDefault()
    {
        var choices = new EffortChoices(null, "high", isAnswered: false, null, isRunning: false);

        Assert.Multiple(() =>
        {
            Assert.That(Names(choices), Is.EqualTo(new[] { "Default (High)" }));
            Assert.That(choices.Note, Is.EqualTo("Asking the server…"));
        });
    }

    [Test]
    public void BeforeTheFirstAnswer_KeepsTheChosenLevel()
    {
        var choices = new EffortChoices("low", null, isAnswered: false, null, isRunning: false);

        Assert.That(choices.Choices, Is.EqualTo(new EffortChoice[] { new(null, "Default", false), new("low", "Low", true) }));
    }

    [TestCase(null, null, "Reasoning effort: Default (Medium)")]
    [TestCase(null, " ", "Reasoning effort: Default (Medium)")]
    [TestCase(" ", "high", "Reasoning effort: Default (High)")]
    [TestCase("high", "low", "Reasoning effort: High, for this chat")]
    public void ButtonText_SaysWhatCounts(string? chosen, string? settings, string expected)
    {
        var choices = Answered(Three, chosen, settings);

        Assert.Multiple(() =>
        {
            Assert.That(choices.ButtonText, Is.EqualTo(expected));
            Assert.That(choices.IsOwn, Is.EqualTo(chosen == "high"));
        });
    }

    [Test]
    public void ButtonText_WithNothingKnown_IsDefault() =>
        Assert.That(Answered(null).ButtonText, Is.EqualTo("Reasoning effort: Default"));

    [Test]
    public void ButtonText_WhileTheChatWorks_SaysWhenAChangeCounts() =>
        Assert.That(Answered(Three, "high", isRunning: true).ButtonText, Is.EqualTo(
            "Reasoning effort: High, for this chat. A change counts from your next message."));
}
