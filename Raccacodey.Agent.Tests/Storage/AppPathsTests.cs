using Raccacodey.Agent.Storage;

namespace Raccacodey.Agent.Tests.Storage;

[NonParallelizable] // Changes an environment variable.
public class AppPathsTests
{
    private string? _original;

    [SetUp]
    public void RememberVariable() =>
        _original = Environment.GetEnvironmentVariable(AppPaths.DataFolderVariable);

    [TearDown]
    public void RestoreVariable() =>
        Environment.SetEnvironmentVariable(AppPaths.DataFolderVariable, _original);

    [Test]
    public void VariableOverridesTheDataFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "raccacodey-override");
        Environment.SetEnvironmentVariable("RACCACODEY_DATA_DIR", folder);

        var paths = AppPaths.FromEnvironment();

        Assert.Multiple(() =>
        {
            Assert.That(paths.Root, Is.EqualTo(folder));
            Assert.That(paths.SettingsFile, Is.EqualTo(Path.Combine(folder, "settings.json")));
            Assert.That(paths.LockFile, Is.EqualTo(Path.Combine(folder, "raccacodey.lock")));
            Assert.That(paths.WebViewFolder, Is.EqualTo(Path.Combine(folder, "webview")));
            Assert.That(paths.ProcessesFolder, Is.EqualTo(Path.Combine(folder, "processes")));
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("  ")]
    public void WithoutTheVariableTheDataFolderIsInLocalAppData(string? value)
    {
        Environment.SetEnvironmentVariable("RACCACODEY_DATA_DIR", value);

        // Only compares paths. Nothing here may touch the real folder.
        var localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        Assert.That(AppPaths.FromEnvironment().Root, Is.EqualTo(Path.Combine(localAppData, "Raccacodey")));
    }

    [Test]
    public void RelativeFolderBecomesAbsolute()
    {
        Environment.SetEnvironmentVariable("RACCACODEY_DATA_DIR", "some-folder");

        Assert.That(AppPaths.FromEnvironment().Root, Is.EqualTo(Path.GetFullPath("some-folder")));
    }
}
