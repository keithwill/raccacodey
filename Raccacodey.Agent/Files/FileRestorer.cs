using System.Security.Cryptography;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Files;

/// <summary>Puts files back as they were before a turn. Only use it while holding the lock that
/// <see cref="FileChanger"/> takes.</summary>
/// <param name="backupsFolder">Where the copies are.</param>
internal sealed class FileRestorer(string backupsFolder)
{
    private static readonly StringComparer PathComparer = StringComparer.FromComparison(WriteRules.PathComparison);

    /// <summary>The text of a file as it was before a tool changed it. Empty if there was no file, and null if it
    /// wasn't UTF-8 text. Throws if the copy can't be read. Needs no lock, because a copy never changes.</summary>
    /// <param name="backupsFolder">The chat's backups folder, where the copy is.</param>
    public static async Task<string?> ReadOldTextAsync(string backupsFolder, FileChange change)
    {
        if (change.Copy is null) return "";

        var copy = Path.Combine(backupsFolder, change.Copy);
        return TextContent.TryDecode(await File.ReadAllBytesAsync(copy).ConfigureAwait(false))?.Text;
    }

    /// <summary>Puts back every file, or none if one of them may have been changed by something else and
    /// isn't in <paramref name="replace"/>.</summary>
    /// <param name="changes">All changes of the turn, oldest first.</param>
    /// <param name="replace">The files to put back whatever is in them now.</param>
    public async Task<UndoResult> RestoreAsync(IEnumerable<FileChange> changes, IEnumerable<string> replace)
    {
        var replaceable = replace.ToHashSet(PathComparer);
        var toRestore = new List<FileToRestore>();
        var changedSince = new List<string>();
        var failures = new List<UndoFailure>();

        foreach (var ofOneFile in changes.GroupBy(change => change.Path, PathComparer))
        {
            try
            {
                if (await CheckAsync([.. ofOneFile]).ConfigureAwait(false) is not { } file) continue;
                file = file with { CanReplaceAnything = replaceable.Contains(file.Path) };
                toRestore.Add(file);
                if (!file.IsAsTheTurnLeftIt && !file.CanReplaceAnything) changedSince.Add(file.Path);
            }
            catch (Exception ex)
            {
                // Whatever is wrong with one file, the others can still be put back.
                failures.Add(new UndoFailure(ofOneFile.Key, ex.Message));
            }
        }
        // Without the failures, because nothing has been tried yet.
        if (changedSince.Count > 0) return new UndoResult(false, [], changedSince, []);

        var putBack = new List<string>();
        foreach (var file in toRestore)
        {
            try
            {
                CheckPath(file.Path);
                if (file.Copy is null) await DeleteAsync(file).ConfigureAwait(false);
                else await WriteAsync(file, file.Copy).ConfigureAwait(false);
                putBack.Add(file.Path);
            }
            catch (Exception ex)
            {
                failures.Add(new UndoFailure(file.Path, ex.Message));
            }
        }
        return new UndoResult(failures.Count == 0, putBack, [], failures);
    }

    /// <summary>Looks at a file without touching it. Returns null if it is as it was before the turn, and
    /// throws if it can't be put back.</summary>
    private async Task<FileToRestore?> CheckAsync(IReadOnlyList<FileChange> changes)
    {
        var (path, copy) = (changes[0].Path, changes[0].Copy);
        CheckPath(path);

        var isFolder = Directory.Exists(path);
        var before = copy is null ? null : await HashCopyAsync(copy).ConfigureAwait(false);
        var now = isFolder ? null : await FileTarget.HashAsync(path).ConfigureAwait(false);
        if (now == before) return null;
        if (isFolder) throw new IOException("There is a folder in its place now.");

        // Without IsFinished, a null in After doesn't mean that the file was deleted.
        var isAsTheTurnLeftIt = changes[^1].IsFinished && now == changes[^1].After
            && await IsOnlyChangedByTheTurnAsync(changes, before).ConfigureAwait(false);
        return new FileToRestore(path, copy, now, isAsTheTurnLeftIt, CanReplaceAnything: false);
    }

    /// <summary>Whether each change found the file as the one before it had left it. Otherwise the user may
    /// have edited it in between, such as before trying again, and those edits would be lost.</summary>
    private async Task<bool> IsOnlyChangedByTheTurnAsync(IReadOnlyList<FileChange> changes, string? before)
    {
        for (var i = 1; i < changes.Count; i++)
        {
            string? found;
            try
            {
                found = changes[i].Copy is { } copy ? await HashCopyAsync(copy).ConfigureAwait(false) : null;
            }
            catch (Exception ex) when (FileTarget.IsFileError(ex))
            {
                return false;
            }

            // Nothing is lost if it was as it will be.
            if (found == before) continue;
            if (!changes[i - 1].IsFinished || found != changes[i - 1].After) return false;
        }
        return true;
    }

    /// <summary>Throws if a path that had no links when the file was changed doesn't lead to the same place
    /// any more.</summary>
    private static void CheckPath(string path)
    {
        var real = RealPath.Resolve(path);
        if (!real.Success) throw new IOException(real.Error);
        if (!real.Path.Equals(path, WriteRules.PathComparison))
            throw new IOException($"The path now leads somewhere else, to '{real.Path}'.");

        // Otherwise the file would seem to be deleted.
        var root = Path.GetPathRoot(path)!;
        if (!Directory.Exists(root)) throw new IOException($"'{root}' isn't available now.");
    }

    private static async Task DeleteAsync(FileToRestore file)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(
                file.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return;
        }

        // Open until it is deleted, so that nothing can write to it after the check.
        await using (stream.ConfigureAwait(false))
        {
            await CheckContentAsync(file, stream).ConfigureAwait(false);
            File.Delete(file.Path);
        }
    }

    private async Task WriteAsync(FileToRestore file, string copy)
    {
        // First, so that the file isn't touched if the copy can't be read.
        var source = FileTarget.OpenRead(GetCopyPath(copy));
        await using (source.ConfigureAwait(false))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file.Path)!);

            // CreateNew fails if there is a file after all.
            var mode = file.CanReplaceAnything ? FileMode.OpenOrCreate
                : file.Now is null ? FileMode.CreateNew
                : FileMode.Open;
            // In place, as tools write. Checked and written through one stream, so that nothing can write
            // to the file in between.
            var stream = new FileStream(
                file.Path, mode, FileAccess.ReadWrite, FileShare.Read, 0, FileOptions.Asynchronous);
            await using (stream.ConfigureAwait(false))
            {
                if (file.Now is not null) await CheckContentAsync(file, stream).ConfigureAwait(false);
                stream.Position = 0;
                await source.CopyToAsync(stream).ConfigureAwait(false);
                stream.SetLength(source.Length);
            }
        }
    }

    /// <summary>Throws if a file that the user wasn't asked about has changed since it was looked at.</summary>
    private static async Task CheckContentAsync(FileToRestore file, FileStream stream)
    {
        if (file.CanReplaceAnything) return;
        if (Convert.ToHexStringLower(await SHA256.HashDataAsync(stream).ConfigureAwait(false)) != file.Now)
            throw new IOException("Something else changed the file just now.");
    }

    private async Task<string> HashCopyAsync(string copy) =>
        await FileTarget.HashAsync(GetCopyPath(copy)).ConfigureAwait(false)
            ?? throw new FileNotFoundException("The copy of the file is missing.");

    private string GetCopyPath(string name) => Path.Combine(backupsFolder, name);

    /// <param name="Copy">The copy from before the turn. Null if the file is to be deleted.</param>
    /// <param name="Now">The hash of what is in the file. Null if there is none.</param>
    /// <param name="CanReplaceAnything">Whether the user has agreed to lose what is in the file.</param>
    private sealed record FileToRestore(
        string Path, string? Copy, string? Now, bool IsAsTheTurnLeftIt, bool CanReplaceAnything);
}
