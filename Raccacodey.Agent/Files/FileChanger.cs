using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Files;

/// <summary>Changes files for one chat.</summary>
/// <param name="scratchFolder">The chat's scratch folder, where files aren't copied.</param>
/// <param name="dataFolder">Raccacodey's own folder, which is otherwise out of bounds.</param>
/// <param name="backupsFolder">Where the copies go. It is created when needed.</param>
/// <param name="getFolders">The folders the chat has now.</param>
/// <param name="allowance">What the user has allowed until the turn ends. Their answers are added to
/// it.</param>
/// <param name="asksBeforeEdits">Whether the user wants to be asked now about changes in the chat's
/// folders.</param>
/// <param name="allowsEverything">Whether the user wants nothing to be asked now, in or outside the chat's
/// folders.</param>
/// <param name="askAboutFolder">Asks the user about a real path outside those folders, and adds the folder
/// to the chat if they say so. Returns null if the question was taken away. What was checked before can have
/// changed then.</param>
/// <param name="askAboutEdit">Asks the user about a real path in those folders. Returns null like
/// <paramref name="askAboutFolder"/>.</param>
/// <param name="record">Keeps the change of the running tool call and saves it, or forgets it for null.
/// Called before the file is touched, and again once it has been changed.</param>
/// <param name="gate">Held while a file is changed. The whole app shares one.</param>
internal sealed class FileChanger(
    string scratchFolder,
    string dataFolder,
    string backupsFolder,
    Func<IReadOnlyList<string>> getFolders,
    TurnAllowance allowance,
    Func<bool> asksBeforeEdits,
    Func<bool> allowsEverything,
    Func<string, CancellationToken, Task<WriteAnswer?>> askAboutFolder,
    Func<string, CancellationToken, Task<bool?>> askAboutEdit,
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
        // The path that the user has said yes to, so that they aren't asked twice about one change.
        string? approved = null;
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

            var access = WriteRules.Check(real.Path, scratch.Path, data.Path, folders.Concat(allowance.Folders));
            if (access == WriteAccess.Refused)
                return new FileTargetResult(null, $"Can't change '{shown}': it is in Raccacodey's own data folder.");

            if (access == WriteAccess.Ask && !allowsEverything())
            {
                if (await askAboutFolder(real.Path, cancellationToken).ConfigureAwait(false) is not { } answer)
                    continue;
                if (!answer.IsAllowed)
                {
                    return new FileTargetResult(null, $"Can't change '{shown}': it isn't in one of this chat's folders, "
                        + "and the user didn't allow it. Don't try again unless they ask for it.");
                }

                if (answer.FolderToAdd is { } added) _note = DescribeAddedFolder(added);
                if (answer.FolderForTurn is { } allowed) allowance.AddFolder(allowed);
                approved = real.Path;
                // Checked again, because the answer can take long, and is only about the path that was shown.
                continue;
            }

            if (access == WriteAccess.Folder && real.Path != approved && asksBeforeEdits() && !allowsEverything()
                && !allowance.Edits
                && !allowance.Folders.Any(folder => WriteRules.IsInside(real.Path, folder)))
            {
                if (await askAboutEdit(real.Path, cancellationToken).ConfigureAwait(false) is not { } isAllowed)
                    continue;
                if (!isAllowed)
                {
                    return new FileTargetResult(null, $"'{shown}' wasn't changed, because the user didn't allow it. "
                        + "Don't try again unless they ask for it.");
                }

                allowance.Edits = true;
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
