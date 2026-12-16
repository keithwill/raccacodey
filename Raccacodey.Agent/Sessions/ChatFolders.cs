using Raccacodey.Agent.Files;

namespace Raccacodey.Agent.Sessions;

/// <summary>
/// The folders a chat can write in, apart from its scratch folder: the working folder, and the others in the order
/// they were added. Folders are kept as they were given, after <see cref="Normalize"/>, and compared as paths of this
/// system. Not thread-safe: the chat's lock guards it.
/// </summary>
internal sealed class ChatFolders
{
    private readonly List<string> _added = [];

    /// <param name="working">Null means the scratch folder.</param>
    public ChatFolders(string? working = null, IEnumerable<string>? added = null)
    {
        Working = working;
        _added.AddRange(added ?? []);
    }

    /// <summary>Null means the chat works in its scratch folder.</summary>
    public string? Working { get; private set; }

    /// <summary>The other folders, in the order they were added. Copy it to keep it.</summary>
    public IReadOnlyList<string> Added => _added;

    /// <summary>The working folder, if there is one, and then the others.</summary>
    public IReadOnlyList<string> All => Working is null ? [.. _added] : [Working, .. _added];

    /// <summary>Adds a folder. The first one before the chat has started is the working folder. Returns false, and
    /// does nothing, if the chat already has it, or it is the scratch folder.</summary>
    public bool Add(string folder, string scratchFolder, bool hasStarted)
    {
        if (IsSame(folder, Working) || IsSame(folder, scratchFolder) || IndexOf(folder) >= 0) return false;

        if (Working is null && !hasStarted) Working = folder;
        else _added.Add(folder);
        return true;
    }

    /// <summary>Takes a folder away. If it is the working folder, the first of the others takes its place. Returns
    /// false, and does nothing, if the chat doesn't have it.</summary>
    /// <exception cref="InvalidOperationException">It is the working folder, and the chat has started.</exception>
    public bool Remove(string folder, bool hasStarted)
    {
        if (IsSame(folder, Working))
        {
            if (hasStarted)
                throw new InvalidOperationException("The working folder can't change after the first message.");
            Working = _added.FirstOrDefault();
            if (Working is not null) _added.RemoveAt(0);
            return true;
        }

        var index = IndexOf(folder);
        if (index < 0) return false;
        _added.RemoveAt(index);
        return true;
    }

    /// <summary>The full path without a separator at the end. Relative paths start at the current directory.</summary>
    public static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private int IndexOf(string folder) => _added.FindIndex(added => IsSame(folder, added));

    private static bool IsSame(string folder, string? other) => folder.Equals(other, WriteRules.PathComparison);
}
