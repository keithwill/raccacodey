using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Subagents;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Sessions;

/// <summary>
/// What the tools of a chat, or of its subagent, get from the chat: the <see cref="ToolContext"/>, and the questions,
/// changes and output that its callbacks put in the chat. Can be used from any thread.
/// </summary>
/// <remarks>
/// It has no state, and so no lock. What it changes of the chat goes through the chat's own functions, which take the
/// chat's lock, and through the card of the tool that is running, which only that tool touches.
/// </remarks>
/// <param name="getFolders">All folders the chat can write in, apart from the scratch folder.</param>
/// <param name="isYoloModeOn">Whether YOLO mode is on in the settings now.</param>
/// <param name="addFolder">Adds a folder to the chat, with a note for the main model if the second argument is
/// true.</param>
/// <param name="save">Saves the chat, with <c>chat.json</c> if the argument is true.</param>
/// <param name="raiseChanged">Raises the chat's <see cref="LiveChat.Changed"/>.</param>
internal sealed class ChatTools(
    Guid id, ChatDependencies dependencies, Func<IReadOnlyList<string>> getFolders, ChatQuestions questions,
    Func<bool> isYoloModeOn, Action<string, bool> addFolder, Action<bool> save, Action raiseChanged)
{
    private readonly string _scratchFolder = dependencies.Store.GetScratchFolder(id);
    private readonly string _backupsFolder = dependencies.Store.GetBackupsFolder(id);

    /// <summary>What the tools need, for the main model or a subagent.</summary>
    /// <param name="turn">Where the calls are: the turn of the chat, or that of the subagent.</param>
    /// <param name="subagents">Null for a subagent, which can't start another.</param>
    public ToolContext Create(TurnRun run, ChatTurn turn, ProcessAccess processes, SubagentAccess? subagents)
    {
        var files = new FileChanger(
            _scratchFolder, dependencies.Store.DataFolder, _backupsFolder,
            getFolders, run.Turn.Allowance, AsksBeforeEdits, isYoloModeOn,
            (path, token) => AskAboutFolderAsync(turn, path, token),
            (path, token) => AskAboutEditAsync(turn, path, token),
            change => RecordChange(run.Turn, turn, change), dependencies.FileGate);
        var commands = new CommandApprover(
            run.Shell, () => dependencies.GetSettings().Permissions, SavePrefixes,
            async (question, token) => (await questions.AskAsync(turn, question, token).ConfigureAwait(false)).Answer);
        return new ToolContext(
            run.WorkingFolder, _scratchFolder, files, run.Shell, commands, processes,
            text => ReportOutput(turn, text), subagents);
    }

    private bool AsksBeforeEdits() => dependencies.GetSettings().Permissions is { AskBeforeEdits: true };

    /// <summary>Asks the user whether a tool can change a file outside the chat's folders, and adds the
    /// folder if that is the answer. Returns null like <see cref="ChatQuestions.AskAsync"/>. Only called by the
    /// tool that is running.</summary>
    private async Task<WriteAnswer?> AskAboutFolderAsync(ChatTurn turn, string path, CancellationToken cancellationToken)
    {
        var call = GetRunningCall(turn);
        var change = AsksBeforeEdits()
            ? await ProposedChange.ReadAsync(call.ToolName, call.ArgumentsJson, path, cancellationToken).ConfigureAwait(false)
            : null;
        var question = new WriteQuestion(call.ToolName, path, change);
        var (_, answer) = await questions.AskAsync(turn, question, cancellationToken).ConfigureAwait(false);
        // The result of the tool tells the model that asked. After a subagent, the main model needs a note.
        if (answer?.FolderToAdd is { } folder) addFolder(folder, question.IsFromSubagent);
        return answer;
    }

    /// <summary>Asks the user whether a tool can change a file in the chat's folders. Returns null like
    /// <see cref="ChatQuestions.AskAsync"/>. Only called by the tool that is running.</summary>
    private async Task<bool?> AskAboutEditAsync(ChatTurn turn, string path, CancellationToken cancellationToken)
    {
        var call = GetRunningCall(turn);
        var change = await ProposedChange.ReadAsync(call.ToolName, call.ArgumentsJson, path, cancellationToken)
            .ConfigureAwait(false);
        var question = new EditQuestion(call.ToolName, path, change);
        return await questions.AskAsync(turn, question, cancellationToken).ConfigureAwait(false) is (true, var isAllowed)
            ? isAllowed
            : null;
    }

    /// <summary>Adds prefixes to the allowed commands of every chat.</summary>
    private void SavePrefixes(IReadOnlyList<string> prefixes) => dependencies.UpdateSettings(settings =>
    {
        var permissions = settings.Permissions ?? new PermissionSettings();
        var allowed = permissions.AllowedCommands ?? [];
        return settings with
        {
            Permissions = permissions with { AllowedCommands = [.. allowed, .. prefixes.Except(allowed)] },
        };
    });

    /// <summary>Puts output on the card of the tool that is running. Only called by that tool.</summary>
    private void ReportOutput(ChatTurn turn, string text)
    {
        GetRunningCall(turn).AppendLiveOutput(text);
        raiseChanged();
    }

    /// <summary>Puts a change on the card of the tool that is running, or takes it off for null, and saves
    /// the chat. Only called by that tool.</summary>
    /// <param name="chatTurn">The turn of the chat, which has the numbers.</param>
    /// <param name="turn">Where the call is, which can be the turn of a subagent.</param>
    // No two at once, because the tool holds the gate for files.
    private void RecordChange(ChatTurn chatTurn, ChatTurn turn, FileChange? change)
    {
        var call = GetRunningCall(turn);
        if (change is { IsFinished: false } && call.Change is not null)
            throw new InvalidOperationException("A tool call can't change files twice.");

        call.Change = change is null ? null : change with
        {
            // Keeps it when the change is finished.
            Number = call.Change?.Number ?? (chatTurn.Changes.Max(earlier => earlier.Number) ?? 0) + 1,
        };
        save(true);
        raiseChanged();
    }

    // Nothing is added to the turn while a tool runs, apart from the message that interrupts run_subagent, which looks
    // for its card before that.
    private static ToolCallItem GetRunningCall(ChatTurn turn) => (ToolCallItem)turn.LastItem!;
}
