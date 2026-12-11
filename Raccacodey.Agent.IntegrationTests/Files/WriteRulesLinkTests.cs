using Raccacodey.Agent.Files;
using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.Storage;

namespace Raccacodey.Agent.IntegrationTests.Files;

/// <summary>The write rules with real links. <c>WriteRulesTests</c> has the rules themselves.</summary>
public class WriteRulesLinkTests
{
    private static readonly AppPaths Paths = new(Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "home", "data"));
    private static readonly Guid Chat = Guid.NewGuid();

    [Test]
    public void LinksAreCheckedByWhereTheyLead()
    {
        using var temporary = new TemporaryFolder();
        var real = Path.Combine(temporary.Path, "real");
        var outside = Path.Combine(temporary.Path, "outside");
        Directory.CreateDirectory(real);
        Directory.CreateDirectory(outside);
        using var folder = new FolderLink(Path.Combine(temporary.Path, "folder"), real);
        using var escape = new FolderLink(Path.Combine(real, "escape"), outside);

        Assert.Multiple(() =>
        {
            // The chat's folder is itself a link.
            Assert.That(CheckReal(Path.Combine(folder.Path, "a.txt"), folder.Path), Is.EqualTo(WriteAccess.Folder));
            Assert.That(CheckReal(Path.Combine(real, "a.txt"), folder.Path), Is.EqualTo(WriteAccess.Folder));
            Assert.That(CheckReal(Path.Combine(folder.Path, "escape", "a.txt"), folder.Path), Is.EqualTo(WriteAccess.Ask));
        });
    }

    private static WriteAccess CheckReal(string path, string folder) =>
        WriteRules.Check(
            RealPath.Resolve(path).Path!, Paths.ScratchFolder(Chat), Paths.Root, [RealPath.Resolve(folder).Path!]);
}
