using System.Text.Json;

namespace Raccacodey.Agent.Tools;

public sealed class DeleteFileTool : ITool
{
    public string Name => "delete_file";

    public string Description => "Delete one file. Folders and links can't be deleted.";

    public string ParametersSchema => """
    {
      "type": "object",
      "properties": {
        "path": { "type": "string", "description": "File path, relative to the working folder, or absolute." }
      },
      "required": ["path"],
      "additionalProperties": false
    }
    """;

    public async Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken)
    {
        if (!ToolArguments.TryGetString(arguments, "path", out var requested, out var error)
            || !ToolArguments.TryResolvePath(context, requested, out var resolved, out error))
            return ToolResult.Error(error);

        var shown = ToolPaths.Display(context.WorkingFolder, resolved);
        try
        {
            // First, because a link to a folder is a folder too, and one whose target is gone is neither.
            // OpenAsync would follow it, and the file it leads to would be deleted.
            if (new FileInfo(resolved).LinkTarget is not null)
                return ToolResult.Error($"This is a link, which can't be deleted: {shown}");

            if (Directory.Exists(resolved))
                return ToolResult.Error($"This is a folder, which can't be deleted: {shown}");

            if (!File.Exists(resolved))
                return ToolResult.Error($"File not found: {shown}");

            var opened = await context.Files.OpenAsync(resolved, cancellationToken).ConfigureAwait(false);
            if (!opened.Success) return ToolResult.Error(opened.Error);
            using var target = opened.Target;

            return await target.DeleteAsync().ConfigureAwait(false) is { } failure
                ? ToolResult.Error(failure)
                : ToolResult.Ok($"Deleted {shown}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ToolResult.Error($"Failed to delete '{shown}': {ex.Message}");
        }
    }
}
