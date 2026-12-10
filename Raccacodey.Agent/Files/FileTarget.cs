using System.Security.Cryptography;

namespace Raccacodey.Agent.Files;

/// <summary>A file that a tool can change once. No other file in the app is changed until it is
/// disposed. Both methods return why the change failed, worded for the model, or null.</summary>
public sealed class FileTarget : IDisposable
{
    private readonly string _shownPath;
    private readonly string? _backupsFolder;
    private readonly Action<FileChange?> _record;
    private readonly SemaphoreSlim _gate;
    private readonly CancellationToken _cancellationToken;
    private bool _isDisposed;

    /// <param name="path">A path that was checked.</param>
    /// <param name="shownPath">The path to use in errors.</param>
    /// <param name="backupsFolder">Null for a file that isn't copied, whose change isn't recorded
    /// either.</param>
    /// <param name="record">See <see cref="FileChanger"/>.</param>
    /// <param name="gate">Already held. Released when this is disposed.</param>
    /// <param name="cancellationToken">Only heeded until the file is touched.</param>
    internal FileTarget(
        string path, string shownPath, string? backupsFolder, Action<FileChange?> record, SemaphoreSlim gate,
        CancellationToken cancellationToken)
    {
        Path = path;
        _shownPath = shownPath;
        _backupsFolder = backupsFolder;
        _record = record;
        _gate = gate;
        _cancellationToken = cancellationToken;
    }

    /// <summary>Where the file really is. Read it from here, because this is the path that was
    /// checked.</summary>
    public string Path { get; }

    /// <summary>Creates the file, with the folders it needs, or replaces what is in it.</summary>
    public Task<string?> WriteAsync(ReadOnlyMemory<byte> content) =>
        ChangeAsync(() => WriteContentAsync(content), Convert.ToHexStringLower(SHA256.HashData(content.Span)));

    /// <summary>Deletes the file. It is an error if there is none.</summary>
    public async Task<string?> DeleteAsync()
    {
        // File.Delete says nothing about it.
        if (!File.Exists(Path)) return $"There is no file '{_shownPath}'.";

        return await ChangeAsync(
            () =>
            {
                File.Delete(Path);
                return Task.CompletedTask;
            },
            after: null).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _gate.Release();
    }

    private async Task<string?> ChangeAsync(Func<Task> change, string? after)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        _cancellationToken.ThrowIfCancellationRequested();

        string? copy = null;
        if (_backupsFolder is not null)
        {
            try
            {
                copy = await CopyAsync(_backupsFolder).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                return $"'{_shownPath}' wasn't changed, because it couldn't be copied first: {ex.Message}";
            }
            _record(new FileChange(Path, copy, After: null, IsFinished: false));
        }

        // From here on nothing is cancelled, so that the file isn't left half written.
        try
        {
            await change().ConfigureAwait(false);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            var error = $"Couldn't change '{_shownPath}': {ex.Message}";
            if (_backupsFolder is null) return error;
            if (!await IsAsItWasAsync(copy).ConfigureAwait(false))
                return error + " The file may be damaged now, so read it before going on.";

            _record(null);
            // Only now, because until then the saved chat needs it.
            if (copy is not null) TryDelete(GetCopyPath(copy));
            return error;
        }

        if (_backupsFolder is not null) _record(new FileChange(Path, copy, after, IsFinished: true));
        return null;
    }

    /// <summary>Copies the file and returns the name of the copy, or null if there is no file.</summary>
    private async Task<string?> CopyAsync(string backupsFolder)
    {
        FileStream source;
        try
        {
            source = OpenRead(Path);
        }
        // Not File.Exists, which also says no when the file can't be looked up.
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        await using (source.ConfigureAwait(false))
        {
            Directory.CreateDirectory(backupsFolder);
            var name = Guid.NewGuid().ToString();
            var copyPath = GetCopyPath(name);
            try
            {
                // Not File.Copy, which makes the copy read-only if the file is. The chat then couldn't be
                // deleted.
                var copy = new FileStream(
                    copyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0, FileOptions.Asynchronous);
                await using (copy.ConfigureAwait(false))
                    await source.CopyToAsync(copy, _cancellationToken).ConfigureAwait(false);
                _cancellationToken.ThrowIfCancellationRequested();
                return name;
            }
            catch
            {
                TryDelete(copyPath);
                throw;
            }
        }
    }

    private async Task WriteContentAsync(ReadOnlyMemory<byte> content)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);

        // In place, which keeps the file's permissions and hard links. Not FileMode.Create, which fails on
        // a hidden file. Without a buffer, so that errors come from here.
        var stream = new FileStream(
            Path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 0, FileOptions.Asynchronous);
        await using (stream.ConfigureAwait(false))
        {
            await stream.WriteAsync(content).ConfigureAwait(false);
            stream.SetLength(content.Length);
        }
    }

    /// <summary>Whether a failed change has left the file alone. False when that can't be told.</summary>
    private async Task<bool> IsAsItWasAsync(string? copy)
    {
        try
        {
            var before = copy is null ? null : await HashAsync(GetCopyPath(copy)).ConfigureAwait(false);
            return await HashAsync(Path).ConfigureAwait(false) == before;
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            return false;
        }
    }

    /// <summary>The hash of a file, or null if there is none.</summary>
    internal static async Task<string?> HashAsync(string path)
    {
        try
        {
            var stream = OpenRead(path);
            await using (stream.ConfigureAwait(false))
                return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    // Fails while another program is writing the file.
    internal static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);

    private string GetCopyPath(string name) => System.IO.Path.Combine(_backupsFolder!, name);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            // It only takes up space until the chat is deleted.
        }
    }

    internal static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException;
}
