using Raccacodey.Agent.Files;
using Raccacodey.Agent.Storage;

namespace Raccacodey.Agent.Tests.Files;

/// <summary>Only compares paths. <c>WriteRulesLinkTests</c> has the links on a real disk.</summary>
public class WriteRulesTests
{
    private static readonly string Root = Path.GetPathRoot(Path.GetTempPath())!;
    private static readonly string Home = Path.Combine(Root, "home");
    private static readonly string Work = Path.Combine(Home, "work");
    private static readonly AppPaths Paths = new(Path.Combine(Home, "data"));
    private static readonly Guid Chat = Guid.NewGuid();

    [Test]
    public void FolderAndEverythingInItIsAllowed()
    {
        var other = Path.Combine(Root, "other");
        Assert.Multiple(() =>
        {
            Assert.That(Check(Path.Combine(Work, "a.txt"), Work), Is.EqualTo(WriteAccess.Folder));
            Assert.That(Check(Path.Combine(Work, "sub", "dir", "a.txt"), Work), Is.EqualTo(WriteAccess.Folder));
            Assert.That(Check(Work, Work), Is.EqualTo(WriteAccess.Folder));
            Assert.That(Check(Path.Combine(other, "a.txt"), Work, other), Is.EqualTo(WriteAccess.Folder));
        });
    }

    [Test]
    public void AnywhereElseAsks()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Check(Path.Combine(Home, "a.txt"), Work), Is.EqualTo(WriteAccess.Ask));
            Assert.That(Check(Home, Work), Is.EqualTo(WriteAccess.Ask));
            Assert.That(Check(Path.Combine(Work, "a.txt")), Is.EqualTo(WriteAccess.Ask));
        });
    }

    [Test]
    public void SiblingWithTheSameStartIsNotInside()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Check(Path.Combine(Work + "2", "a.txt"), Work), Is.EqualTo(WriteAccess.Ask));
            Assert.That(Check(Path.Combine(Paths.Root + "2", "a.txt")), Is.EqualTo(WriteAccess.Ask));
            Assert.That(Check(Path.Combine(Paths.ScratchFolder(Chat) + "2", "a.txt")), Is.EqualTo(WriteAccess.Refused));
        });
    }

    [Test]
    public void DriveCanBeAFolder()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Check(Path.Combine(Root, "a.txt"), Root), Is.EqualTo(WriteAccess.Folder));
            Assert.That(Check(Path.Combine(Work, "a.txt"), Root), Is.EqualTo(WriteAccess.Folder));
            Assert.That(Check(Paths.SettingsFile, Root), Is.EqualTo(WriteAccess.Refused));
        });
    }

    [Test]
    public void CaseOnlyMattersOnLinux()
    {
        var caseMatters = OperatingSystem.IsLinux();
        Assert.Multiple(() =>
        {
            Assert.That(
                Check(Path.Combine(Home, "WORK", "a.txt"), Work),
                Is.EqualTo(caseMatters ? WriteAccess.Ask : WriteAccess.Folder));
            Assert.That(
                Check(Path.Combine(Home, "DATA", "settings.json"), Home),
                Is.EqualTo(caseMatters ? WriteAccess.Folder : WriteAccess.Refused));
        });
    }

    [Test]
    public void OwnScratchFolderIsAllowedWithoutAnyFolder()
    {
        var file = Path.Combine(Paths.ScratchFolder(Chat), "a.txt");

        Assert.Multiple(() =>
        {
            Assert.That(Check(file), Is.EqualTo(WriteAccess.Scratch));
            Assert.That(Check(file, Home), Is.EqualTo(WriteAccess.Scratch));
        });
    }

    [Test]
    public void RestOfTheDataFolderIsRefusedEvenInAFolderOfTheChat()
    {
        // The home folder holds the data folder. The data folder itself can be added too.
        string[] folders = [Home, Paths.Root];
        Assert.Multiple(() =>
        {
            Assert.That(Check(Paths.Root, folders), Is.EqualTo(WriteAccess.Refused));
            Assert.That(Check(Paths.SettingsFile, folders), Is.EqualTo(WriteAccess.Refused));
            Assert.That(Check(Paths.ChatFile(Chat), folders), Is.EqualTo(WriteAccess.Refused));
            Assert.That(Check(Path.Combine(Paths.SessionFolder(Chat), "backups", "1"), folders), Is.EqualTo(WriteAccess.Refused));
            Assert.That(Check(Paths.SettingsFile), Is.EqualTo(WriteAccess.Refused));
        });
    }

    [Test]
    public void ScratchFolderOfAnotherChatIsRefused()
    {
        var file = Path.Combine(Paths.ScratchFolder(Guid.NewGuid()), "a.txt");

        Assert.That(Check(file, Home), Is.EqualTo(WriteAccess.Refused));
    }

    private static WriteAccess Check(string path, params string[] folders) =>
        WriteRules.Check(path, Paths.ScratchFolder(Chat), Paths.Root, folders);
}
