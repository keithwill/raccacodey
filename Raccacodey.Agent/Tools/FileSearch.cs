using Microsoft.Extensions.FileSystemGlobbing;

namespace Raccacodey.Agent.Tools;

/// <summary>
/// Walks folders for <see cref="FindFilesTool"/> and <see cref="GrepTool"/>, with a glob filter, a
/// fixed list of folders to skip, and (optionally) the <c>.gitignore</c> of the folder searched.
/// </summary>
internal static class FileSearch
{
    /// <summary>How long a search may take before it returns what it has found.</summary>
    public static readonly TimeSpan DefaultTimeLimit = TimeSpan.FromSeconds(30);

    /// <summary>Skipped whatever <c>.gitignore</c> says, unless the search starts in one.</summary>
    private static readonly HashSet<string> SkippedFolders = new(
        [".git", "node_modules", "bin", "obj", ".vs", "dist", "out", ".idea"],
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

    /// <summary>Throws <see cref="ArgumentException"/> if the glob isn't valid.</summary>
    public static Matcher CreateMatcher(string glob)
    {
        var matcher = new Matcher(StringComparison.OrdinalIgnoreCase);
        matcher.AddInclude(glob);
        return matcher;
    }

    /// <summary>
    /// The absolute paths of the files under <paramref name="root"/> whose path relative to it
    /// matches. Links to other folders aren't followed, since they can lead back to a parent.
    /// Folders that can't be read are left out, except that <paramref name="root"/> itself throws.
    /// </summary>
    public static IEnumerable<string> Enumerate(
        string root, Matcher matcher, bool respectGitignore, CancellationToken cancellationToken)
    {
        var ignore = respectGitignore ? LoadGitignore(root) : null;

        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = pending.Pop();

            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(folder).EnumerateFileSystemInfos();
            }
            catch (Exception ex) when (folder != root && ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var relative = ToolPaths.ToForwardSlashes(Path.GetRelativePath(root, entry.FullName));
                if (entry is DirectoryInfo)
                {
                    if (SkippedFolders.Contains(entry.Name)) continue;
                    // Rules for folders only match with a slash at the end.
                    if (ignore is not null && ignore.IsIgnored(relative + "/")) continue;
                    if (IsLink(entry)) continue;
                    pending.Push(entry.FullName);
                }
                else
                {
                    if (ignore is not null && ignore.IsIgnored(relative)) continue;
                    if (!matcher.Match(relative).HasMatches) continue;
                    yield return entry.FullName;
                }
            }
        }
    }

    /// <summary>Whether a folder is a symbolic link or junction. The <c>ReparsePoint</c> attribute
    /// doesn't tell, because OneDrive's folders have it too.</summary>
    private static bool IsLink(FileSystemInfo folder)
    {
        try
        {
            return folder.LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It can't be told, and a search that skips a folder is better than one that goes in circles.
            return true;
        }
    }

    private static Ignore.Ignore? LoadGitignore(string root)
    {
        var path = Path.Combine(root, ".gitignore");
        if (!File.Exists(path)) return null;

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var ignore = new Ignore.Ignore();
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
            try
            {
                ignore.Add(line);
            }
            catch (ArgumentException)
            {
                // Such as [z-a]. Git passes over these too.
            }
        }
        return ignore;
    }
}
