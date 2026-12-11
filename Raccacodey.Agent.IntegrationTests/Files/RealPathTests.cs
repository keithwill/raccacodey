using Raccacodey.Agent.Files;
using Raccacodey.Agent.IntegrationTests.Storage;

namespace Raccacodey.Agent.IntegrationTests.Files;

public class RealPathTests
{
    private TemporaryFolder _outer = null!;
    private string _work = null!;
    private string _outside = null!;

    [SetUp]
    public void CreateFolders()
    {
        _outer = new TemporaryFolder();

        // The system's temporary folder can itself be behind a link, as on macOS.
        var root = RealPath.Resolve(_outer.Path).Path!;
        _work = Path.Combine(root, "work");
        _outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(_work);
        Directory.CreateDirectory(_outside);
    }

    [TearDown]
    public void DeleteFolders() => _outer.Dispose();

    [Test]
    public void PathWithoutLinksStaysTheSame()
    {
        _outer.WriteFile("work/a.txt", "");
        var root = Path.GetPathRoot(_work)!;
        Assert.Multiple(() =>
        {
            Assert.That(Resolve(_work, "a.txt"), Is.EqualTo(Path.Combine(_work, "a.txt")));
            Assert.That(Resolve(_work), Is.EqualTo(_work));
            Assert.That(Resolve(_work + Path.DirectorySeparatorChar), Is.EqualTo(_work));
            Assert.That(Resolve(root), Is.EqualTo(root));
        });
    }

    [Test]
    public void PartsThatDoNotExistStayAsTheyAre() =>
        Assert.That(Resolve(_work, "sub", "dir", "a.txt"), Is.EqualTo(Path.Combine(_work, "sub", "dir", "a.txt")));

    [Test]
    public void DotsAreWorkedOut()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Resolve(_work, "sub", "..", "a.txt"), Is.EqualTo(Path.Combine(_work, "a.txt")));
            Assert.That(Resolve(_work, "a", "b", "..", "..", "..", "outside", "a.txt"), Is.EqualTo(Path.Combine(_outside, "a.txt")));
        });
    }

    [Test]
    public void LinkIsReplacedByItsTarget()
    {
        var inside = Path.Combine(_work, "real");
        Directory.CreateDirectory(inside);
        using var toOutside = new FolderLink(Path.Combine(_work, "to-outside"), _outside);
        using var toInside = new FolderLink(Path.Combine(_work, "to-inside"), inside);

        Assert.Multiple(() =>
        {
            Assert.That(Resolve(toOutside.Path), Is.EqualTo(_outside));
            Assert.That(Resolve(toOutside.Path, "new", "a.txt"), Is.EqualTo(Path.Combine(_outside, "new", "a.txt")));
            Assert.That(Resolve(toInside.Path, "a.txt"), Is.EqualTo(Path.Combine(inside, "a.txt")));
        });
    }

    [Test]
    public void LinkInsideTheTargetOfALinkIsFollowed()
    {
        // The target of "first" looks as if it were in the working folder.
        using var second = new FolderLink(Path.Combine(_work, "second"), _outside);
        Directory.CreateDirectory(Path.Combine(_outside, "sub"));
        using var first = new FolderLink(Path.Combine(_work, "first"), Path.Combine(second.Path, "sub"));

        Assert.That(Resolve(first.Path, "a.txt"), Is.EqualTo(Path.Combine(_outside, "sub", "a.txt")));
    }

    [Test]
    public void LinkWhoseTargetIsGoneIsStillFollowed()
    {
        var gone = Path.Combine(_outside, "gone");
        using var link = new FolderLink(Path.Combine(_work, "link"), gone);

        Assert.That(Resolve(link.Path, "a.txt"), Is.EqualTo(Path.Combine(gone, "a.txt")));
    }

    [Test]
    public void LinksInACircleAreAnError()
    {
        using var a = new FolderLink(Path.Combine(_work, "a"), Path.Combine(_work, "b"));
        using var b = new FolderLink(Path.Combine(_work, "b"), a.Path);

        var result = RealPath.Resolve(Path.Combine(a.Path, "a.txt"));

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Path, Is.Null);
            Assert.That(result.Error, Does.Contain("too many links"));
        });
    }

    [Test]
    public void RelativeOrEmptyPathThrows()
    {
        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentException>(() => RealPath.Resolve("a.txt"));
            Assert.Throws<ArgumentException>(() => RealPath.Resolve(""));
            Assert.Throws<ArgumentNullException>(() => RealPath.Resolve(null!));
        });
    }

    [TestCase(@"\\.\NUL")]
    [TestCase(@"\\.\C:\work\a.txt")]
    [TestCase(@"\\?\C:\work\a.txt")]
    [TestCase("//?/C:/work/a.txt")]
    [TestCase(@"\??\C:\work\a.txt")]
    [TestCase(@"C:\work\NUL")]
    [TestCase(@"C:\work\a.txt:stream")]
    [TestCase(@"C:\work\a.txt::$DATA")]
    [TestCase(@"C:\wo:rk\a.txt")]
    [Platform("Win")]
    public void PathThatIsNotAnOrdinaryFileIsAnErrorOnWindows(string path)
    {
        var result = RealPath.Resolve(path);

        Assert.Multiple(() =>
        {
            Assert.That(result.Path, Is.Null);
            Assert.That(result.Error, Does.StartWith("Can't use the path"));
        });
    }

    [Test]
    [Platform("Win")]
    public void PathThatCannotBeReadIsAnError()
    {
        var result = RealPath.Resolve(Path.Combine(_work, "a*b", "a.txt"));

        Assert.Multiple(() =>
        {
            Assert.That(result.Path, Is.Null);
            Assert.That(result.Error, Does.StartWith("Can't tell where the path"));
        });
    }

    [Test]
    [Platform("Win")]
    public void ShortNameIsWrittenOut()
    {
        var folder = Path.Combine(_work, "Raccacodey data");
        Directory.CreateDirectory(folder);
        var shortName = Path.Combine(_work, "RACCAC~1");
        if (!Directory.Exists(shortName)) Assert.Ignore("This drive doesn't make short names.");

        Assert.That(Resolve(shortName, "new.txt"), Is.EqualTo(Path.Combine(folder, "new.txt")));
    }

    private static string? Resolve(params string[] parts)
    {
        var result = RealPath.Resolve(Path.Combine(parts));
        Assert.That(result.Error, Is.Null);
        return result.Path;
    }
}
