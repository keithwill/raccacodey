namespace Raccacodey.Agent.Tools;

/// <summary>Converts between the paths the model writes and reads, and real ones. Nothing is blocked,
/// because reading is allowed anywhere.</summary>
internal static class ToolPaths
{
    /// <summary>The absolute path for one that is absolute, relative to the working folder, or that
    /// starts with <c>~</c> for the user's home folder. Throws if it isn't a possible path.</summary>
    public static string Resolve(string workingFolder, string path)
    {
        // "~name" is an ordinary file name.
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal))
            path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "/" + path[1..];

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, workingFolder));
    }

    /// <summary>The path to show the model: relative to the working folder when it is inside it, and
    /// absolute otherwise. <see cref="Resolve"/> turns it back into the same file. It always has
    /// forward slashes, since models often forget to escape backslashes in JSON.</summary>
    public static string Display(string workingFolder, string fullPath)
    {
        var relative = ToForwardSlashes(Path.GetRelativePath(workingFolder, fullPath));

        // On Windows, a path on another drive stays absolute.
        if (relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            return ToForwardSlashes(fullPath);

        // A folder that is really named "~" mustn't be taken for the home folder.
        return relative == "~" || relative.StartsWith("~/", StringComparison.Ordinal) ? "./" + relative : relative;
    }

    /// <summary>Changes nothing on Linux and macOS, where a backslash can be part of a name.</summary>
    public static string ToForwardSlashes(string path) => path.Replace(Path.DirectorySeparatorChar, '/');
}
