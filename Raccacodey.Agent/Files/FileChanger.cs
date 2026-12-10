using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Files;

/// <summary>Changes files for one chat.</summary>
/// <param name="scratchFolder">The chat's scratch folder, where files aren't copied.</param>
/// <param name="dataFolder">Raccacodey's own folder, which is otherwise out of bounds.</param>
/// <param name="backupsFolder">Where the copies go. It is created when needed.</param>
/// <param name="getFolders">The folders the chat has now.</param>
/// <param name="ask">Asks the user about a real path outside those folders, and adds the folder if they
/// say so.</param>
/// <param name="record">Keeps the change of the running tool call and saves it, or forgets it for null.
/// Called before the file is touched, and again once it has been changed.</param>
/// <param name="gate">Held while a file is changed. The whole app shares one.</param>
internal sealed class FileChanger(
    string scratchFolder,
    string dataFolder,
    string backupsFolder,
    Func<IReadOnlyList<string>> getFolders,
    Func<string, CancellationToken, Task<WriteAnswer>> ask,
    Action<FileChange?> record,
    SemaphoreSlim gate) : IFileChanger
{
    private string? _note;

    /// <summary>What the model is told about a folder that the user has added.</summary>
    internal static string DescribeAddedFolder(string folder) =>
        $"The user added the folder {ToolPaths.ToForwardSlashes(folder)}. You can write there too.";

    public async Task<FileTargetResult> OpenAsync(string path, CancellationToken cancellationToken)
    {
        var shown = ToolPaths.ToForwardSlashes(path);
        string? allowedOnce = null;
        while (true)
        {
            var real = RealPath.Resolve(path);
            if (!real.Success) return new FileTargetResult(null, real.Error);
            if (Directory.Exists(real.Path)) return new FileTargetResult(null, $"'{shown}' is a folder, not a file.");

            // Looked up every time, because links and the chat's folders can change while a turn runs.
            var scratch = RealPath.Resolve(scratchFolder);
            if (!scratch.Success) return new FileTargetResult(null, scratch.Error);
            var data = RealPath.Resolve(dataFolder);
            if (!data.Success) return new FileTargetResult(null, data.Error);
            // A folder that leads nowhere known allows nothing.
            var folders = getFolders().Select(RealPath.Resolve).Where(folder => folder.Success).Select(folder => folder.Path!);

            var access = WriteRules.Check(real.Path, scratch.Path, data.Path, folders);
            if (access == WriteAccess.Refused)
                return new FileTargetResult(null, $"Can't change '{shown}': it is in Raccacodey's own data folder.");

            if (access == WriteAccess.Ask && real.Path != allowedOnce)
            {
                var answer = await ask(real.Path, cancellationToken).ConfigureAwait(false);
                if (!answer.IsAllowed)
                {
                    return new FileTargetResult(null, $"Can't change '{shown}': it isn't in one of this chat's folders, "
                        + "and the user didn't allow it. Don't try again unless they ask for it.");
                }

                if (answer.FolderToAdd is { } added) _note = DescribeAddedFolder(added);
                else allowedOnce = real.Path;
                // Checked again, because the answer can take long, and is only about the path that was shown.
                continue;
            }

            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new FileTargetResult(
                new FileTarget(
                    real.Path, shown, access == WriteAccess.Scratch ? null : backupsFolder, record, gate, cancellationToken),
                null);
        }
    }

    public string? TakeNote()
    {
        var note = _note;
        _note = null;
        return note;
    }
}
