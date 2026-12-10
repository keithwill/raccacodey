namespace Raccacodey.Agent.Files;

/// <summary>What <see cref="WriteRules.Check"/> decided.</summary>
internal enum WriteAccess
{
    /// <summary>Allowed, in the chat's scratch folder. Files there aren't copied.</summary>
    Scratch,

    /// <summary>Not allowed, and the user isn't asked.</summary>
    Refused,

    /// <summary>Allowed, in one of the chat's folders.</summary>
    Folder,

    /// <summary>Only allowed if the user says so.</summary>
    Ask,
}

/// <summary>Decides where a chat can write. Nothing here touches the disk.</summary>
internal static class WriteRules
{
    /// <summary>How paths are compared, here and wherever a chat's folders are.</summary>
    internal static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    /// <summary>The first rule that fits decides. Every path must come from
    /// <see cref="RealPath.Resolve"/>, the folders too, or a link could get around the rules.</summary>
    /// <param name="path">The file to write or delete.</param>
    /// <param name="scratchFolder">This chat's scratch folder, which is in the data folder.</param>
    /// <param name="dataFolder">Raccacodey's own folder, with the settings and all chats.</param>
    /// <param name="folders">The chat's folders.</param>
    public static WriteAccess Check(string path, string scratchFolder, string dataFolder, IEnumerable<string> folders)
    {
        if (IsInside(path, scratchFolder)) return WriteAccess.Scratch;

        // Before the chat's folders, because one of them can hold the data folder, such as the user's home.
        if (IsInside(path, dataFolder)) return WriteAccess.Refused;

        return folders.Any(folder => IsInside(path, folder)) ? WriteAccess.Folder : WriteAccess.Ask;
    }

    /// <summary>Whether a path is the folder or anything in it. Both must be real paths.</summary>
    internal static bool IsInside(string path, string folder)
    {
        if (path.Equals(folder, PathComparison)) return true;

        // A drive such as C:\ already ends with a separator. For others it keeps "work2" out of "work".
        var start = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(start, PathComparison);
    }
}
