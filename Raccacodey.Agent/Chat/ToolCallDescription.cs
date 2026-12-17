using System.Text.Encodings.Web;
using System.Text.Json;
using Raccacodey.Agent.Commands;

namespace Raccacodey.Agent.Chat;

/// <summary>What a tool call's card shows of it, from the tool's name and the arguments. Only the state of a call,
/// its output and its change to a file can change, so this is worked out once.</summary>
/// <param name="Title">A word or two for the tool.</param>
/// <param name="Summary">One line on what the call is about, such as its path or command. Can be empty.</param>
/// <param name="Arguments">The arguments, indented, or as the model wrote them if they aren't JSON.</param>
/// <param name="Change">What a write or edit would change. Null for other tools.</param>
/// <param name="Command">The command that <c>run_command</c> or <c>start_process</c> runs, as the model wrote it.
/// Null for other tools.</param>
/// <param name="Process">The name of the background process that <c>start_process</c> starts, made safe to
/// show.</param>
/// <param name="Directory">The directory that a command runs in, made safe to show. Null if it doesn't say.</param>
public sealed record ToolCallDescription(
    string Title,
    string Summary,
    string Arguments,
    FileChangeArgs? Change = null,
    string? Command = null,
    string? Process = null,
    string? Directory = null)
{
    // Keeps quotes and letters such as é readable. Blazor encodes the text for HTML.
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <param name="argumentsJson">As the model wrote it, which may not be valid JSON.</param>
    public static ToolCallDescription Of(string toolName, string argumentsJson)
    {
        var description = new ToolCallDescription(
            TitleOf(toolName), "", argumentsJson, FileChangeArgs.Parse(toolName, argumentsJson));
        try
        {
            using var document = JsonDocument.Parse(argumentsJson);
            var arguments = document.RootElement;
            description = description with { Arguments = JsonSerializer.Serialize(arguments, Indented) };
            if (arguments.ValueKind != JsonValueKind.Object) return description;

            if (toolName is not ("run_command" or "start_process"))
                return description with { Summary = Summarize(arguments) };

            var command = GetText(arguments, "command");
            var summary = CommandText.Show(command ?? "").ReplaceLineEndings(" ");
            var process = toolName == "start_process" && GetText(arguments, "name") is { } name
                ? CommandText.Show(name)
                : null;
            return description with
            {
                Summary = process is null ? summary : $"{process}: {summary}",
                Command = command,
                Process = process,
                Directory = GetText(arguments, "working_directory") is { } directory ? CommandText.Show(directory) : null,
            };
        }
        catch (JsonException)
        {
            // Shown as the model wrote it.
            return description;
        }
    }

    private static string TitleOf(string toolName) => toolName switch
    {
        "read_file" => "Read",
        "list_directory" => "List",
        "find_files" => "Find files",
        "grep" => "Search",
        "write_file" => "Write",
        "edit_file" => "Edit",
        "delete_file" => "Delete",
        "run_command" => "Run",
        "start_process" => "Start",
        "get_process_output" => "Process output",
        "stop_process" => "Stop process",
        // One that started a subagent has a card of its own.
        "run_subagent" => "Subagent",
        "stop_subagent" => "Stop subagent",
        "subagent_result" => "Pass on the result",
        var other => other,
    };

    private static string Summarize(JsonElement arguments)
    {
        var pattern = GetText(arguments, "pattern");
        // A background process has a name and not a path.
        var path = GetText(arguments, "path") ?? GetText(arguments, "name");
        var summary = pattern is null || path is null ? pattern ?? path ?? "" : $"{pattern} in {path}";
        return summary.ReplaceLineEndings(" ");
    }

    private static string? GetText(JsonElement arguments, string name) =>
        arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
