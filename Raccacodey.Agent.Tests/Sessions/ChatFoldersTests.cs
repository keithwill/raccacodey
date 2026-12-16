using Raccacodey.Agent.Files;
using Raccacodey.Agent.Sessions;

namespace Raccacodey.Agent.Tests.Sessions;

public class ChatFoldersTests
{
    private const string Scratch = "C:\\data\\sessions\\1\\scratch";

    [Test]
    public void TheFirstFolderBeforeTheStartIsTheWorkingFolder()
    {
        var folders = new ChatFolders();

        folders.Add("C:\\one", Scratch, hasStarted: false);
        folders.Add("C:\\two", Scratch, hasStarted: false);

        Assert.Multiple(() =>
        {
            Assert.That(folders.Working, Is.EqualTo("C:\\one"));
            Assert.That(folders.Added, Is.EqualTo(new[] { "C:\\two" }));
            Assert.That(folders.All, Is.EqualTo(new[] { "C:\\one", "C:\\two" }));
        });
    }

    [Test]
    public void AfterTheStartAFolderIsNeverTheWorkingFolder()
    {
        var folders = new ChatFolders();

        folders.Add("C:\\one", Scratch, hasStarted: true);

        Assert.Multiple(() =>
        {
            Assert.That(folders.Working, Is.Null);
            Assert.That(folders.All, Is.EqualTo(new[] { "C:\\one" }));
        });
    }

    [Test]
    public void AFolderThatIsThereAlreadyIsNotAdded()
    {
        var folders = new ChatFolders("C:\\one", ["C:\\two"]);

        Assert.Multiple(() =>
        {
            Assert.That(folders.Add("C:\\one", Scratch, hasStarted: true), Is.False);
            Assert.That(folders.Add("C:\\two", Scratch, hasStarted: true), Is.False);
            Assert.That(folders.All, Is.EqualTo(new[] { "C:\\one", "C:\\two" }));
        });
    }

    [Test]
    public void TheScratchFolderIsNotAdded()
    {
        var folders = new ChatFolders();

        Assert.Multiple(() =>
        {
            Assert.That(folders.Add(Scratch, Scratch, hasStarted: false), Is.False);
            Assert.That(folders.All, Is.Empty);
        });
    }

    [Test]
    public void FoldersAreComparedAsPathsOfThisSystem()
    {
        var folders = new ChatFolders("C:\\One");

        var isAdded = folders.Add("c:\\one", Scratch, hasStarted: true);

        Assert.That(isAdded, Is.EqualTo(WriteRules.PathComparison == StringComparison.Ordinal));
    }

    [Test]
    public void RemovingTheWorkingFolderBeforeTheStartMakesTheNextOneIt()
    {
        var folders = new ChatFolders("C:\\one", ["C:\\two", "C:\\three"]);

        var isRemoved = folders.Remove("C:\\one", hasStarted: false);

        Assert.Multiple(() =>
        {
            Assert.That(isRemoved, Is.True);
            Assert.That(folders.Working, Is.EqualTo("C:\\two"));
            Assert.That(folders.Added, Is.EqualTo(new[] { "C:\\three" }));
        });
    }

    [Test]
    public void RemovingTheOnlyFolderLeavesTheScratchFolder()
    {
        var folders = new ChatFolders("C:\\one");

        folders.Remove("C:\\one", hasStarted: false);

        Assert.That(folders.Working, Is.Null);
    }

    [Test]
    public void TheWorkingFolderCannotBeRemovedAfterTheStart()
    {
        var folders = new ChatFolders("C:\\one", ["C:\\two"]);

        Assert.Multiple(() =>
        {
            Assert.That(() => folders.Remove("C:\\one", hasStarted: true), Throws.InvalidOperationException);
            Assert.That(folders.All, Is.EqualTo(new[] { "C:\\one", "C:\\two" }));
        });
    }

    [Test]
    public void AnAddedFolderCanBeRemovedAfterTheStart()
    {
        var folders = new ChatFolders("C:\\one", ["C:\\two", "C:\\three"]);

        var isRemoved = folders.Remove("C:\\two", hasStarted: true);

        Assert.Multiple(() =>
        {
            Assert.That(isRemoved, Is.True);
            Assert.That(folders.All, Is.EqualTo(new[] { "C:\\one", "C:\\three" }));
        });
    }

    [Test]
    public void RemovingAFolderTheChatDoesNotHaveDoesNothing()
    {
        var folders = new ChatFolders("C:\\one");

        Assert.Multiple(() =>
        {
            Assert.That(folders.Remove("C:\\other", hasStarted: true), Is.False);
            Assert.That(folders.All, Is.EqualTo(new[] { "C:\\one" }));
        });
    }

    [Test]
    public void AllIsACopy()
    {
        var folders = new ChatFolders("C:\\one");
        var all = folders.All;

        folders.Add("C:\\two", Scratch, hasStarted: true);

        Assert.That(all, Is.EqualTo(new[] { "C:\\one" }));
    }

    [Test]
    public void NormalizeDropsTheSeparatorAtTheEnd()
    {
        if (!OperatingSystem.IsWindows()) Assert.Ignore("The path is spelled as on Windows.");

        Assert.That(ChatFolders.Normalize("C:\\Work\\"), Is.EqualTo("C:\\Work"));
    }

    [Test]
    public void NormalizeRefusesABlankPath()
    {
        Assert.That(() => ChatFolders.Normalize(" "), Throws.ArgumentException);
    }
}
