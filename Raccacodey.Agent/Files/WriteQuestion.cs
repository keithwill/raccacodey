namespace Raccacodey.Agent.Files;

/// <summary>Asks the user whether a tool can change a file outside the chat's folders. The first answer
/// counts, and any later one does nothing, also one that comes after the turn was stopped.</summary>
public sealed class WriteQuestion
{
    // Otherwise the tool would go on inside the click that answers.
    private readonly TaskCompletionSource<WriteAnswer> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <param name="toolName">The tool that is waiting.</param>
    /// <param name="path">The real path of the file, or a link could hide where it goes.</param>
    internal WriteQuestion(string toolName, string path)
    {
        ToolName = toolName;
        Path = path;

        var folders = new List<string>();
        for (var folder = System.IO.Path.GetDirectoryName(path); folder is not null; folder = System.IO.Path.GetDirectoryName(folder))
            folders.Add(folder);
        Folders = folders;
        // In a worktree or a submodule, .git is a file.
        SuggestedFolder = folders.Find(folder => System.IO.Path.Exists(System.IO.Path.Combine(folder, ".git"))) ?? folders[0];
    }

    public string ToolName { get; }

    /// <summary>Where the file really is, with no links in it.</summary>
    public string Path { get; }

    /// <summary>The folders that can be added, from the file's own folder up to the drive. The first ones
    /// may not exist yet.</summary>
    public IReadOnlyList<string> Folders { get; }

    /// <summary>The root of the repository the file is in, or else the file's own folder.</summary>
    public string SuggestedFolder { get; }

    /// <summary>Adds one of <see cref="Folders"/> to the chat, which allows this change and later ones in
    /// that folder.</summary>
    public void AddFolder(string folder)
    {
        if (!Folders.Contains(folder)) throw new ArgumentException("The folder isn't one of those offered.", nameof(folder));
        _answer.TrySetResult(new WriteAnswer(IsAllowed: true, folder));
    }

    /// <summary>Allows only this change.</summary>
    public void AllowOnce() => _answer.TrySetResult(new WriteAnswer(IsAllowed: true, FolderToAdd: null));

    public void Refuse() => _answer.TrySetResult(new WriteAnswer(IsAllowed: false, FolderToAdd: null));

    internal Task<WriteAnswer> WaitAsync(CancellationToken cancellationToken) => _answer.Task.WaitAsync(cancellationToken);
}

/// <summary>What the user said to a <see cref="WriteQuestion"/>.</summary>
/// <param name="FolderToAdd">Null if the chat doesn't get another folder.</param>
internal sealed record WriteAnswer(bool IsAllowed, string? FolderToAdd);
