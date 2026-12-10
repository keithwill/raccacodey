namespace Raccacodey.Agent.Storage;

/// <summary>Writes files so that a crash partway leaves the old content, not half of the new.</summary>
internal static class AtomicFile
{
    /// <summary>
    /// Writes to a temporary file beside <paramref name="path"/> and moves it into place, creating
    /// the folder if needed. Calls for the same path must not overlap.
    /// </summary>
    public static void WriteAllText(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var temporary = path + ".tmp";
        File.WriteAllText(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }
}
