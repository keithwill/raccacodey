namespace Raccacodey.Agent.Files;

/// <summary>What a tool is about to do to the text of a file, for the question about it.</summary>
/// <param name="OldText">The whole file as it was when the question was asked, or only the text that is
/// replaced if not <paramref name="IsWholeFile"/>. Empty if there is no file, and null if it isn't UTF-8
/// text.</param>
/// <param name="NewText">What takes its place.</param>
/// <param name="IsEveryMatch">Whether <paramref name="OldText"/> is replaced everywhere in the
/// file.</param>
public sealed record ProposedChange(string? OldText, string NewText, bool IsWholeFile, bool IsEveryMatch);
