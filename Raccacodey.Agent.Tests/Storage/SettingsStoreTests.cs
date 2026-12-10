using System.Text.Json;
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
        store.Save(new AppSettings(new ServerSettings("http://old/v1")));
        var settings = new AppSettings(new ServerSettings("http://localhost:8080/v1", "secret", "qwen"));

        store.Save(settings);

        Assert.That(store.Current, Is.EqualTo(settings));
        Assert.That(new SettingsStore(_paths).Current, Is.EqualTo(settings));
        // The temporary file is gone.
        Assert.That(Directory.EnumerateFileSystemEntries(_folder.Path), Is.EqualTo(new[] { _paths.SettingsFile }));
    }

    [Test]
    public void FileHasTheDocumentedShape()
    {
        new SettingsStore(_paths).Save(new AppSettings(new ServerSettings("http://localhost/v1", "secret", "qwen")));

        using var json = JsonDocument.Parse(File.ReadAllText(_paths.SettingsFile));
        var server = json.RootElement.GetProperty("server");
        Assert.Multiple(() =>
        {
            Assert.That(server.GetProperty("url").GetString(), Is.EqualTo("http://localhost/v1"));
            Assert.That(server.GetProperty("apiKey").GetString(), Is.EqualTo("secret"));
            Assert.That(server.GetProperty("model").GetString(), Is.EqualTo("qwen"));
        });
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
        store.Save(settings);
        // A folder in the temporary file's place makes writing fail.
        Directory.CreateDirectory(_paths.SettingsFile + ".tmp");

        Assert.That(() => store.Save(new AppSettings()), Throws.Exception);
        Assert.That(store.Current, Is.EqualTo(settings));
        Assert.That(new SettingsStore(_paths).Current, Is.EqualTo(settings));
    }
}
