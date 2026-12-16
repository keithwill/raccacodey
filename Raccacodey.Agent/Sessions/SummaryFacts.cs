using Raccacodey.Agent.Files;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Sessions;

/// <summary>What the app knows itself, and adds to a summary of a chat or a subagent: the folders, the shell, the
/// processes that are running, the files that were changed, and a subagent that is paused.</summary>
internal static class SummaryFacts
{
    internal const string PausedSubagent =
        "A subagent is paused. It goes on by itself once you have finished your reply. Use stop_subagent if the user "
        + "wants it to stop.";

    /// <summary>How many of the changed files are named, the last ones that were changed.</summary>
    internal const int MaxChangedFiles = 30;

    /// <param name="folders">Where the model can write, the working folder first.</param>
    /// <param name="changedFiles">The paths of the changes, oldest first. A path can be there more than once.</param>
    /// <param name="showPath">Turns a path into what the tools show.</param>
    public static string[] Build(
        IReadOnlyList<string> folders, string shellName, IReadOnlyList<string> processes,
        IEnumerable<string> changedFiles, Func<string, string> showPath, bool isSubagentPaused)
    {
        List<string> facts =
        [
            $"You can write in: {string.Join(", ", folders.Select(ToolPaths.ToForwardSlashes))}",
            $"Commands run in: {shellName}",
        ];
        if (processes.Count > 0) facts.Add($"Background processes that are running: {string.Join(", ", processes)}");

        var files = changedFiles.Reverse().Distinct(StringComparer.FromComparison(WriteRules.PathComparison))
            .Take(MaxChangedFiles).Reverse().Select(showPath).ToList();
        if (files.Count > 0) facts.Add($"Files changed so far: {string.Join(", ", files)}");

        if (isSubagentPaused) facts.Add(PausedSubagent);
        return [.. facts];
    }
}
