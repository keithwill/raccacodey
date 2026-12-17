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
}
