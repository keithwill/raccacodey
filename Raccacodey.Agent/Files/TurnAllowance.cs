namespace Raccacodey.Agent.Files;

/// <summary>What the user has allowed until the turn ends, also after Continue and Try again. It isn't
/// saved, so it is gone after a restart. It counts for the subagents of the turn too, so any thread can use
/// it.</summary>
internal sealed class TurnAllowance
{
    private readonly Lock _gate = new();
    private readonly List<string> _folders = [];
    private bool _edits;

    /// <summary>Whether files in the chat's folders can be changed without asking.</summary>
    public bool Edits
    {
        get { lock (_gate) return _edits; }
        set { lock (_gate) _edits = value; }
    }

    /// <summary>A snapshot of the folders outside the chat's own where files can be changed without asking.
    /// They were real paths when the user allowed them. They mustn't be resolved again, because one that has
    /// become a link since would then allow the place it leads to.</summary>
    public IReadOnlyList<string> Folders
    {
        get { lock (_gate) return [.. _folders]; }
    }

    public void AddFolder(string folder)
    {
        lock (_gate) _folders.Add(folder);
    }
}
