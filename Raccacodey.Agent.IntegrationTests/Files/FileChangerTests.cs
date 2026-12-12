using System.Security.Cryptography;
using System.Text;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.IntegrationTests.Storage;

namespace Raccacodey.Agent.IntegrationTests.Files;

/// <summary>Changes files without a chat. The chat's part is in <c>ChatFilesTests</c>.</summary>
public class FileChangerTests
{
    private TemporaryFolder _temporary = null!;
    private string _work = null!;
    private string _scratch = null!;
    private string _backups = null!;
    private List<string> _folders = null!;
    private List<FileChange?> _recorded = null!;
    private Action<FileChange?> _onRecord = null!;
    private List<string> _asked = null!;
    private Func<string, CancellationToken, Task<WriteAnswer>> _answer = null!;
    private TurnAllowance _allowance = null!;
    private bool _asksBeforeEdits;
    private bool _allowsEverything;
    private List<string> _askedAboutEdits = null!;
    private Func<bool?> _answerEdit = null!;
    private SemaphoreSlim _gate = null!;
    private FileChanger _files = null!;

    [SetUp]
    public void SetUp()
    {
        _temporary = new TemporaryFolder();
        _work = Path.Combine(_temporary.Path, "work");
        var data = Path.Combine(_temporary.Path, "data");
        _scratch = Path.Combine(data, "sessions", "1", "scratch");
        _backups = Path.Combine(data, "sessions", "1", "backups");
        Directory.CreateDirectory(_work);
        Directory.CreateDirectory(_scratch);
        _folders = [_work];
        _recorded = [];
        _onRecord = _ => { };
        _asked = [];
        _answer = (_, _) => Task.FromResult(WriteAnswer.Refused);
        _allowance = new TurnAllowance();
        _asksBeforeEdits = false;
        _allowsEverything = false;
        _askedAboutEdits = [];
        _answerEdit = () => false;
        _gate = new SemaphoreSlim(1, 1);
        _files = new FileChanger(
            _scratch, data, _backups, () => _folders, _allowance, () => _asksBeforeEdits, () => _allowsEverything,
            async (path, token) =>
            {
                _asked.Add(path);
                return await _answer(path, token);
            },
            (path, _) =>
            {
                _askedAboutEdits.Add(path);
                return Task.FromResult(_answerEdit());
            },
            change =>
            {
                _recorded.Add(change);
                _onRecord(change);
            },
            _gate);
    }

    [TearDown]
    public void TearDown()
    {
        Assert.That(_gate.CurrentCount, Is.EqualTo(1), "The lock is still held.");
        _gate.Dispose();
        _temporary.Dispose();
    }

    [Test]
    public async Task CopyOfABinaryFileIsExact()
    {
        var before = new byte[300_000];
        new Random(1).NextBytes(before);
        var path = Path.Combine(_work, "a.bin");
        File.WriteAllBytes(path, before);
        byte[] after = [0, 255, 13, 10, 0];
        _onRecord = change =>
        {
            // The copy must be there before the file is touched.
            if (change!.IsFinished) return;
            Assert.That(ReadCopy(change), Is.EqualTo(before));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
        };

        Assert.That(await WriteAsync(path, after), Is.Null);

        Assert.That(File.ReadAllBytes(path), Is.EqualTo(after));
        Assert.That(ReadCopy(_recorded[1]!), Is.EqualTo(before));
        Assert.That(_recorded, Is.EqualTo(new[]
        {
            new FileChange(Real(path), _recorded[0]!.Copy, null, IsFinished: false),
            new FileChange(Real(path), _recorded[0]!.Copy, Hash(after), IsFinished: true),
        }));
    }

    [Test]
    public async Task FileThatDidNotExist_IsCreatedWithItsFoldersAndHasNoCopy()
    {
        var path = Path.Combine(_work, "sub", "dir", "a.txt");

        Assert.That(await WriteAsync(path, "new"), Is.Null);

        Assert.That(File.ReadAllText(path), Is.EqualTo("new"));
        Assert.That(_recorded, Is.EqualTo(new[]
        {
            new FileChange(Real(path), null, null, IsFinished: false),
            new FileChange(Real(path), null, Hash("new"), IsFinished: true),
        }));
        Assert.That(Directory.Exists(_backups), Is.False);
    }

    [Test]
    public async Task DeletedFileHasACopyAndNoHash()
    {
        var path = _temporary.WriteFile("work/a.txt", "old");

        Assert.That(await DeleteAsync(path), Is.Null);

        Assert.That(File.Exists(path), Is.False);
        Assert.That(_recorded[^1], Is.EqualTo(new FileChange(Real(path), _recorded[0]!.Copy, null, IsFinished: true)));
        Assert.That(ReadCopy(_recorded[^1]!), Is.EqualTo("old"u8.ToArray()));
    }

    [Test]
    public async Task DeletingAFileThatIsNotThere_IsAnError()
    {
        Assert.That(await DeleteAsync(Path.Combine(_work, "a.txt")), Does.StartWith("There is no file '"));
        Assert.That(await DeleteAsync(Path.Combine(_scratch, "a.txt")), Does.StartWith("There is no file '"));
        Assert.That(_recorded, Is.Empty);
    }

    [Test]
    public async Task CopyThatCannotBeMade_LeavesTheFileAlone()
    {
        var path = _temporary.WriteFile("work/a.txt", "old");
        // A file in the folder's place.
        File.WriteAllText(_backups, "");

        Assert.That(await WriteAsync(path, "new"), Does.Contain("wasn't changed, because it couldn't be copied first"));
        Assert.That(await DeleteAsync(path), Does.Contain("wasn't changed, because it couldn't be copied first"));

        Assert.That(File.ReadAllText(path), Is.EqualTo("old"));
        Assert.That(_recorded, Is.Empty);
    }

    [Test]
    public async Task WriteThatFails_IsForgottenWhenTheFileIsAsItWas()
    {
        var path = _temporary.WriteFile("work/a.txt", "old");
        // This allows reading, for the copy, but not writing.
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.That(await WriteAsync(path, "new"), Does.StartWith("Couldn't change '").And.Not.Contain("damaged"));

        Assert.That(File.ReadAllText(path), Is.EqualTo("old"));
        Assert.That(_recorded, Has.Count.EqualTo(2));
        Assert.That(_recorded[1], Is.Null);
        Assert.That(Directory.GetFiles(_backups), Is.Empty);
    }

    [Test]
    public async Task NewFileThatCannotBeWritten_IsForgotten()
    {
        var path = Path.Combine(_work, "sub", "a.txt");
        // Something else takes the place of the folder.
        _onRecord = change =>
        {
            if (change is not null) _temporary.WriteFile("work/sub", "in the way");
        };

        Assert.That(await WriteAsync(path, "new"), Does.StartWith("Couldn't change '"));

        Assert.That(_recorded, Has.Count.EqualTo(2));
        Assert.That(_recorded[1], Is.Null);
    }

    [Test]
    public async Task WriteThatFails_KeepsTheCopyWhenTheFileIsNotAsItWas()
    {
        var path = _temporary.WriteFile("work/a.txt", "old");
        FileStream? other = null;
        // Stands in for a write that fails partway.
        _onRecord = _ =>
        {
            File.WriteAllText(path, "ol");
            other = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        };

        Assert.That(await WriteAsync(path, "new"), Does.Contain("may be damaged"));
        other!.Dispose();

        Assert.That(_recorded, Has.Count.EqualTo(1));
        Assert.That(_recorded[0]!.IsFinished, Is.False);
        Assert.That(ReadCopy(_recorded[0]!), Is.EqualTo("old"u8.ToArray()));
    }

    [Test]
    public async Task ReadOnlyFileStaysAsItIs()
    {
        var path = _temporary.WriteFile("work/a.txt", "old");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            Assert.That(await WriteAsync(path, "new"), Does.StartWith("Couldn't change '"));
            // Elsewhere, only the folder's permissions matter for this.
            if (OperatingSystem.IsWindows())
                Assert.That(await DeleteAsync(path), Does.StartWith("Couldn't change '"));

            Assert.That(File.ReadAllText(path), Is.EqualTo("old"));
            Assert.That(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly), Is.True);
            Assert.That(_recorded[^1], Is.Null);
            // A copy that is read-only itself would still be there.
            Assert.That(Directory.GetFiles(_backups), Is.Empty);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Test]
    [Platform("Win")]
    public async Task HiddenFileCanBeWrittenAndStaysHidden()
    {
        var path = _temporary.WriteFile("work/a.txt", "a long text");
        File.SetAttributes(path, FileAttributes.Hidden);

        Assert.That(await WriteAsync(path, "new"), Is.Null);

        Assert.That(File.ReadAllText(path), Is.EqualTo("new"));
        Assert.That(File.GetAttributes(path).HasFlag(FileAttributes.Hidden), Is.True);
    }

    [Test]
    public async Task FilesInTheScratchFolderAreNotCopied()
    {
        var path = Path.Combine(_scratch, "sub", "a.txt");

        Assert.That(await WriteAsync(path, "one"), Is.Null);
        Assert.That(await WriteAsync(path, "two"), Is.Null);
        Assert.That(File.ReadAllText(path), Is.EqualTo("two"));
        Assert.That(await DeleteAsync(path), Is.Null);

        Assert.That(File.Exists(path), Is.False);
        Assert.That(_recorded, Is.Empty);
        Assert.That(Directory.Exists(_backups), Is.False);
    }

    [Test]
    public async Task PathsThatAreNotAllowedAreErrors()
    {
        var outside = _temporary.WriteFile("outside.txt", "old");
        var settings = _temporary.WriteFile("data/settings.json", "{}");

        Assert.That(await WriteAsync(outside, "new"), Does.Contain("isn't in one of this chat's folders"));
        _folders.Add(_temporary.Path);
        Assert.That(await WriteAsync(settings, "new"), Does.Contain("in Raccacodey's own data folder"));
        Assert.That(await WriteAsync(_work, "new"), Does.Contain("is a folder"));
        Assert.That(await DeleteAsync(_work), Does.Contain("is a folder"));
        Assert.That(File.ReadAllText(outside), Is.EqualTo("old"));
        Assert.That(File.ReadAllText(settings), Is.EqualTo("{}"));

        Assert.That(await WriteAsync(outside, "new"), Is.Null);
        _folders.Clear();
        Assert.That(await WriteAsync(outside, "newer"), Does.Contain("isn't in one of this chat's folders"));
        // Only about files that the user can allow.
        Assert.That(_asked, Is.EqualTo(new[] { Real(outside), Real(outside) }));
    }

    [Test]
    public async Task FolderAllowedForTheTurn_CoversWhatIsInItAndIsCopied()
    {
        var folder = Path.Combine(_temporary.Path, "outside");
        var path = _temporary.WriteFile("outside/a.txt", "old");
        _answer = (_, _) => Task.FromResult(new WriteAnswer(FolderForTurn: Real(folder)));

        Assert.That(await WriteAsync(path, "new"), Is.Null);
        Assert.That(ReadCopy(_recorded[^1]!), Is.EqualTo("old"u8.ToArray()));
        Assert.That(_files.TakeNote(), Is.Null);

        Assert.That(await WriteAsync(path, "newer"), Is.Null);
        Assert.That(await WriteAsync(Path.Combine(folder, "b.txt"), "new"), Is.Null);
        Assert.That(await WriteAsync(Path.Combine(folder, "sub", "dir", "c.txt"), "new"), Is.Null);
        Assert.That(_asked, Is.EqualTo(new[] { Real(path) }));

        _answer = (_, _) => Task.FromResult(WriteAnswer.Refused);
        Assert.That(await WriteAsync(Path.Combine(_temporary.Path, "outside2", "a.txt"), "new"), Does.Contain("didn't allow it"));
        Assert.That(_asked, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task FolderAllowedForTheTurn_DoesNotCoverWhereLinksInItLead()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temporary.Path, "outside")).FullName;
        var elsewhere = Directory.CreateDirectory(Path.Combine(_temporary.Path, "elsewhere")).FullName;
        _allowance.AddFolder(Real(folder));
        using var link = new FolderLink(Path.Combine(folder, "link"), elsewhere);

        Assert.That(await WriteAsync(Path.Combine(link.Path, "a.txt"), "new"), Does.Contain("didn't allow it"));

        Assert.That(_asked, Is.EqualTo(new[] { Real(Path.Combine(elsewhere, "a.txt")) }));
        Assert.That(Directory.GetFiles(elsewhere), Is.Empty);
    }

    [Test]
    public async Task FolderAllowedForTheTurn_ThatBecomesALink_IsAskedAboutAgain()
    {
        var folder = Path.Combine(_temporary.Path, "outside");
        var elsewhere = Directory.CreateDirectory(Path.Combine(_temporary.Path, "elsewhere")).FullName;
        _allowance.AddFolder(Path.Combine(Real(_temporary.Path), "outside"));
        using var link = new FolderLink(folder, elsewhere);

        Assert.That(await WriteAsync(Path.Combine(folder, "a.txt"), "new"), Does.Contain("didn't allow it"));

        Assert.That(_asked, Is.EqualTo(new[] { Real(Path.Combine(elsewhere, "a.txt")) }));
        Assert.That(Directory.GetFiles(elsewhere), Is.Empty);
    }

    [Test]
    public async Task FolderAllowedForTheTurn_DoesNotCoverTheDataFolderInIt()
    {
        var settings = _temporary.WriteFile("data/settings.json", "{}");
        _answer = (_, _) => Task.FromResult(new WriteAnswer(FolderForTurn: Real(_temporary.Path)));
        using var link = new FolderLink(Path.Combine(_temporary.Path, "link"), Path.Combine(_temporary.Path, "data"));

        Assert.That(await WriteAsync(Path.Combine(_temporary.Path, "a.txt"), "new"), Is.Null);
        Assert.That(await WriteAsync(settings, "new"), Does.Contain("in Raccacodey's own data folder"));
        Assert.That(await WriteAsync(Path.Combine(link.Path, "settings.json"), "new"), Does.Contain("in Raccacodey's own data folder"));
        Assert.That(await WriteAsync(Path.Combine(_backups, "a"), "new"), Does.Contain("in Raccacodey's own data folder"));

        Assert.That(File.ReadAllText(settings), Is.EqualTo("{}"));
        Assert.That(_asked, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task YoloMode_ChangesFilesInAndOutsideTheFoldersWithoutAsking()
    {
        _asksBeforeEdits = true;
        _allowsEverything = true;
        var inside = _temporary.WriteFile("work/a.txt", "old");
        var outside = _temporary.WriteFile("other/b.txt", "old");

        Assert.That(await WriteAsync(inside, "new"), Is.Null);
        Assert.That(await WriteAsync(outside, "new"), Is.Null);
        Assert.That(await DeleteAsync(outside), Is.Null);

        Assert.That(File.ReadAllText(inside), Is.EqualTo("new"));
        Assert.That(File.Exists(outside), Is.False);
        Assert.That(_asked, Is.Empty);
        Assert.That(_askedAboutEdits, Is.Empty);
        Assert.That(_folders, Is.EqualTo(new[] { _work }));
        // Undo covers them.
        Assert.That(_recorded.OfType<FileChange>().Where(change => change.IsFinished).Select(change => change.Path),
            Is.EqualTo(new[] { Real(inside), Real(outside), Real(outside) }));
    }

    [Test]
    public async Task YoloMode_StillRefusesTheDataFolder()
    {
        _allowsEverything = true;

        var settings = _temporary.WriteFile("data/settings.json", "{}");

        Assert.That(await WriteAsync(settings, "new"), Does.Contain("in Raccacodey's own data folder"));
        Assert.That(File.ReadAllText(settings), Is.EqualTo("{}"));
        Assert.That(_asked, Is.Empty);
    }

    [Test]
    public async Task AskBeforeEdits_AsksUntilTheUserAllowsIt()
    {
        _asksBeforeEdits = true;
        var path = _temporary.WriteFile("work/a.txt", "old");

        Assert.That(await WriteAsync(path, "new"), Does.EndWith(
            "wasn't changed, because the user didn't allow it. Don't try again unless they ask for it."));
        Assert.That(await DeleteAsync(path), Does.Contain("didn't allow it"));
        Assert.That(File.ReadAllText(path), Is.EqualTo("old"));
        Assert.That(_recorded, Is.Empty);

        _answerEdit = () => true;
        Assert.That(await WriteAsync(path, "new"), Is.Null);
        Assert.That(await WriteAsync(Path.Combine(_work, "sub", "b.txt"), "new"), Is.Null);
        Assert.That(await DeleteAsync(path), Is.Null);

        Assert.That(_askedAboutEdits, Is.EqualTo(new[] { Real(path), Real(path), Real(path) }));
        Assert.That(_asked, Is.Empty);
    }

    [Test]
    public async Task AskBeforeEdits_AQuestionThatIsTakenAwayIsOnlyAskedAgainIfItIsStillNeeded([Values] bool isNeeded)
    {
        _asksBeforeEdits = true;
        _answerEdit = () =>
        {
            if (_askedAboutEdits.Count > 1) return false;
            // As if the user had allowed it for the main model meanwhile.
            _allowance.Edits = !isNeeded;
            return null;
        };

        var error = await WriteAsync(Path.Combine(_work, "a.txt"), "new");

        Assert.That(error, isNeeded ? Does.Contain("didn't allow it") : Is.Null);
        Assert.That(_askedAboutEdits, Has.Count.EqualTo(isNeeded ? 2 : 1));
    }

    [Test]
    public async Task AskBeforeEdits_AllowsNothingOutsideTheFoldersOrInTheDataFolder()
    {
        _asksBeforeEdits = true;
        _answerEdit = () => true;
        Assert.That(await WriteAsync(Path.Combine(_work, "a.txt"), "new"), Is.Null);

        var outside = Path.Combine(_temporary.Path, "outside.txt");
        Assert.That(await WriteAsync(outside, "new"), Does.Contain("isn't in one of this chat's folders"));
        Assert.That(_asked, Is.EqualTo(new[] { Real(outside) }));

        _folders.Add(_temporary.Path);
        Assert.That(await WriteAsync(Path.Combine(_temporary.Path, "data", "settings.json"), "new"),
            Does.Contain("in Raccacodey's own data folder"));
    }

    [Test]
    public async Task AskBeforeEdits_DoesNotAskAboutTheScratchFolder()
    {
        _asksBeforeEdits = true;

        Assert.That(await WriteAsync(Path.Combine(_scratch, "a.txt"), "new"), Is.Null);

        Assert.That(_askedAboutEdits, Is.Empty);
    }

    [Test]
    public async Task AskBeforeEdits_AFolderAllowedForTheTurnIsNotAskedAbout()
    {
        _asksBeforeEdits = true;
        var outside = Path.Combine(_temporary.Path, "outside");
        _answer = (_, _) => Task.FromResult(new WriteAnswer(FolderForTurn: Path.Combine(Real(_temporary.Path), "outside")));

        Assert.That(await WriteAsync(Path.Combine(outside, "a.txt"), "new"), Is.Null);
        Assert.That(await WriteAsync(Path.Combine(outside, "b.txt"), "new"), Is.Null);
        Assert.That(_asked, Has.Count.EqualTo(1));
        Assert.That(_askedAboutEdits, Is.Empty);

        // It says nothing about the chat's own folders.
        Assert.That(await WriteAsync(Path.Combine(_work, "a.txt"), "new"), Does.Contain("didn't allow it"));
        Assert.That(_askedAboutEdits, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task AskBeforeEdits_AnAddedFolderOnlyCoversTheFirstChange()
    {
        _asksBeforeEdits = true;
        var outside = Path.Combine(_temporary.Path, "outside");
        _answer = (_, _) =>
        {
            _folders.Add(outside);
            return Task.FromResult(new WriteAnswer(FolderToAdd: outside));
        };

        Assert.That(await WriteAsync(Path.Combine(outside, "a.txt"), "new"), Is.Null);
        Assert.That(_askedAboutEdits, Is.Empty);
        Assert.That(await WriteAsync(Path.Combine(outside, "a.txt"), "newer"), Does.Contain("didn't allow it"));
        Assert.That(_askedAboutEdits, Has.Count.EqualTo(1));
        Assert.That(_asked, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task AddedFolder_IsToldOnce()
    {
        var outside = Path.Combine(_temporary.Path, "outside");
        _answer = (_, _) =>
        {
            _folders.Add(outside);
            return Task.FromResult(new WriteAnswer(FolderToAdd: outside));
        };

        Assert.That(await WriteAsync(Path.Combine(outside, "a.txt"), "new"), Is.Null);
        Assert.That(await WriteAsync(Path.Combine(outside, "b.txt"), "new"), Is.Null);

        Assert.That(_asked, Has.Count.EqualTo(1));
        Assert.That(_files.TakeNote(), Is.EqualTo(
            $"The user added the folder {outside.Replace(Path.DirectorySeparatorChar, '/')}. You can write there too."));
        Assert.That(_files.TakeNote(), Is.Null);
    }

    [Test]
    public async Task LinkThatChangesDuringTheQuestion_IsAskedAboutAgain()
    {
        var first = Directory.CreateDirectory(Path.Combine(_temporary.Path, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(_temporary.Path, "second")).FullName;
        var linkPath = Path.Combine(_work, "link");
        var link = new FolderLink(linkPath, first);
        _answer = (_, _) =>
        {
            if (_asked.Count > 1) return Task.FromResult(WriteAnswer.Refused);
            link.Dispose();
            link = new FolderLink(linkPath, second);
            return Task.FromResult(new WriteAnswer(FolderForTurn: Real(first)));
        };

        try
        {
            Assert.That(await WriteAsync(Path.Combine(linkPath, "a.txt"), "new"), Does.Contain("didn't allow it"));
        }
        finally
        {
            link.Dispose();
        }

        Assert.That(_asked, Is.EqualTo(new[] { Real(Path.Combine(first, "a.txt")), Real(Path.Combine(second, "a.txt")) }));
        Assert.That(Directory.GetFiles(first).Concat(Directory.GetFiles(second)), Is.Empty);
    }

    [Test]
    public async Task WaitingForTheUser_DoesNotHoldTheLock()
    {
        var answer = new TaskCompletionSource<WriteAnswer>();
        _answer = (_, _) => answer.Task;
        var waiting = WriteAsync(Path.Combine(_temporary.Path, "outside.txt"), "new");

        Assert.That(await WriteAsync(Path.Combine(_work, "a.txt"), "new"), Is.Null);
        Assert.That(waiting.IsCompleted, Is.False);

        answer.SetResult(new WriteAnswer(FolderForTurn: Real(_temporary.Path)));
        Assert.That(await waiting, Is.Null);
    }

    [Test]
    public async Task LinkIsFollowedAndTheRealPathIsRecorded()
    {
        var outside = Path.Combine(_temporary.Path, "outside");
        var inside = Path.Combine(_work, "real");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(inside);
        using var escape = new FolderLink(Path.Combine(_work, "escape"), outside);
        using var link = new FolderLink(Path.Combine(_work, "link"), inside);

        Assert.That(await WriteAsync(Path.Combine(escape.Path, "a.txt"), "new"), Does.Contain("isn't in one of"));
        Assert.That(await WriteAsync(Path.Combine(link.Path, "a.txt"), "new"), Is.Null);

        Assert.That(Directory.GetFiles(outside), Is.Empty);
        Assert.That(_recorded[^1]!.Path, Is.EqualTo(Real(Path.Combine(inside, "a.txt"))));
    }

    [Test]
    public async Task StopBeforeTheChange_LeavesTheFileAlone()
    {
        var path = _temporary.WriteFile("work/a.txt", "old");
        using var stop = new CancellationTokenSource();
        using (var target = (await _files.OpenAsync(path, stop.Token)).Target!)
        {
            stop.Cancel();
            Assert.That(async () => await target.WriteAsync("new"u8.ToArray()), Throws.InstanceOf<OperationCanceledException>());
            Assert.That(async () => await target.DeleteAsync(), Throws.InstanceOf<OperationCanceledException>());
        }

        Assert.That(File.ReadAllText(path), Is.EqualTo("old"));
        Assert.That(_recorded, Is.Empty);
    }

    [Test]
    public async Task StopOnceTheChangeIsRecorded_DoesNotInterruptIt()
    {
        var path = _temporary.WriteFile("work/a.txt", "old");
        using var stop = new CancellationTokenSource();
        _onRecord = _ => stop.Cancel();

        using (var target = (await _files.OpenAsync(path, stop.Token)).Target!)
            Assert.That(await target.WriteAsync("new"u8.ToArray()), Is.Null);

        Assert.That(File.ReadAllText(path), Is.EqualTo("new"));
        Assert.That(_recorded[^1]!.IsFinished, Is.True);
    }

    [Test]
    public async Task StopEndsTheWaitForTheLock()
    {
        using var stop = new CancellationTokenSource();
        using var held = (await _files.OpenAsync(Path.Combine(_work, "a.txt"), default)).Target!;
        var waiting = _files.OpenAsync(Path.Combine(_work, "b.txt"), stop.Token);
        Assert.That(waiting.IsCompleted, Is.False);

        stop.Cancel();

        Assert.That(async () => await waiting, Throws.InstanceOf<OperationCanceledException>());
    }

    private Task<string?> WriteAsync(string path, string content) => WriteAsync(path, Encoding.UTF8.GetBytes(content));

    private async Task<string?> WriteAsync(string path, byte[] content)
    {
        var opened = await _files.OpenAsync(path, CancellationToken.None);
        if (!opened.Success) return opened.Error;
        using var target = opened.Target;
        return await target.WriteAsync(content);
    }

    private async Task<string?> DeleteAsync(string path)
    {
        var opened = await _files.OpenAsync(path, CancellationToken.None);
        if (!opened.Success) return opened.Error;
        using var target = opened.Target;
        return await target.DeleteAsync();
    }

    private byte[] ReadCopy(FileChange change) => File.ReadAllBytes(Path.Combine(_backups, change.Copy!));

    private static string Real(string path) => RealPath.Resolve(path).Path!;

    private static string Hash(string content) => Hash(Encoding.UTF8.GetBytes(content));

    private static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));
}
