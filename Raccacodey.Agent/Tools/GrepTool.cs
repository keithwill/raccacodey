using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.FileSystemGlobbing;

namespace Raccacodey.Agent.Tools;

public sealed class GrepTool : ITool
{
    private const int DefaultMaxMatches = 100;
    private const int HardMaxMatches = 1000;
    private const int MaxLineLength = 1000;

    /// <summary>In characters, without the notes about what was left out.</summary>
    internal const int MaxOutputLength = 40_000;

    internal TimeSpan TimeLimit { get; init; } = FileSearch.DefaultTimeLimit;

    /// <summary>How long the pattern may take on one line before its file is given up.</summary>
    internal TimeSpan LineTimeLimit { get; init; } = TimeSpan.FromSeconds(2);

    public string Name => "grep";

    public string Description => "Search file contents for a .NET regex pattern, in one file or in all files under a directory. Results: path:line:content per match, with paths relative to the working folder, or absolute if outside it. Binary files and common build and VCS directories (such as bin, node_modules and .git) are skipped; .gitignore is honored by default.";

    public string ParametersSchema => """
    {
      "type": "object",
      "properties": {
        "pattern":           { "type": "string",  "description": ".NET regex to search per line. Anchors (^/$) match per line." },
        "path":              { "type": "string",  "description": "File or directory to search, relative to the working folder, or absolute. Default '.'." },
        "glob":              { "type": "string",  "description": "Glob to filter the files of a directory. Default '**/*' (e.g. '**/*.cs')." },
        "case_insensitive":  { "type": "boolean", "description": "Case-insensitive match. Default false." },
        "respect_gitignore": { "type": "boolean", "description": "Honor the .gitignore of the directory searched. Default true." },
        "max_matches":       { "type": "integer", "description": "Max matches. Default 100, cap 1000.", "minimum": 1, "maximum": 1000 }
      },
      "required": ["pattern"],
      "additionalProperties": false
    }
    """;

    public async Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken)
    {
        if (!ToolArguments.TryGetString(arguments, "pattern", out var pattern, out var error)
            || !ToolArguments.TryGetString(arguments, "path", ".", out var requested, out error)
            || !ToolArguments.TryGetString(arguments, "glob", "**/*", out var glob, out error)
            || !ToolArguments.TryGetBool(arguments, "case_insensitive", false, out var caseInsensitive, out error)
            || !ToolArguments.TryGetBool(arguments, "respect_gitignore", true, out var respectGitignore, out error)
            || !ToolArguments.TryGetInt(
                arguments, "max_matches", DefaultMaxMatches, 1, HardMaxMatches, out var maxMatches, out error)
            || !ToolArguments.TryResolvePath(context, requested, out var root, out error))
            return ToolResult.Error(error);

        var isFile = File.Exists(root);
        if (!isFile && !Directory.Exists(root))
            return ToolResult.Error($"File or directory not found: {root}");

        Regex regex;
        try
        {
            var options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
            if (caseInsensitive) options |= RegexOptions.IgnoreCase;
            regex = new Regex(pattern, options, LineTimeLimit);
        }
        catch (ArgumentException ex)
        {
            return ToolResult.Error($"Invalid regex: {ex.Message}");
        }

        Matcher matcher;
        try
        {
            matcher = FileSearch.CreateMatcher(glob);
        }
        catch (ArgumentException ex)
        {
            return ToolResult.Error($"Invalid glob pattern: {ex.Message}");
        }

        var output = new StringBuilder();
        var matchCount = 0;
        var tooSlow = new List<string>();
        string? fullAt = null;
        var timedOut = false;

        using var timeout = new CancellationTokenSource(TimeLimit);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            // The filters are for choosing between files, so a file that was named is always searched.
            var files = isFile ? [root] : FileSearch.Enumerate(root, matcher, respectGitignore, linked.Token);
            foreach (var file in files)
            {
                try
                {
                    if (await FileProbe.IsLikelyBinaryAsync(file, linked.Token).ConfigureAwait(false))
                    {
                        if (isFile) return ToolResult.Error($"Cannot search binary file: {file}");
                        continue;
                    }

                    await SearchFileAsync(file).ConfigureAwait(false);
                }
                catch (Exception ex) when (!isFile && ex is IOException or UnauthorizedAccessException)
                {
                    // One file that can't be read doesn't end the search.
                }

                if (fullAt is not null) break;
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

        if (matchCount == 0)
            output.Append(timedOut || tooSlow.Count > 0 ? "(no matches so far)\n" : "(no matches)\n");
        if (fullAt is not null)
            output.Append($"…[stopped at {fullAt}, so there may be more; narrow 'pattern', 'path' or 'glob']\n");
        if (timedOut)
            output.Append($"…[incomplete: stopped after {TimeLimit.TotalSeconds} seconds; search a smaller directory with 'path', or fewer files with 'glob']\n");
        if (tooSlow.Count > 0)
            output.Append($"…[incomplete: the pattern took too long on a line in {DescribeTooSlow()}, so the rest of it was skipped; use a simpler pattern]\n");

        return ToolResult.Ok(output.ToString());

        string DescribeTooSlow() =>
            tooSlow.Count == 1 ? tooSlow[0] : $"{tooSlow[0]} and {tooSlow.Count - 1} other files";

        // Adds the file's matches to the output, and sets fullAt when it is full.
        async Task SearchFileAsync(string file)
        {
            var display = ToolPaths.Display(context.WorkingFolder, file);

            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                bufferSize: 4096, useAsync: true);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

            var lineNumber = 0;
            while (await reader.ReadLineAsync(linked.Token).ConfigureAwait(false) is { } line)
            {
                linked.Token.ThrowIfCancellationRequested();
                lineNumber++;

                try
                {
                    if (!regex.IsMatch(line)) continue;
                }
                catch (RegexMatchTimeoutException)
                {
                    tooSlow.Add(display);
                    return;
                }

                if (line.Length > MaxLineLength) line = line[..MaxLineLength] + "…";
                var match = $"{display}:{lineNumber}:{line}\n";

                if (output.Length + match.Length > MaxOutputLength)
                {
                    fullAt = "40,000 characters";
                    return;
                }

                output.Append(match);
                if (++matchCount >= maxMatches)
                {
                    fullAt = $"{maxMatches} matches";
                    return;
                }
            }
        }
    }
}
