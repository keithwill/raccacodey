using System.Text;
using System.Text.Json;
using Microsoft.Extensions.FileSystemGlobbing;

namespace Raccacodey.Agent.Tools;

public sealed class FindFilesTool : ITool
{
    private const int DefaultMaxResults = 200;
    private const int HardMaxResults = 2000;

    internal TimeSpan TimeLimit { get; init; } = FileSearch.DefaultTimeLimit;

    public string Name => "find_files";

    public string Description => "Recursively find files under a directory whose paths match a glob pattern. Returns paths relative to the working folder, or absolute if outside it. Common build and VCS directories (such as bin, node_modules and .git) are skipped; .gitignore is honored by default.";

    public string ParametersSchema => """
    {
      "type": "object",
      "properties": {
        "pattern":           { "type": "string",  "description": "Glob pattern relative to the directory searched (e.g. '**/*.cs')." },
        "path":              { "type": "string",  "description": "Directory to search, relative to the working folder, or absolute. Default '.'." },
        "respect_gitignore": { "type": "boolean", "description": "Honor the .gitignore of the directory searched. Default true." },
        "max_results":       { "type": "integer", "description": "Max matches. Default 200, cap 2000.", "minimum": 1, "maximum": 2000 }
      },
      "required": ["pattern"],
      "additionalProperties": false
    }
    """;

    public Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken) =>
        Task.FromResult(Execute(arguments, context, cancellationToken));

    private ToolResult Execute(JsonElement arguments, ToolContext context, CancellationToken cancellationToken)
    {
        if (!ToolArguments.TryGetString(arguments, "pattern", out var pattern, out var error)
            || !ToolArguments.TryGetString(arguments, "path", ".", out var requested, out error)
            || !ToolArguments.TryGetBool(arguments, "respect_gitignore", true, out var respectGitignore, out error)
            || !ToolArguments.TryGetInt(
                arguments, "max_results", DefaultMaxResults, 1, HardMaxResults, out var maxResults, out error)
            || !ToolArguments.TryResolvePath(context, requested, out var root, out error))
            return ToolResult.Error(error);

        if (!Directory.Exists(root))
            return ToolResult.Error($"Directory not found: {root}");

        Matcher matcher;
        try
        {
            matcher = FileSearch.CreateMatcher(pattern);
        }
        catch (ArgumentException ex)
        {
            return ToolResult.Error($"Invalid glob pattern: {ex.Message}");
        }

        var matches = new List<string>();
        var truncated = false;
        var timedOut = false;

        using var timeout = new CancellationTokenSource(TimeLimit);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            foreach (var file in FileSearch.Enumerate(root, matcher, respectGitignore, linked.Token))
            {
                if (matches.Count >= maxResults)
                {
                    truncated = true;
                    break;
                }
                matches.Add(ToolPaths.Display(context.WorkingFolder, file));
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            timedOut = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ToolResult.Error($"Failed to search '{root}': {ex.Message}");
        }

        matches.Sort(StringComparer.OrdinalIgnoreCase);

        var output = new StringBuilder();
        foreach (var match in matches) output.Append(match).Append('\n');

        if (matches.Count == 0)
            output.Append(timedOut ? "(no matches so far)\n" : "(no matches)\n");
        if (truncated)
            output.Append($"…[truncated at {maxResults} matches; narrow 'path' or 'pattern']\n");
        if (timedOut)
            output.Append($"…[incomplete: stopped after {TimeLimit.TotalSeconds} seconds; search a smaller directory with 'path']\n");

        return ToolResult.Ok(output.ToString());
    }
}
