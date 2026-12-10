using System.Diagnostics.CodeAnalysis;

namespace Raccacodey.Agent.Files;

/// <summary>What <see cref="RealPath.Resolve"/> found.</summary>
/// <param name="Path">Where the path really leads. Null after an error.</param>
/// <param name="Error">Why that can't be told, worded for the model. Null after a success.</param>
internal sealed record RealPathResult(string? Path, string? Error)
{
    [MemberNotNullWhen(true, nameof(Path))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool Success => Error is null;
}

/// <summary>Follows the symbolic links and junctions in a path, so that a write is checked against
/// the place it really goes to.</summary>
internal static class RealPath
{
    private const int MaxLinks = 40;

    /// <summary>
    /// The place an absolute path leads to. Parts that don't exist yet stay as they are, also when a
    /// link leads to them. There is an error, and never a guess, when a link can't be followed.
    /// </summary>
    public static RealPathResult Resolve(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("The path must be absolute.", nameof(path));

        try
        {
            var current = path;
            for (var links = 0; links <= MaxLinks; links++)
            {
                // Also writes out short names such as PROGRA~1, which would hide a folder too.
                current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(current));
                if (OperatingSystem.IsWindows() && FindWindowsError(current) is { } error)
                    return new RealPathResult(null, $"Can't use the path '{path}': {error}");

                // Starting again with the target also finds the links inside it.
                if (FollowFirstLink(current) is not { } target) return new RealPathResult(current, null);
                current = target;
            }

            return new RealPathResult(null, $"Can't use the path '{path}': it has too many links, or links that go in a circle.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new RealPathResult(null, $"Can't tell where the path '{path}' leads: {ex.Message}");
        }
    }

    /// <summary>The path with its first link replaced by the link's target, or null when it has none.</summary>
    private static string? FollowFirstLink(string fullPath)
    {
        var current = Path.GetPathRoot(fullPath)!;
        var parts = fullPath[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);

        for (var i = 0; i < parts.Length; i++)
        {
            current = Path.Combine(current, parts[i]);

            FileAttributes attributes;
            try
            {
                // These are the link's own, so a link whose target is gone is found too.
                attributes = File.GetAttributes(current);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }

            // OneDrive's folders have the attribute as well, but no target.
            if (!attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            if (new FileInfo(current).ResolveLinkTarget(returnFinalTarget: false) is not { } target) continue;

            return Path.Combine([target.FullName, .. parts[(i + 1)..]]);
        }

        return null;
    }

    /// <summary>Finds paths that Windows doesn't treat as ordinary files, such as devices.</summary>
    private static string? FindWindowsError(string fullPath)
    {
        if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal)
            || fullPath.StartsWith(@"\\.\", StringComparison.Ordinal)
            || fullPath.StartsWith(@"\??\", StringComparison.Ordinal))
            return "it names a device, or starts with a prefix that isn't supported.";

        // The text after it would go in a hidden stream. The one after a drive letter is at index 1.
        return fullPath.IndexOf(':', 2) >= 0 ? "a name can't contain ':'." : null;
    }
}
