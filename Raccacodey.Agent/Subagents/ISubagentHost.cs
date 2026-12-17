using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Subagents;

/// <summary>What <see cref="ChatSubagent"/> needs of its chat.</summary>
internal interface ISubagentHost
{
    string ScratchFolder { get; }

    IReadOnlyList<string> AddedFolders { get; }

    int? MaxContextTokens { get; }

    /// <summary>The processes that the main model believes to be running. Needs the chat's lock, apart from passing
    /// it on.</summary>
    List<SavedProcess> Processes { get; }

    /// <summary>Needs the chat's lock.</summary>
    ChatNotes Notes { get; }

    string GetShownPath(string path);

    /// <summary>What the tools of a subagent need.</summary>
    ToolContext CreateToolContext(TurnRun run, ChatTurn turn, ProcessAccess processes);

    /// <summary>What the app adds to a summary of the subagent's chat.</summary>
    string[] GetFacts(Shell shell, ChatTurn subagentTurn, SubagentProcesses processes);

    /// <summary>Shows a question in the chat and waits for the answer, or returns without one.</summary>
    Task<(bool IsAnswered, TAnswer? Answer)> AskAsync<TAnswer>(
        ChatTurn turn, UserQuestion<TAnswer> question, CancellationToken cancellationToken);

    void Save(bool includingChat);

    /// <summary>Raises the chat's <see cref="LiveChat.Changed"/>.</summary>
    void RaiseChanged();

    /// <summary>Keeps a note for the next message. Needs the chat's lock.</summary>
    void AddNote(string note);

    /// <summary>Adds a note about each process that isn't running any more. Needs the chat's lock.</summary>
    void AddProcessNotes();
}
