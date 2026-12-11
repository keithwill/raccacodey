using System.Text.Json;
using Raccacodey.Agent.Processes;

namespace Raccacodey.Agent.Tools;

public sealed class GetProcessOutputTool : ITool
{
    public string Name => "get_process_output";

    public string Description => "Get the state of a background process and the end of its output. Without a name, list all background processes.";

    public string ParametersSchema => """
    {
      "type": "object",
      "properties": {
        "name": { "type": "string", "description": "The name of the process." }
      },
      "additionalProperties": false
    }
    """;

    public Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken) =>
        Task.FromResult(Execute(arguments, context.Processes));

    private static ToolResult Execute(JsonElement arguments, ProcessAccess processes)
    {
        if (!ToolArguments.TryGetString(arguments, "name", "", out var name, out var error))
            return ToolResult.Error(error);

        if (name.Length == 0)
        {
            var all = processes.Manager.Processes;
            return ToolResult.Ok(all.Count > 0
                ? string.Join('\n', all.Select(process =>
                    $"{DescribeStatus(process, processes)} "
                    + $"Command in {ToolPaths.ToForwardSlashes(process.WorkingDirectory)}: {process.ShortCommand}"))
                : "There are no background processes.");
        }

        return processes.Manager.Find(name) is { } found
            ? ToolResult.Ok($"{DescribeStatus(found, processes)}\n{ProcessText.DescribeOutput(found)}")
            : ToolResult.Error(ProcessText.DescribeUnknown(name, processes.Manager));
    }

    private static string DescribeStatus(BackgroundProcess process, ProcessAccess processes)
    {
        var status = process.Status;
        if (status.State != ProcessState.Running) processes.Unfollow(process);
        return status.Describe(process.Name);
    }
}
