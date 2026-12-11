using System.Text.Json;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Storage;

namespace Raccacodey.Agent.IntegrationTests.Storage;

public class SettingsStoreTests
{
    private TemporaryFolder _folder = null!;
    private AppPaths _paths = null!;

    [SetUp]
    public void CreateFolder()
    {
        _folder = new TemporaryFolder();
        _paths = new AppPaths(_folder.Path);
    }

    [TearDown]
    public void DeleteFolder() => _folder.Dispose();

    [Test]
    public void FirstRunHasNoServerAndWritesNothing()
    {
        Assert.That(new SettingsStore(_paths).Current.Server, Is.Null);
        Assert.That(Directory.EnumerateFileSystemEntries(_folder.Path), Is.Empty);
    }

    [Test]
    public void SettingsSurviveASaveAndLoad()
    {
        var store = new SettingsStore(_paths);
        store.Update(_ => new AppSettings(new ServerSettings("http://old/v1")));
        var settings = new AppSettings(
            new ServerSettings("http://localhost:8080/v1", "secret", "qwen", 16_000), Shell: ShellKind.Sh, SystemPrompt: "Be brief.",
            MaxRoundTrips: 5, SummarizesLongChats: false);

        store.Update(_ => settings);

        Assert.That(store.Current, Is.EqualTo(settings));
        Assert.That(new SettingsStore(_paths).Current, Is.EqualTo(settings));
        // The temporary file is gone.
        Assert.That(Directory.EnumerateFileSystemEntries(_folder.Path), Is.EqualTo(new[] { _paths.SettingsFile }));
    }

    [Test]
    public void FileHasTheDocumentedShape()
    {
        new SettingsStore(_paths).Update(_ => new AppSettings(
            new ServerSettings("http://localhost/v1", "secret", "qwen", 16_000),
            new PermissionSettings(AskBeforeEdits: true, AllowedCommands: ["dotnet build"]),
            ShellKind.GitBash,
            "Be brief.",
            5,
            SummarizesLongChats: false));

        using var json = JsonDocument.Parse(File.ReadAllText(_paths.SettingsFile));
        var server = json.RootElement.GetProperty("server");
        var permissions = json.RootElement.GetProperty("permissions");
        Assert.Multiple(() =>
        {
            Assert.That(server.GetProperty("url").GetString(), Is.EqualTo("http://localhost/v1"));
            Assert.That(server.GetProperty("apiKey").GetString(), Is.EqualTo("secret"));
            Assert.That(server.GetProperty("model").GetString(), Is.EqualTo("qwen"));
            Assert.That(server.GetProperty("contextSize").GetInt32(), Is.EqualTo(16_000));
            Assert.That(permissions.GetProperty("askBeforeEdits").GetBoolean(), Is.True);
            Assert.That(permissions.GetProperty("allowAllCommands").GetBoolean(), Is.False);
            Assert.That(permissions.GetProperty("allowedCommands")[0].GetString(), Is.EqualTo("dotnet build"));
            Assert.That(json.RootElement.GetProperty("shell").GetString(), Is.EqualTo("gitBash"));
            Assert.That(json.RootElement.GetProperty("systemPrompt").GetString(), Is.EqualTo("Be brief."));
            Assert.That(json.RootElement.GetProperty("maxRoundTrips").GetInt32(), Is.EqualTo(5));
            Assert.That(json.RootElement.GetProperty("summarizesLongChats").GetBoolean(), Is.False);
        });
    }

    [Test]
    public void FileFromBeforeThereWasALimit_IsReadAndSavedWithoutOne()
    {
        File.WriteAllText(_paths.SettingsFile, """
            {
              "server": {
                "url": "http://localhost/v1"
              },
              "permissions": {
                "askBeforeEdits": true,
                "allowAllCommands": false
              },
              "shell": "gitBash",
              "systemPrompt": "Be brief."
            }
            """);

        var store = new SettingsStore(_paths);

        Assert.That(store.Current, Is.EqualTo(new AppSettings(
            new ServerSettings("http://localhost/v1"), new PermissionSettings(AskBeforeEdits: true),
            ShellKind.GitBash, "Be brief.")));
        Assert.That(store.Current.GetMaxRoundTrips(), Is.EqualTo(100));
        Assert.That(store.Current.SummarizesLongChats, Is.True);
        store.Update(settings => settings);
        Assert.That(File.ReadAllText(_paths.SettingsFile), Does.Not.Contain("oundTrips"));
    }

    [TestCase("-1", 1)]
    [TestCase("0", 1)]
    [TestCase("7", 7)]
    [TestCase("20000", 10_000)]
    [TestCase("99999999999999999999", 10_000)]
    [TestCase("-1e999", 1)]
    [TestCase("null", 100)]
    public void RoundTripLimitOfAnEditedFile_CountsAsTheNearestOne(string written, int expected)
    {
        File.WriteAllText(_paths.SettingsFile,
            $$"""{ "server": { "url": "http://localhost/v1" }, "maxRoundTrips": {{written}} }""");

        var settings = new SettingsStore(_paths).Current;

        Assert.That(settings.GetMaxRoundTrips(), Is.EqualTo(expected));
        Assert.That(settings.Server, Is.Not.Null);
    }

    [Test]
    public void FileFromBeforeThereWasAContextSize_IsReadAndSavedWithoutOne()
    {
        File.WriteAllText(_paths.SettingsFile, """{ "server": { "url": "http://localhost/v1", "model": "qwen" } }""");

        var store = new SettingsStore(_paths);

        Assert.That(store.Current.Server, Is.EqualTo(new ServerSettings("http://localhost/v1", Model: "qwen")));
        Assert.That(store.Current.Server!.GetContextSize(), Is.Null);
        store.Update(settings => settings);
        Assert.That(File.ReadAllText(_paths.SettingsFile), Does.Not.Contain("ontextSize"));
    }

    [TestCase("-1", 1_000)]
    [TestCase("16000", 16_000)]
    [TestCase("20000000", 10_000_000)]
    [TestCase("99999999999999999999", 10_000_000)]
    [TestCase("null", null)]
    public void ContextSizeOfAnEditedFile_CountsAsTheNearestOne(string written, int? expected)
    {
        File.WriteAllText(_paths.SettingsFile,
            $$"""{ "server": { "url": "http://localhost/v1", "contextSize": {{written}} } }""");

        Assert.That(new SettingsStore(_paths).Current.Server?.GetContextSize(), Is.EqualTo(expected));
        Assert.That(File.Exists(_paths.SettingsFile), Is.True);
    }

    [Test]
    public void FileFromBeforeThereWerePermissions_KeepsItsServer()
    {
        File.WriteAllText(_paths.SettingsFile, """
            {
              "server": {
                "url": "http://localhost/v1",
                "model": "qwen"
              }
            }
            """);

        Assert.That(new SettingsStore(_paths).Current,
            Is.EqualTo(new AppSettings(new ServerSettings("http://localhost/v1", null, "qwen"))));
    }

    [Test]
    public void UpdatesAtOnce_AreAllKept()
    {
        var store = new SettingsStore(_paths);
        var raised = 0;
        store.Changed += () => Interlocked.Increment(ref raised);
        string[] prefixes = [.. Enumerable.Range(0, 20).Select(number => $"tool{number}")];

        Parallel.ForEach(prefixes, prefix => store.Update(settings => settings with
        {
            Permissions = new PermissionSettings(AllowedCommands: [.. settings.Permissions?.AllowedCommands ?? [], prefix]),
        }));

        Assert.That(store.Current.Permissions!.AllowedCommands, Is.EquivalentTo(prefixes));
        Assert.That(new SettingsStore(_paths).Current.Permissions!.AllowedCommands, Is.EquivalentTo(prefixes));
        Assert.That(raised, Is.EqualTo(prefixes.Length));
    }

    [Test]
    public void Changed_ComesAfterTheNewSettingsAreCurrent()
    {
        var store = new SettingsStore(_paths);
        string? seen = null;
        store.Changed += () => seen = store.Current.SystemPrompt;

        store.Update(settings => settings with { SystemPrompt = "Be brief." });

        Assert.That(seen, Is.EqualTo("Be brief."));
    }

    [TestCase("")]
    [TestCase("{ \"server\": ")]
    [TestCase("null")]
    [TestCase("{ \"server\": \"http://localhost\" }")]
    [TestCase("{ \"server\": { \"model\": \"qwen\" } }")]
    [TestCase("{ \"server\": { \"url\": null } }")]
    [TestCase("{ \"maxRoundTrips\": \"many\" }")]
    public void InvalidFileIsSetAside(string content)
    {
        File.WriteAllText(_paths.SettingsFile, content);
        File.WriteAllText(_paths.InvalidSettingsFile, "from an earlier time");

        var store = new SettingsStore(_paths);

        Assert.Multiple(() =>
        {
            Assert.That(store.Current, Is.EqualTo(new AppSettings()));
            Assert.That(File.Exists(_paths.SettingsFile), Is.False);
            Assert.That(File.ReadAllText(_paths.InvalidSettingsFile), Is.EqualTo(content));
        });
    }

    [Test]
    public void FailedSaveThrowsAndKeepsTheOldSettings()
    {
        var settings = new AppSettings(new ServerSettings("http://localhost/v1"));
        var store = new SettingsStore(_paths);
        store.Update(_ => settings);
        var raised = 0;
        store.Changed += () => raised++;
        // A folder in the temporary file's place makes writing fail.
        Directory.CreateDirectory(_paths.SettingsFile + ".tmp");

        Assert.That(() => store.Update(_ => new AppSettings()), Throws.Exception);
        Assert.That(raised, Is.Zero);
        Assert.That(store.Current, Is.EqualTo(settings));
        Assert.That(new SettingsStore(_paths).Current, Is.EqualTo(settings));
    }
}
