using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Storage;

namespace Raccacodey.Agent.Tests.Storage;

public class AppSettingsTests
{
    [Test]
    public void EditedPromptIsTrimmed() =>
        Assert.That(new AppSettings().WithSystemPrompt(" Be brief.\n").SystemPrompt, Is.EqualTo("Be brief."));

    [TestCase(null)]
    [TestCase(" \n")]
    [TestCase(SystemPrompt.BuiltInText)]
    [TestCase(SystemPrompt.BuiltInText + "\n")]
    public void BlankAndBuiltInPromptsAreNotKept(string? text) =>
        Assert.That(new AppSettings(SystemPrompt: "Be brief.").WithSystemPrompt(text).SystemPrompt, Is.Null);

    [TestCase(null, 100)]
    [TestCase(5, 5)]
    [TestCase(0, 1)]
    [TestCase(-7, 1)]
    [TestCase(10_000, 10_000)]
    [TestCase(10_001, 10_000)]
    public void RoundTripLimit_HasADefaultAndStaysInItsRange(int? saved, int expected) =>
        Assert.That(new AppSettings(MaxRoundTrips: saved).GetMaxRoundTrips(), Is.EqualTo(expected));

    [Test]
    public void YoloModeIsOffByDefault() => Assert.That(new PermissionSettings().YoloMode, Is.False);

    [Test]
    public void LongChatsAreSummarizedByDefault() => Assert.That(new AppSettings().SummarizesLongChats, Is.True);

    [Test]
    public void PrefixIsAddedOnceAndNormalized()
    {
        var permissions = new PermissionSettings(AskBeforeEdits: true).WithPrefix(" dotnet   build ").WithPrefix("git").WithPrefix("dotnet build");

        Assert.That(permissions.AllowedCommands, Is.EqualTo(new[] { "dotnet build", "git" }));
        Assert.That(permissions.AskBeforeEdits, Is.True);
    }

    [TestCase("b", "x", new[] { "a", "x", "c" })]
    [TestCase("b", "b", new[] { "a", "b", "c" })]
    [TestCase("b", "c", new[] { "a", "c" })]
    [TestCase("gone", "x", new[] { "a", "b", "c", "x" })]
    public void EditedPrefixTakesThePlaceOfTheOldOne(string replaced, string prefix, string[] expected) =>
        Assert.That(
            new PermissionSettings(AllowedCommands: ["a", "b", "c"]).WithPrefix(prefix, replaced).AllowedCommands,
            Is.EqualTo(expected));

    [TestCase("")]
    [TestCase("\"dotnet\" build")]
    [TestCase("git *")]
    public void InvalidPrefixIsRefused(string prefix) =>
        Assert.That(() => new PermissionSettings().WithPrefix(prefix), Throws.ArgumentException);

    [Test]
    public void PrefixIsRemoved() =>
        Assert.That(
            new PermissionSettings(AllowedCommands: ["a", "b", "a"]).WithoutPrefix("a").AllowedCommands,
            Is.EqualTo(new[] { "b" }));

    [Test]
    public void PrefixesOfAnEditedFile_LeaveOutNullsAndRepeatedOnes()
    {
        Assert.That(new PermissionSettings(AllowedCommands: ["a", null!, "git *", "a"]).GetPrefixes(), Is.EqualTo(new[] { "a", "git *" }));
        Assert.That(new PermissionSettings().GetPrefixes(), Is.Empty);
    }
}
