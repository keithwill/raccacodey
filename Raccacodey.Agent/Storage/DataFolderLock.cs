namespace Raccacodey.Agent.Storage;

/// <summary>
/// Held while the app runs, so that two copies never share a data folder. The system releases it if
/// the app crashes. The file is left behind afterwards, and means nothing by itself.
/// </summary>
public sealed class DataFolderLock : IDisposable
{
    private readonly FileStream _file;

    private DataFolderLock(FileStream file) => _file = file;

    /// <summary>
    /// Creates the data folder if needed and takes its lock. Returns null when another copy has it.
    /// A folder that can't be created or written to is an exception, not a null.
    /// </summary>
    public static DataFolderLock? TryAcquire(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        Directory.CreateDirectory(paths.Root);
        try
        {
            return new DataFolderLock(new FileStream(
                paths.LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void Dispose() => _file.Dispose();
}
