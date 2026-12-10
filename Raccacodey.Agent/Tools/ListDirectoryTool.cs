using System.Text;
using System.Text.Json;

namespace Raccacodey.Agent.Tools;

public sealed class ListDirectoryTool : ITool
{
    private const int DefaultMaxEntries = 200;
    private const int HardMaxEntries = 1000;

    public string Name => "list_directory";

    public string Description => "List the immediate entries (files and subdirectories) of a directory. Directories are marked with a trailing slash. Returns up to 200 entries by default (cap 1000); pass 'max_results' to adjust.";

    public string ParametersSchema => """
    {
      "type": "object",
      "properties": {
        "path":        { "type": "string",  "description": "Directory path, relative to the working folder, or absolute. Use '.' for the working folder." },
        "max_results": { "type": "integer", "description": "Max entries. Default 200, cap 1000.", "minimum": 1, "maximum": 1000 }
      },
      "required": ["path"],
      "additionalProperties": false
    }
    """;

    public Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken) =>
        Task.FromResult(Execute(arguments, context, cancellationToken));

    private static ToolResult Execute(JsonElement arguments, ToolContext context, CancellationToken cancellationToken)
    {
        if (!ToolArguments.TryGetString(arguments, "path", out var requested, out var error)
            || !ToolArguments.TryGetInt(
                arguments, "max_results", DefaultMaxEntries, 1, HardMaxEntries, out var maxResults, out error)
            || !ToolArguments.TryResolvePath(context, requested, out var resolved, out error))
            return ToolResult.Error(error);

        if (!Directory.Exists(resolved))
            return ToolResult.Error($"Directory not found: {resolved}");

        try
        {
            var entries = new DirectoryInfo(resolved)
                .EnumerateFileSystemInfos()
                .OrderBy(e => e is DirectoryInfo ? 0 : 1)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .Take(maxResults + 1)
                .ToList();

            cancellationToken.ThrowIfCancellationRequested();

            var output = new StringBuilder();
            output.Append(resolved).Append(":\n");
            foreach (var entry in entries.Take(maxResults))
                output.Append(entry.Name).Append(entry is DirectoryInfo ? "/\n" : "\n");

            if (entries.Count == 0)
                output.Append("(empty)\n");

            if (entries.Count > maxResults)
                output.Append($"…[truncated at {maxResults} entries; narrow with find_files or grep]\n");

            return ToolResult.Ok(output.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ToolResult.Error($"Failed to list '{resolved}': {ex.Message}");
        }
    }
}
