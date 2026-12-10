using System.Text;
using System.Text.Json;

namespace Raccacodey.Agent.Tools;

public sealed class EditFileTool : ITool
{
    public string Name => "edit_file";

    public string Description => "Replace exact text in an existing UTF-8 file. 'old_string' must match the file exactly, including spaces and line breaks, but without the line numbers that 'read_file' shows. It must be in the file exactly once, unless 'replace_all' is true. Use 'write_file' to create a file.";

    public string ParametersSchema => """
    {
      "type": "object",
      "properties": {
        "path":        { "type": "string",  "description": "File path, relative to the working folder, or absolute." },
        "old_string":  { "type": "string",  "description": "The exact text to replace, with enough around it to be unique." },
        "new_string":  { "type": "string",  "description": "The text to put in its place. Empty to delete it." },
        "replace_all": { "type": "boolean", "description": "Replace every match. Default false.", "default": false }
      },
      "required": ["path", "old_string", "new_string"],
      "additionalProperties": false
    }
    """;

    public async Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken)
    {
        if (!ToolArguments.TryGetString(arguments, "path", out var requested, out var error)
            || !ToolArguments.TryGetString(arguments, "old_string", out var oldString, out error)
            || !ToolArguments.TryGetString(arguments, "new_string", out var newString, out error)
            || !ToolArguments.TryGetBool(arguments, "replace_all", false, out var replaceAll, out error)
            || !ToolArguments.TryResolvePath(context, requested, out var resolved, out error))
            return ToolResult.Error(error);

        if (oldString.Length == 0)
            return ToolResult.Error("old_string must not be empty.");

        var shown = ToolPaths.Display(context.WorkingFolder, resolved);
        if (Directory.Exists(resolved))
            return ToolResult.Error($"This is a folder, not a file: {shown}");

        try
        {
            // Also before opening it, which may have to ask the user.
            var edit = await PrepareAsync(resolved).ConfigureAwait(false);
            if (edit.Error is not null) return ToolResult.Error(edit.Error);

            var opened = await context.Files.OpenAsync(resolved, cancellationToken).ConfigureAwait(false);
            if (!opened.Success) return ToolResult.Error(opened.Error);
            using var target = opened.Target;

            // Something else can have changed the file while this waited.
            edit = await PrepareAsync(target.Path).ConfigureAwait(false);
            if (edit.Error is not null) return ToolResult.Error(edit.Error);

            if (await target.WriteAsync(edit.Content).ConfigureAwait(false) is { } failure) return ToolResult.Error(failure);
            return ToolResult.Ok($"Edited {shown} ({edit.Count} replacement{(edit.Count == 1 ? "" : "s")})");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ToolResult.Error($"Failed to edit '{shown}': {ex.Message}");
        }

        // Works out the new content from what is in the file now.
        async Task<(byte[]? Content, int Count, string? Error)> PrepareAsync(string path)
        {
            if (!File.Exists(path)) return (null, 0, $"File not found: {shown}");

            var content = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            if (TextContent.TryDecode(content) is not { } old)
                return (null, 0, $"Cannot edit '{shown}': it is a binary file, or isn't UTF-8 text.");

            var matches = FindMatches(old.Text, oldString);
            if (matches.Count == 0)
            {
                return (null, 0, $"old_string was not found in {shown}. Read the file again and copy the text exactly. "
                    + "The line numbers that read_file shows aren't part of the text.");
            }
            if (matches.Count > 1 && !replaceAll)
            {
                return (null, 0, $"old_string was found {matches.Count} times in {shown}. Include more of the text around it "
                    + "to make it unique, or set replace_all to true.");
            }

            var text = Replace(old.Text, matches, WithLineEndingsOf(old, newString));
            return text == old.Text
                ? (null, 0, "old_string and new_string are the same, so there is nothing to change.")
                : (TextContent.Encode(text, old.HasByteOrderMark), matches.Count, null);
        }
    }

    /// <summary>Finds the text as it was given, and with CRLF line endings. The model can't see which of
    /// them a file has, and one file can have both.</summary>
    private static List<(int Start, int Length)> FindMatches(string text, string oldString)
    {
        var matches = FindExact(text, oldString);
        var withCrlf = TextContent.ToCrlf(oldString);
        if (withCrlf == oldString) return matches;

        var all = new List<(int Start, int Length)>();
        foreach (var match in matches.Concat(FindExact(text, withCrlf)).OrderBy(match => match.Start))
        {
            // In a file with both, two matches can share a line ending.
            if (all.Count == 0 || match.Start >= all[^1].Start + all[^1].Length) all.Add(match);
        }
        return all;
    }

    private static List<(int Start, int Length)> FindExact(string text, string value)
    {
        var matches = new List<(int, int)>();
        for (var start = 0; (start = text.IndexOf(value, start, StringComparison.Ordinal)) >= 0;)
        {
            // A match that begins or ends inside a CRLF would leave half of it behind.
            if (IsInsideCrlf(text, start) || IsInsideCrlf(text, start + value.Length))
            {
                start++;
                continue;
            }
            matches.Add((start, value.Length));
            start += value.Length;
        }
        return matches;
    }

    private static bool IsInsideCrlf(string text, int index) =>
        index > 0 && index < text.Length && text[index - 1] == '\r' && text[index] == '\n';

    private static string Replace(string text, List<(int Start, int Length)> matches, string newString)
    {
        var result = new StringBuilder();
        var end = 0;
        foreach (var (start, length) in matches)
        {
            result.Append(text, end, start - end).Append(newString);
            end = start + length;
        }
        return result.Append(text, end, text.Length - end).ToString();
    }

    /// <summary>Gives the text the line endings that most of the file has. It stays as it is when neither
    /// kind is in the majority.</summary>
    private static string WithLineEndingsOf(TextContent file, string text)
    {
        var (crlf, lf) = file.CountLineEndings();
        return crlf > lf ? TextContent.ToCrlf(text) : lf > crlf ? TextContent.ToLf(text) : text;
    }
}
