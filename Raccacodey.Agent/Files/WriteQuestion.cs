using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Files;

/// <summary>Asks the user whether a tool can change a file outside the chat's folders.</summary>
public sealed class WriteQuestion : UserQuestion<WriteAnswer>
{
    /// <param name="toolName">The tool that is waiting.</param>
    /// <param name="path">The real path of the file, or a link could hide where it goes.</param>
    /// <param name="change">Null if the file would be deleted, or if the user doesn't want to be asked
    /// before edits.</param>
    internal WriteQuestion(string toolName, string path, ProposedChange? change = null) : base(toolName)
    {
        Path = path;
        Change = change;

        var folders = new List<string>();
        for (var folder = System.IO.Path.GetDirectoryName(path); folder is not null; folder = System.IO.Path.GetDirectoryName(folder))
            folders.Add(folder);
        Folders = folders;
        // In a worktree or a submodule, .git is a file.
        SuggestedFolder = folders.Find(folder => System.IO.Path.Exists(System.IO.Path.Combine(folder, ".git"))) ?? folders[0];
    }

    /// <summary>Where the file really is, with no links in it.</summary>
    public string Path { get; }

    /// <summary>What would change. Null if the file would be deleted, or if the user doesn't want to be
    /// asked before edits.</summary>
    public ProposedChange? Change { get; }

    /// <summary>The folders that can be added or allowed, from the file's own folder up to the drive. The
    /// first ones may not exist yet.</summary>
    public IReadOnlyList<string> Folders { get; }

    /// <summary>The root of the repository the file is in, or else the file's own folder.</summary>
    public string SuggestedFolder { get; }

    /// <summary>Adds one of <see cref="Folders"/> to the chat, which allows this change and later ones in
    /// that folder.</summary>
    public void AddFolder(string folder)
    {
        ThrowUnlessOffered(folder);
        Answer(new WriteAnswer(FolderToAdd: folder));
    }

    /// <summary>Allows this change and others in one of <see cref="Folders"/> until the turn ends. The
    /// chat's own folders stay as they are.</summary>
    public void AllowOnce(string folder)
    {
        ThrowUnlessOffered(folder);
        Answer(new WriteAnswer(FolderForTurn: folder));
    }

    public void Refuse() => Answer(WriteAnswer.Refused);

    private void ThrowUnlessOffered(string folder)
    {
        if (!Folders.Contains(folder)) throw new ArgumentException("The folder isn't one of those offered.", nameof(folder));
    }
}

/// <summary>What the user said to a <see cref="WriteQuestion"/>.</summary>
/// <param name="FolderToAdd">Null if the chat doesn't get another folder.</param>
/// <param name="FolderForTurn">Null if no folder is allowed only until the turn ends.</param>
public sealed record WriteAnswer(string? FolderToAdd = null, string? FolderForTurn = null)
{
    internal static readonly WriteAnswer Refused = new();

    public bool IsAllowed => FolderToAdd is not null || FolderForTurn is not null;
}
