using System.Text.Json;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Storage;

namespace Raccacodey.Agent.Tests.Storage;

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
            new ServerSettings("http://localhost:8080/v1", "secret", "qwen"), Shell: ShellKind.Sh, SystemPrompt: "Be brief.");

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
            new ServerSettings("http://localhost/v1", "secret", "qwen"),
            new PermissionSettings(AskBeforeEdits: true, AllowedCommands: ["dotnet build"]),
            ShellKind.GitBash,
            "Be brief."));

        using var json = JsonDocument.Parse(File.ReadAllText(_paths.SettingsFile));
        var server = json.RootElement.GetProperty("server");
        var permissions = json.RootElement.GetProperty("permissions");
        Assert.Multiple(() =>
        {
            Assert.That(server.GetProperty("url").GetString(), Is.EqualTo("http://localhost/v1"));
            Assert.That(server.GetProperty("apiKey").GetString(), Is.EqualTo("secret"));
            Assert.That(server.GetProperty("model").GetString(), Is.EqualTo("qwen"));
            Assert.That(permissions.GetProperty("askBeforeEdits").GetBoolean(), Is.True);
            Assert.That(permissions.GetProperty("allowAllCommands").GetBoolean(), Is.False);
            Assert.That(permissions.GetProperty("allowedCommands")[0].GetString(), Is.EqualTo("dotnet build"));
            Assert.That(json.RootElement.GetProperty("shell").GetString(), Is.EqualTo("gitBash"));
            Assert.That(json.RootElement.GetProperty("systemPrompt").GetString(), Is.EqualTo("Be brief."));
        });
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
