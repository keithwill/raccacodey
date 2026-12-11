using System.Text.Json;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Chat;

/// <summary>What a call of <c>write_file</c> or <c>edit_file</c> would change, from its arguments.</summary>
/// <param name="Path">As the model wrote it.</param>
/// <param name="OldText">What an edit replaces. Null for a write, whose arguments don't say what was in
/// the file, or whether there was one.</param>
/// <param name="NewText">What an edit puts in its place, or the whole content of a written file.</param>
/// <param name="IsEveryMatch">Whether an edit replaces every match.</param>
public sealed record FileChangeArgs(string Path, string? OldText, string NewText, bool IsEveryMatch = false)
{
    /// <summary>Null for other tools, and when an argument is missing or the JSON isn't valid.</summary>
    public static FileChangeArgs? Parse(string toolName, string argumentsJson)
    {
        if (toolName is not ("write_file" or "edit_file")) return null;
        try
        {
            using var document = JsonDocument.Parse(argumentsJson);
            var arguments = document.RootElement;
            if (arguments.ValueKind != JsonValueKind.Object || GetText(arguments, "path") is not { } path) return null;

            if (toolName == "write_file")
                return GetText(arguments, "content") is { } content ? new FileChangeArgs(path, null, content) : null;

            return GetText(arguments, "old_string") is { } oldText && GetText(arguments, "new_string") is { } newText
                && ToolArguments.TryGetBool(arguments, "replace_all", false, out var isEveryMatch, out _)
                ? new FileChangeArgs(path, oldText, newText, isEveryMatch)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? GetText(JsonElement arguments, string name) =>
        arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
