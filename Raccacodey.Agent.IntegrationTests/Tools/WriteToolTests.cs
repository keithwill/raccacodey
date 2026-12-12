using System.Text;
using Raccacodey.Agent.Files;

namespace Raccacodey.Agent.IntegrationTests.Tools;

/// <summary>For tools that change files. They can do so in the working folder, and the user never allows
/// anything outside it.</summary>
public abstract class WriteToolTests : ToolTests
{
    private SemaphoreSlim _gate = null!;
    private IFileChanger _files = null!;

    private protected override IFileChanger Files => _files;

    /// <summary>Every change that was recorded, before and after the file was touched.</summary>
    private protected List<FileChange?> Recorded { get; private set; } = null!;

    /// <summary>The files the user was asked about.</summary>
    private protected List<string> Asked { get; private set; } = null!;

    /// <summary>Called right before a file is touched, and again afterwards.</summary>
    private protected Action<FileChange?> OnRecord { get; set; } = null!;

    [SetUp]
    public void CreateFileChanger()
    {
        Recorded = [];
        Asked = [];
        OnRecord = _ => { };
        _gate = new SemaphoreSlim(1, 1);
        var data = Path.Combine(OuterFolder, "data");
        _files = new FileChanger(
            Path.Combine(data, "scratch"), data, Path.Combine(data, "backups"), () => [WorkingFolder],
            new TurnAllowance(), () => false, () => false,
            (path, _) =>
            {
                Asked.Add(path);
                return Task.FromResult<WriteAnswer?>(WriteAnswer.Refused);
            },
            (_, _) => throw new InvalidOperationException("The user doesn't want to be asked before edits."),
            change =>
            {
                Recorded.Add(change);
                OnRecord(change);
            },
            _gate);
    }

    [TearDown]
    public void CheckLock()
    {
        Assert.That(_gate.CurrentCount, Is.EqualTo(1), "The lock is still held.");
        _gate.Dispose();
    }

    private protected string FullPath(string relativePath) => Path.GetFullPath(relativePath, WorkingFolder);

    private protected string WriteBytes(string relativePath, byte[] content)
    {
        File.WriteAllBytes(FullPath(relativePath), content);
        return FullPath(relativePath);
    }

    private protected byte[] ReadBytes(string relativePath) => File.ReadAllBytes(FullPath(relativePath));

    /// <summary>The file's text with its line endings. A byte order mark would show as U+FEFF.</summary>
    private protected string ReadText(string relativePath) => Encoding.UTF8.GetString(ReadBytes(relativePath));
}
