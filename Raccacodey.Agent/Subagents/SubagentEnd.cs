using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Subagents;

internal enum SubagentOutcome
{
    /// <summary>It called <c>subagent_result</c>.</summary>
    Result,

    /// <summary>It ended its reply without that, also after the reminder.</summary>
    NoResult,

    /// <summary>The user stopped only the subagent.</summary>
    StoppedByUser,

    /// <summary>The main model stopped it, or the turn of the chat has ended.</summary>
    Stopped,
}

/// <summary>How a subagent ended, and what the main model is told about it.</summary>
/// <param name="Text">The result, or the last message that had any text, or the error of the server that the
/// subagent was stopped after. Null if there is none.</param>
internal sealed record SubagentEnd(SubagentOutcome Outcome, string? Text)
{
    /// <summary>The note for the next message, if the main model has no result to read it in.</summary>
    public const string StoppedNote = "The subagent was stopped before it had finished.";

    /// <summary>The note before the result, if that can't be the result of a tool.</summary>
    public const string FinishedNote = "The subagent has finished. Its result follows.";

    /// <param name="facts">From <see cref="DescribeFiles"/> and <see cref="DescribeProcesses"/>.</param>
    public ToolResult ToToolResult(IEnumerable<string> facts) => new(
        Outcome != SubagentOutcome.Result, string.Join('\n', [Describe(), .. facts.Select(fact => $"[{fact}]")]));

    /// <summary>The notes for the next message, if the turn has ended before the main model was told.</summary>
    /// <param name="facts">Like those of <see cref="ToToolResult"/>.</param>
    public IEnumerable<string> ToNotes(IEnumerable<string> facts) =>
    [
        Outcome switch
        {
            SubagentOutcome.Result => $"The subagent has finished. Its result was:\n{Text}",
            SubagentOutcome.NoResult => Describe(),
            _ => StoppedNote,
        },
        .. facts,
    ];

    private string Describe() => Outcome switch
    {
        SubagentOutcome.Result => Text!,
        SubagentOutcome.NoResult when Text is null =>
            "The subagent ended without calling subagent_result, and wrote no message.",
        SubagentOutcome.NoResult =>
            $"The subagent ended without calling subagent_result. Its last message was:\n{Text}",
        SubagentOutcome.StoppedByUser =>
            "The user stopped the subagent before it had finished. Don't start it again unless they ask for it."
                + (Text is null ? "" : $"\nThe server had given this error: {Text}"),
        _ => StoppedNote,
    };

    /// <summary>A sentence about the files that a subagent changed. Empty if there are none.</summary>
    public static IEnumerable<string> DescribeFiles(ChatTurn subagent, Func<string, string> getShownPath)
    {
        var files = subagent.ChangedFiles;
        if (files.Count > 0)
            yield return $"The subagent changed these files: {string.Join(", ", files.Select(getShownPath))}";
    }

    /// <summary>A sentence about the processes that a subagent left running. Empty if there are none.</summary>
    public static IEnumerable<string> DescribeProcesses(IReadOnlyList<string> names)
    {
        if (names.Count > 0)
        {
            yield return "The subagent started these background processes, which are still running: "
                + string.Join(", ", names);
        }
    }
}
