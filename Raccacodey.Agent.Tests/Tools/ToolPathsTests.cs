using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Tests.Tools;

/// <summary>Only works out paths. Nothing here touches the disk.</summary>
public class ToolPathsTests
{
    private static readonly string Root = Path.GetPathRoot(Path.GetTempPath())!;
    private static readonly string Work = Path.Combine(Root, "code", "game");
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    [Test]
    public void ResolvesRelativeAbsoluteAndHomePaths()
    {
        var absolute = Path.Combine(Root, "elsewhere", "a.txt");
        Assert.Multiple(() =>
        {
            Assert.That(ToolPaths.Resolve(Work, "src/a.cs"), Is.EqualTo(Path.Combine(Work, "src", "a.cs")));
            Assert.That(ToolPaths.Resolve(Work, "."), Is.EqualTo(Work));
            Assert.That(ToolPaths.Resolve(Work, "src/"), Is.EqualTo(Path.Combine(Work, "src")));
            Assert.That(ToolPaths.Resolve(Work, "../other"), Is.EqualTo(Path.Combine(Root, "code", "other")));
            Assert.That(ToolPaths.Resolve(Work, absolute), Is.EqualTo(absolute));
            Assert.That(ToolPaths.Resolve(Work, Root), Is.EqualTo(Root));
            Assert.That(ToolPaths.Resolve(Work, "~"), Is.EqualTo(Home));
            Assert.That(ToolPaths.Resolve(Work, "~/notes/a.txt"), Is.EqualTo(Path.Combine(Home, "notes", "a.txt")));
            Assert.That(ToolPaths.Resolve(Work, "~backup.txt"), Is.EqualTo(Path.Combine(Work, "~backup.txt")));
        });
    }

    [Test]
    public void DisplaysRelativePathsInsideTheWorkingFolderAndAbsoluteOnesOutside()
    {
        var root = Root.Replace('\\', '/');
        Assert.Multiple(() =>
        {
            Assert.That(ToolPaths.Display(Work, Path.Combine(Work, "src", "a.cs")), Is.EqualTo("src/a.cs"));
            Assert.That(ToolPaths.Display(Work, Path.Combine(Work, "..a.cs")), Is.EqualTo("..a.cs"));
            Assert.That(ToolPaths.Display(Work, Path.Combine(Root, "code", "a.cs")), Is.EqualTo(root + "code/a.cs"));
            // Only the start of the name is the same.
            Assert.That(ToolPaths.Display(Work, Work + "2"), Is.EqualTo(root + "code/game2"));
        });
    }

    [Test]
    public void FolderNamedLikeHomeIsNotTakenForIt()
    {
        var file = Path.Combine(Work, "~", "a.cs");

        Assert.That(ToolPaths.Resolve(Work, ToolPaths.Display(Work, file)), Is.EqualTo(file));
    }

    [Test]
    [Platform("Win")]
    public void WindowsPaths()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ToolPaths.Display(@"C:\code", @"D:\other\a.cs"), Is.EqualTo("D:/other/a.cs"));
            Assert.That(ToolPaths.Display(@"C:\code", @"c:\CODE\src\a.cs"), Is.EqualTo("src/a.cs"));
            Assert.That(ToolPaths.Resolve(@"C:\code", @"src\a.cs"), Is.EqualTo(@"C:\code\src\a.cs"));
            Assert.That(ToolPaths.Resolve(@"C:\code", @"~\a.cs"), Is.EqualTo(Path.Combine(Home, "a.cs")));
        });
    }

    [Test]
    public void ImpossiblePathIsAnErrorTheModelCanRead()
    {
        var context = new ToolContext(Work, new NoFileChanger());

        Assert.That(ToolArguments.TryResolvePath(context, "a\0b", out _, out var error), Is.False);
        Assert.That(error, Does.StartWith("Invalid path"));
    }
}
