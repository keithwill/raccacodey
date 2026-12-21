using System.Text.Json;
using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;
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
    public void FileFromBeforeThereWasAReasoningEffort_IsReadAndSavedWithoutOne()
    {
        var settings = Read("""{ "server": { "url": "http://localhost/v1", "model": "qwen", "contextSize": 16000 } }""");

        Assert.That(settings.Server, Is.EqualTo(new ServerSettings("http://localhost/v1", Model: "qwen", ContextSize: 16_000)));
        Assert.That(JsonSerializer.Serialize(settings, SettingsStore.JsonOptions), Does.Not.Contain("easoningEffort"));
    }

    [Test]
    public void ReasoningEffortIsSavedWithTheServer()
    {
        var settings = new AppSettings(new ServerSettings("http://localhost/v1", ReasoningEffort: "high"));

        var json = JsonSerializer.Serialize(settings, SettingsStore.JsonOptions);

        using var file = JsonDocument.Parse(json);
        Assert.That(file.RootElement.GetProperty("server").GetProperty("reasoningEffort").GetString(), Is.EqualTo("high"));
        Assert.That(Read(json), Is.EqualTo(settings));
    }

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

    [Test]
    public void RecentFoldersAreNoneByDefault() => Assert.That(new AppSettings().RecentFolders, Is.Null);

    [Test]
    public void NewFolderGoesToTheFrontAndRepeatedOnesDropOut()
    {
        var settings = new AppSettings(RecentFolders: ["C:\\one", "C:\\two"])
            .WithRecentFolder(@"C:\one\")
            .WithRecentFolder(@"C:\three");

        Assert.That(settings.GetRecentFolders(), Is.EqualTo(new[] { @"C:\three", @"C:\one", @"C:\two" }));
    }

    [Test]
    public void RecentFolders_AreCappedAtTheMaximum()
    {
        var settings = new AppSettings();
        for (var i = 0; i < AppSettings.MaxRecentFolders + 3; i++)
            settings = settings.WithRecentFolder($@"C:\folder{i}");

        Assert.That(settings.GetRecentFolders(), Has.Count.EqualTo(AppSettings.MaxRecentFolders));
        Assert.That(settings.GetRecentFolders(), Is.EqualTo(new[] { @"C:\folder10", @"C:\folder9", @"C:\folder8", @"C:\folder7", @"C:\folder6", @"C:\folder5", @"C:\folder4", @"C:\folder3" }));
    }

    [Test]
    public void RecentFoldersOfAnEditedFile_LeaveOutNullsAndRepeatedOnes()
    {
        Assert.That(
            new AppSettings(RecentFolders: ["C:\\a", null!, "C:\\b", "C:\\a"]).GetRecentFolders(),
            Is.EqualTo(new[] { "C:\\a", "C:\\b" }));
        Assert.That(new AppSettings().GetRecentFolders(), Is.Empty);
    }

    [Test]
    public void RecentFolderIsRemoved() =>
        Assert.That(
            new AppSettings(RecentFolders: ["C:\\a", "C:\\b"]).WithoutRecentFolder(@"C:\a").GetRecentFolders(),
            Is.EqualTo(new[] { "C:\\b" }));

    private static AppSettings Read(string json) =>
        JsonSerializer.Deserialize<AppSettings>(json, SettingsStore.JsonOptions)!;
}
