using Raccacodey.Agent.Files;
using Raccacodey.Agent.IntegrationTests.Storage;

namespace Raccacodey.Agent.IntegrationTests.Files;

/// <summary>What a question offers. Asking one is tested in <c>ChatQuestionTests</c>.</summary>
public class WriteQuestionTests
{
    private TemporaryFolder _temporary = null!;
    private string _path = null!;
    private WriteQuestion _question = null!;

    [SetUp]
    public void SetUp()
    {
        _temporary = new TemporaryFolder();
        // Its folders don't exist.
        _path = Path.Combine(_temporary.Path, "repo", "src", "new", "a.txt");
        _question = new WriteQuestion("write_file", _path);
    }

    [TearDown]
    public void TearDown() => _temporary.Dispose();

    [Test]
    public void OffersEveryFolderFromTheFilesOwnUpToTheDrive()
    {
        Assert.That(_question.Folders.Take(4), Is.EqualTo(new[]
        {
            Path.Combine(_temporary.Path, "repo", "src", "new"),
            Path.Combine(_temporary.Path, "repo", "src"),
            Path.Combine(_temporary.Path, "repo"),
            _temporary.Path,
        }));
        Assert.That(_question.Folders[^1], Is.EqualTo(Path.GetPathRoot(_path)));
        Assert.That(_question.Folders, Is.Unique);
    }

    [Test]
    public void FileOnTheDriveItself_OffersOnlyTheDrive()
    {
        var root = Path.GetPathRoot(_path)!;

        var question = new WriteQuestion("write_file", Path.Combine(root, "a.txt"));

        Assert.That(question.Folders, Is.EqualTo(new[] { root }));
        Assert.That(question.SuggestedFolder, Is.EqualTo(root));
    }

    [Test]
    public void SuggestsTheNearestFolderWithAGitFolder()
    {
        Directory.CreateDirectory(Path.Combine(_temporary.Path, ".git"));
        Directory.CreateDirectory(Path.Combine(_temporary.Path, "repo", ".git"));

        Assert.That(new WriteQuestion("write_file", _path).SuggestedFolder,
            Is.EqualTo(Path.Combine(_temporary.Path, "repo")));
    }

    [Test]
    public void SuggestsTheFolderWithAGitFile()
    {
        _temporary.WriteFile("repo/.git", "gitdir: ../main/.git/worktrees/repo");

        Assert.That(new WriteQuestion("write_file", _path).SuggestedFolder,
            Is.EqualTo(Path.Combine(_temporary.Path, "repo")));
    }

    [Test]
    public void WithoutARepository_SuggestsTheFilesOwnFolder() =>
        Assert.That(_question.SuggestedFolder, Is.EqualTo(Path.GetDirectoryName(_path)));

    [Test]
    public async Task OnlyTheFirstAnswerCounts()
    {
        _question.Refuse();
        _question.AllowOnce(_question.SuggestedFolder);
        _question.AddFolder(_question.SuggestedFolder);

        Assert.That(await _question.WaitAsync(CancellationToken.None), Is.EqualTo(WriteAnswer.Refused));
    }

    [Test]
    public void FolderThatWasNotOffered_CannotBeAddedOrAllowed()
    {
        var other = Path.Combine(_temporary.Path, "other");
        Assert.That(() => _question.AddFolder(other), Throws.ArgumentException);
        Assert.That(() => _question.AllowOnce(other), Throws.ArgumentException);
    }
}
