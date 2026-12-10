namespace Raccacodey.Agent.Files;

/// <summary>How undoing a turn went. Everything is empty when it wasn't tried, because the chat was
/// running or the turn can't be undone.</summary>
/// <param name="IsUndone">Whether every file is as it was before the turn.</param>
/// <param name="PutBack">The files that were put back just now, or deleted because the turn had created
/// them.</param>
/// <param name="ChangedSince">The files that something else may have changed. If there are any, no file
/// was touched. To go ahead, allow replacing them.</param>
/// <param name="Failures">The files that couldn't be put back. The others were.</param>
public sealed record UndoResult(
    bool IsUndone,
    IReadOnlyList<string> PutBack,
    IReadOnlyList<string> ChangedSince,
    IReadOnlyList<UndoFailure> Failures)
{
    internal static UndoResult NotTried { get; } = new(false, [], [], []);
}

/// <summary>A file that couldn't be put back.</summary>
/// <param name="Error">Why, worded for the user.</param>
public sealed record UndoFailure(string Path, string Error);
