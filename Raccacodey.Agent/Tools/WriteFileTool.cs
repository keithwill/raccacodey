using System.Text.Json;

namespace Raccacodey.Agent.Tools;

public sealed class WriteFileTool : ITool
{
    public string Name => "write_file";

    public string Description => "Write a UTF-8 text file. Creates the file, with any missing folders, or replaces everything in it. Use 'edit_file' to change part of a file.";

    public string ParametersSchema => """
    {
      "type": "object",
      "properties": {
        "path":    { "type": "string", "description": "File path, relative to the working folder, or absolute." },
        "content": { "type": "string", "description": "The whole content of the file." }
      },
      "required": ["path", "content"],
      "additionalProperties": false
    }
    """;

    public async Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken)
    {
        if (!ToolArguments.TryGetString(arguments, "path", out var requested, out var error)
            || !ToolArguments.TryGetString(arguments, "content", out var content, out error)
            || !ToolArguments.TryResolvePath(context, requested, out var resolved, out error))
            return ToolResult.Error(error);

        var shown = ToolPaths.Display(context.WorkingFolder, resolved);
        if (Directory.Exists(resolved))
            return ToolResult.Error($"This is a folder, not a file: {shown}");

        try
        {
            // Also before opening it, which may have to ask the user.
            var (old, updated) = await PrepareAsync(resolved, content, cancellationToken).ConfigureAwait(false);
            if (IsSame(old, updated)) return Unchanged(shown);

            var opened = await context.Files.OpenAsync(resolved, cancellationToken).ConfigureAwait(false);
            if (!opened.Success) return ToolResult.Error(opened.Error);
            using var target = opened.Target;

            // Something else can have changed the file while this waited.
            (old, updated) = await PrepareAsync(target.Path, content, cancellationToken).ConfigureAwait(false);
            if (IsSame(old, updated)) return Unchanged(shown);

            if (await target.WriteAsync(updated).ConfigureAwait(false) is { } failure) return ToolResult.Error(failure);
            return ToolResult.Ok(old is null ? $"Created {shown}" : $"Replaced the content of {shown}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ToolResult.Error($"Failed to write '{shown}': {ex.Message}");
        }
    }

    /// <summary>Reads what is in the file now, which is null if there is none, and works out what to write
    /// in its place.</summary>
    private static async Task<(byte[]? Old, byte[] Updated)> PrepareAsync(
        string path, string content, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return (null, TextContent.Encode(content, withByteOrderMark: false));

        var old = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        if (TextContent.TryDecode(old) is not { } oldText)
            return (old, TextContent.Encode(content, withByteOrderMark: false));

        // The model can't see either of these in what read_file returns, so it doesn't know to keep them.
        if (oldText.CountLineEndings() is { Crlf: > 0, Lf: 0 }) content = TextContent.ToCrlf(content);
        return (old, TextContent.Encode(content, oldText.HasByteOrderMark));
    }

    private static bool IsSame(byte[]? old, byte[] updated) => old is not null && old.AsSpan().SequenceEqual(updated);

    private static ToolResult Unchanged(string shown) =>
        ToolResult.Ok($"{shown} already has this content, so nothing was changed.");
}
