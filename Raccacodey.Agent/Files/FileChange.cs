using System.Text.Json.Serialization;

namespace Raccacodey.Agent.Files;

/// <summary>What a tool call did to a file. It is recorded before the file is touched, so that the copy
/// can always be found. Files in a chat's scratch folder have none.</summary>
/// <param name="Path">The real path, with no links in it.</param>
/// <param name="Copy">The name of the copy of the file as it was, in the chat's backups folder. Null if
/// there was no file.</param>
/// <param name="After">The SHA-256 of the new content. Null if the file was deleted, and until
/// <paramref name="IsFinished"/>.</param>
/// <param name="IsFinished">False while the file is being changed, and for good if that failed partway or
/// the app ended. The file can then be as it was, as it should be, or neither.</param>
/// <param name="Number">Counts up within a turn of the chat and its subagents. Null in chats from before there were
/// numbers, and until the chat has recorded the change.</param>
// A null is written out, because a file read back must have every property.
public sealed record FileChange(
    string Path,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Copy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? After,
    bool IsFinished,
    int? Number = null);
