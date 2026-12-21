using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Tests.Llm;

public class ServerEntryTests
{
    private const string Url = "http://box:8080/v1";

    private static ConnectResult Connected(params string[] models) => new(Url, models, null);

    private static ServerEntry ConnectedEntry(ServerSettings? saved = null, params string[] models)
    {
        var entry = new ServerEntry(saved);
        entry.SetUrl("box:8080");
        entry.StartConnecting();
        entry.FinishConnecting(Connected(models));
        return entry;
    }

    [Test]
    public void StartsWithWhatIsSaved()
    {
        var entry = new ServerEntry(new ServerSettings(Url, "secret", "qwen", 99));

        Assert.Multiple(() =>
        {
            Assert.That(entry.Url, Is.EqualTo(Url));
            Assert.That(entry.ApiKey, Is.EqualTo("secret"));
            Assert.That(entry.Model, Is.EqualTo("qwen"));
            Assert.That(entry.ContextSize, Is.EqualTo(ServerSettings.LowestContextSize));
            Assert.That(entry.Entered, Is.EqualTo(new ServerSettings(Url, "secret", "qwen", ServerSettings.LowestContextSize)));
            Assert.That(entry.ShowsContextSize, Is.True);
        });
    }

    [Test]
    public void NothingSaved_HasNothingToSave()
    {
        var entry = new ServerEntry(null);
        entry.SetUrl("box:8080");

        Assert.Multiple(() =>
        {
            Assert.That(entry.CanConnect, Is.True);
            Assert.That(entry.CanSave, Is.False);
            Assert.That(entry.Entered, Is.Null);
            Assert.That(entry.ShowsContextSize, Is.False);
        });
    }

    [TestCase("")]
    [TestCase("  ")]
    public void BlankUrl_CantConnect(string url)
    {
        var entry = new ServerEntry(null);
        entry.SetUrl(url);

        Assert.Multiple(() =>
        {
            Assert.That(entry.CanConnect, Is.False);
            Assert.That(entry.StartConnecting(), Is.False);
            Assert.That(entry.IsConnecting, Is.False);
        });
    }

    [Test]
    public void WhileConnecting_NothingElseCanStart()
    {
        var entry = new ServerEntry(new ServerSettings(Url));
        entry.StartConnecting();

        Assert.Multiple(() =>
        {
            Assert.That(entry.IsConnecting, Is.True);
            Assert.That(entry.StartConnecting(), Is.False);
            Assert.That(entry.CanSave, Is.False);
        });
    }

    [Test]
    public void SavedUrl_CanBeSavedAgain_UntilTheUrlOrKeyChanges()
    {
        var entry = new ServerEntry(new ServerSettings(Url, "secret"));
        entry.SetUrl($" {Url} ");
        entry.SetApiKey("secret ");
        Assert.That(entry.SavableUrl, Is.EqualTo(Url));

        entry.SetApiKey("other");
        Assert.That(entry.SavableUrl, Is.Null);
    }

    [Test]
    public void Connecting_SavesTheUrlThatAnswered()
    {
        var entry = ConnectedEntry(models: ["a", "b"]);

        Assert.Multiple(() =>
        {
            Assert.That(entry.IsConnecting, Is.False);
            Assert.That(entry.SavableUrl, Is.EqualTo(Url));
            Assert.That(entry.CanSave, Is.True);
            Assert.That(entry.Connected, Is.EqualTo(new ServerSettings(Url)));
            Assert.That(entry.SavesFailedUrl, Is.False);
        });
    }

    [Test]
    public void ChangingTheUrl_ForgetsTheConnection()
    {
        var entry = ConnectedEntry(models: ["a"]);
        entry.SetUrl("other");

        Assert.Multiple(() =>
        {
            Assert.That(entry.Result, Is.Null);
            Assert.That(entry.Connected, Is.Null);
            Assert.That(entry.SavableUrl, Is.Null);
        });
    }

    [Test]
    public void FailedConnection_CanBeSavedAnyway()
    {
        var entry = new ServerEntry(null);
        entry.SetUrl("box");
        entry.StartConnecting();
        entry.FinishConnecting(new ConnectResult(Url, [], "No answer."));

        Assert.Multiple(() =>
        {
            Assert.That(entry.SavesFailedUrl, Is.True);
            Assert.That(entry.Entered, Is.EqualTo(new ServerSettings(Url)));
            Assert.That(entry.Connected, Is.Null);
        });
    }

    [Test]
    public void CancelledConnection_LeavesNothingToSave()
    {
        var entry = new ServerEntry(null);
        entry.SetUrl("box");
        entry.StartConnecting();
        entry.FinishConnecting(null);

        Assert.Multiple(() =>
        {
            Assert.That(entry.IsConnecting, Is.False);
            Assert.That(entry.SavableUrl, Is.Null);
        });
    }

    [Test]
    public void OnlyModel_IsChosen_IfNoneIs()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ConnectedEntry(null, "qwen").Model, Is.EqualTo("qwen"));
            Assert.That(ConnectedEntry(new ServerSettings(Url, Model: "llama"), "qwen").Model, Is.EqualTo("llama"));
            Assert.That(ConnectedEntry(null, "qwen", "llama").Model, Is.Null);
        });
    }

    [Test]
    public void ModelHelp_SaysWhatTheServerHas()
    {
        Assert.Multiple(() =>
        {
            Assert.That(new ServerEntry(null).ModelHelp, Does.StartWith("Connect to list"));
            Assert.That(ConnectedEntry().ModelHelp, Does.StartWith("The server didn't list any models."));
            Assert.That(ConnectedEntry(null, "qwen").ModelHelp, Is.EqualTo("The only model on the server."));
            Assert.That(ConnectedEntry(null, "a", "b").ModelHelp, Does.StartWith("Choose one of the server's 2 models"));

            var unknown = ConnectedEntry(null, "a", "b");
            unknown.SetModel(" c ");
            Assert.That(unknown.ModelHelp, Is.EqualTo("The server doesn't list this model."));
        });
    }

    [Test]
    public void SettingTheModel_AsksForTheContextSizeAgain_OnlyWhenConnectedAndChanged()
    {
        var entry = ConnectedEntry(null, "a", "b");

        Assert.Multiple(() =>
        {
            Assert.That(entry.SetModel("a"), Is.True);
            Assert.That(entry.SetModel(" a "), Is.False);
            Assert.That(entry.SetModel(""), Is.True);
            Assert.That(new ServerEntry(null).SetModel("a"), Is.False);
        });
    }

    [Test]
    public void ReportedContextSize_WinsOverTheEnteredOne()
    {
        var entry = ConnectedEntry(new ServerSettings(Url, ContextSize: 8192), "qwen");
        entry.SetContextSizeAnswer(entry.Connected!, 32_768);

        Assert.Multiple(() =>
        {
            Assert.That(entry.ReportedContextSize, Is.EqualTo(32_768));
            Assert.That(entry.ShowsContextSize, Is.False);
            Assert.That(entry.Entered, Is.EqualTo(new ServerSettings(Url, Model: "qwen")));
        });
    }

    [Test]
    public void NoReportedContextSize_AsksTheUser()
    {
        var entry = ConnectedEntry(models: "qwen");
        entry.SetContextSizeAnswer(entry.Connected!, null);
        entry.ContextSize = 4096;

        Assert.Multiple(() =>
        {
            Assert.That(entry.ShowsContextSize, Is.True);
            Assert.That(entry.Entered, Is.EqualTo(new ServerSettings(Url, Model: "qwen", ContextSize: 4096)));
        });
    }

    [Test]
    public void ContextSizeAnswer_ForAnotherModel_IsIgnored()
    {
        var entry = ConnectedEntry(null, "a", "b");
        entry.SetModel("a");
        var asked = entry.Connected!;
        entry.SetModel("b");
        entry.SetContextSizeAnswer(asked, 32_768);
        Assert.That(entry.ReportedContextSize, Is.Null);

        // An answer that counted is kept for its model.
        entry.SetModel("a");
        entry.SetContextSizeAnswer(asked, 32_768);
        entry.SetModel("b");
        Assert.That(entry.ReportedContextSize, Is.Null);
        entry.SetModel("a");
        Assert.That(entry.ReportedContextSize, Is.EqualTo(32_768));
    }

    [TestCase(null, new[] { "Llama-3", "qwen", "qwen-coder" })]
    [TestCase(" ", new[] { "Llama-3", "qwen", "qwen-coder" })]
    [TestCase(" QWEN ", new[] { "qwen", "qwen-coder" })]
    [TestCase("lla", new[] { "Llama-3" })]
    [TestCase("gpt", new string[0])]
    public void FindModels_FindsThoseThatContainTheText(string? text, string[] expected) =>
        Assert.That(ConnectedEntry(null, "Llama-3", "qwen", "qwen-coder").FindModels(text), Is.EqualTo(expected));

    [Test]
    public void FindModels_BeforeConnecting_FindsNone() =>
        Assert.That(new ServerEntry(null).FindModels("a"), Is.Empty);

    [Test]
    public void Saving_SaysSo_UntilSomethingChanges()
    {
        var entry = ConnectedEntry(models: "qwen");
        entry.ContextSize = 4096;
        Assert.That(entry.ShowsSaved, Is.False);

        entry.MarkSaved(entry.Entered!);
        Assert.Multiple(() =>
        {
            Assert.That(entry.Saved, Is.EqualTo(new ServerSettings(Url, Model: "qwen", ContextSize: 4096)));
            Assert.That(entry.Url, Is.EqualTo(Url));
            Assert.That(entry.ShowsSaved, Is.True);
        });

        entry.ContextSize = 8192;
        Assert.That(entry.ShowsSaved, Is.False);
    }

    private static readonly ServerSettings SavedHigh = new(Url, Model: "qwen", ReasoningEffort: "high");

    private static void Connect(ServerEntry entry, string url, params string[] models)
    {
        entry.SetUrl(url);
        entry.StartConnecting();
        entry.FinishConnecting(new ConnectResult(url, models, null));
    }

    private static IEnumerable<string> GetNames(ServerEntry entry) => entry.EffortChoices.Select(choice => choice.Name);

    [TestCase("high", "high")]
    [TestCase(" ", null)]
    [TestCase(null, null)]
    public void SavedLevel_IsEntered(string? saved, string? expected)
    {
        var entry = new ServerEntry(SavedHigh with { ReasoningEffort = saved });

        Assert.Multiple(() =>
        {
            Assert.That(entry.ReasoningEffort, Is.EqualTo(expected));
            Assert.That(entry.Entered, Is.EqualTo(SavedHigh with { ReasoningEffort = expected }));
        });
    }

    [Test]
    public void AnotherModel_ResetsTheLevel_AndTheSavedOneBringsItBack()
    {
        var entry = new ServerEntry(SavedHigh);
        entry.SetModel(" qwen ");
        Assert.That(entry.ReasoningEffort, Is.EqualTo("high"));

        entry.SetModel("qwe");
        Assert.That(entry.ReasoningEffort, Is.Null);
        entry.SetReasoningEffort("low");
        entry.SetModel("llama");
        Assert.That(entry.ReasoningEffort, Is.Null);

        entry.SetModel("qwen");
        Assert.That(entry.ReasoningEffort, Is.EqualTo("high"));
    }

    [Test]
    public void AnotherUrl_ResetsTheLevel_OnceItIsConnectedTo()
    {
        var entry = new ServerEntry(SavedHigh);
        entry.SetUrl("http://other/v1");
        Assert.That(entry.ReasoningEffort, Is.EqualTo("high"));

        Connect(entry, "http://other/v1", "qwen");
        Assert.That(entry.ReasoningEffort, Is.Null);

        // The saved URL can be saved without connecting again.
        entry.SetUrl(Url);
        Assert.That(entry.Entered, Is.EqualTo(SavedHigh));
    }

    [Test]
    public void SameServerAndModel_KeepAnUnsavedLevel()
    {
        var entry = new ServerEntry(SavedHigh);
        entry.SetReasoningEffort("low");
        entry.SetApiKey("secret");
        Connect(entry, Url, "qwen", "llama");

        Assert.That(entry.Entered, Is.EqualTo(SavedHigh with { ApiKey = "secret", ReasoningEffort = "low" }));
    }

    [Test]
    public void LevelChosenBeforeTheFirstConnection_Stays()
    {
        var entry = new ServerEntry(null);
        entry.SetReasoningEffort("low");
        Connect(entry, Url, "qwen");

        Assert.That(entry.Entered, Is.EqualTo(new ServerSettings(Url, Model: "qwen", ReasoningEffort: "low")));
    }

    [Test]
    public void OnlyModel_ChosenForABlankOne_KeepsTheLevel()
    {
        var entry = new ServerEntry(SavedHigh with { Model = null });
        Connect(entry, Url, "qwen");

        Assert.That(entry.Entered, Is.EqualTo(SavedHigh));
    }

    [Test]
    public void Levels_AreTheCommonOnes_UntilTheServerAnswers()
    {
        string[] common = ["Default", "Off", "Minimal", "Low", "Medium", "High", "Extra high", "Max"];
        var entry = new ServerEntry(SavedHigh);
        Assert.That(GetNames(entry), Is.EqualTo(common));

        Connect(entry, Url, "qwen", "llama");
        Assert.That(GetNames(entry), Is.EqualTo(common));

        entry.SetReasoningLevelsAnswer(entry.Connected!, new ReasoningLevels(["none", "low"], "low"));
        Assert.Multiple(() =>
        {
            Assert.That(GetNames(entry), Is.EqualTo(new[] { "Default (Low)", "Off", "Low", "High" }));
            Assert.That(entry.EffortChoices[^1], Is.EqualTo(new EffortChoice("high", "High", true, "not listed by the server")));
            Assert.That(entry.ReasoningEffort, Is.EqualTo("high"));
        });

        entry.SetModel("llama");
        Assert.That(GetNames(entry), Is.EqualTo(common));
    }

    [Test]
    public void UnknownLevel_HasNoRemark_UntilTheServerAnswers()
    {
        var entry = new ServerEntry(SavedHigh with { ReasoningEffort = "ultra" });
        Assert.That(entry.EffortChoices[^1], Is.EqualTo(new EffortChoice("ultra", "ultra", true)));
    }

    [Test]
    public void LevelsAnswer_ForAnotherModel_IsIgnored()
    {
        var entry = ConnectedEntry(null, "a", "b");
        entry.SetModel("a");
        var asked = entry.Connected!;
        entry.SetModel("b");
        entry.SetReasoningLevelsAnswer(asked, new ReasoningLevels(["low"]));
        Assert.That(GetNames(entry), Has.Exactly(8).Items);

        entry.SetModel("a");
        Assert.That(GetNames(entry), Has.Exactly(8).Items);
        entry.SetReasoningLevelsAnswer(asked, new ReasoningLevels(["low"]));
        Assert.That(GetNames(entry), Is.EqualTo(new[] { "Default", "Low" }));
    }

    [Test]
    public void ChangingTheLevel_IsNoLongerSaved()
    {
        var entry = new ServerEntry(SavedHigh);
        entry.SetReasoningEffort("low");
        entry.MarkSaved(entry.Entered!);
        Assert.That(entry.ShowsSaved, Is.True);

        entry.SetReasoningEffort("");
        Assert.Multiple(() =>
        {
            Assert.That(entry.ReasoningEffort, Is.Null);
            Assert.That(entry.ShowsSaved, Is.False);
        });

        // What was just saved is what comes back.
        entry.SetModel("llama");
        entry.SetModel("qwen");
        Assert.Multiple(() =>
        {
            Assert.That(entry.ReasoningEffort, Is.EqualTo("low"));
            Assert.That(entry.ShowsSaved, Is.True);
        });
    }
}
