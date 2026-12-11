using Raccacodey.Agent.Storage;

namespace Raccacodey.Agent.IntegrationTests.Storage;

public class DataFolderLockTests
{
    private TemporaryFolder _folder = null!;

    [SetUp]
    public void CreateFolder() => _folder = new TemporaryFolder();

    [TearDown]
    public void DeleteFolder() => _folder.Dispose();

    [Test]
    public void SecondLockFailsUntilTheFirstIsReleased()
    {
        var paths = new AppPaths(_folder.Path);

        var first = DataFolderLock.TryAcquire(paths);
        Assert.That(first, Is.Not.Null);
        using (first)
        {
            using var second = DataFolderLock.TryAcquire(paths);
            Assert.That(second, Is.Null);
        }

        using var third = DataFolderLock.TryAcquire(paths);
        Assert.That(third, Is.Not.Null);
    }

    [Test]
    public void DifferentFoldersCanBeLockedTogether()
    {
        using var one = DataFolderLock.TryAcquire(new AppPaths(Path.Combine(_folder.Path, "one")));
        using var two = DataFolderLock.TryAcquire(new AppPaths(Path.Combine(_folder.Path, "two")));

        Assert.Multiple(() =>
        {
            Assert.That(one, Is.Not.Null);
            Assert.That(two, Is.Not.Null);
        });
    }

    [Test]
    public void FolderThatCannotBeCreatedIsAnErrorAndNotAnotherCopy()
    {
        var file = Path.Combine(_folder.Path, "file");
        File.WriteAllText(file, "");

        Assert.That(() => DataFolderLock.TryAcquire(new AppPaths(file)), Throws.InstanceOf<IOException>());
    }
}
