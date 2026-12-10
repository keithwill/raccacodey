using System.Text;
using System.Text.Json;

namespace Raccacodey.Agent.Tools;

public sealed class ReadFileTool : ITool
{
    private const int MaxLines = 2000;
    private const int MaxLineLength = 2000;

    /// <summary>In characters, without the note about what was left out.</summary>
    internal const int MaxOutputLength = 40_000;

    public string Name => "read_file";

    public string Description => "Read a UTF-8 text file. Output has 1-indexed line numbers (like 'cat -n'). Returns up to 2000 lines or 40,000 characters at a time; use 'offset' and 'limit' to page through larger files. Long individual lines are truncated. Binary files are refused.";

    public string ParametersSchema => """
    {
      "type": "object",
      "properties": {
        "path":   { "type": "string",  "description": "File path, relative to the working folder, or absolute." },
        "offset": { "type": "integer", "description": "Line to start from (1-indexed). Default 1.", "minimum": 1 },
        "limit":  { "type": "integer", "description": "Max lines to return. Default and cap 2000.", "minimum": 1, "maximum": 2000 }
      },
      "required": ["path"],
      "additionalProperties": false
    }
    """;

    public async Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken)
    {
        if (!ToolArguments.TryGetString(arguments, "path", out var requested, out var error)
            || !ToolArguments.TryGetInt(arguments, "offset", 1, 1, int.MaxValue, out var offset, out error)
            || !ToolArguments.TryGetInt(arguments, "limit", MaxLines, 1, MaxLines, out var limit, out error)
            || !ToolArguments.TryResolvePath(context, requested, out var resolved, out error))
            return ToolResult.Error(error);

        if (Directory.Exists(resolved))
            return ToolResult.Error($"This is a folder, not a file: {resolved}. Use list_directory to see what is in it.");

        if (!File.Exists(resolved))
            return ToolResult.Error($"File not found: {resolved}");

        try
        {
            if (await FileProbe.IsLikelyBinaryAsync(resolved, cancellationToken).ConfigureAwait(false))
                return ToolResult.Error($"Cannot read binary file: {resolved}");

            await using var file = new FileStream(resolved, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                bufferSize: 4096, useAsync: true);
            using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

            var output = new StringBuilder();
            var totalLines = 0;
            var lastLine = 0;
            var full = false;

            // Reads to the end even when nothing more is returned, so that the total is right.
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                totalLines++;
                if (full || totalLines < offset) continue;

                if (line.Length > MaxLineLength) line = line[..MaxLineLength] + "…";
                var numbered = $"{totalLines,6}\t{line}\n";

                if (totalLines - offset >= limit || output.Length + numbered.Length > MaxOutputLength)
                {
                    full = true;
                    continue;
                }

                output.Append(numbered);
                lastLine = totalLines;
            }

            if (totalLines == 0)
                return ToolResult.Ok("(empty file)");

            if (lastLine == 0)
                return ToolResult.Ok($"(file has {totalLines} lines; offset {offset} is past end)");

            if (lastLine < totalLines)
                output.Append($"…[showing lines {offset}-{lastLine} of {totalLines}; use offset={lastLine + 1} to continue]\n");

            return ToolResult.Ok(output.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ToolResult.Error($"Failed to read '{resolved}': {ex.Message}");
        }
    }
}
