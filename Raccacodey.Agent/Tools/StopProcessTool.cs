using System.Text.Json;

namespace Raccacodey.Agent.Tools;

public sealed class StopProcessTool : ITool
{
    public string Name => "stop_process";

    public string Description => "Stop a background process and everything it has started.";

    public string ParametersSchema => """
    {
      "type": "object",
      "properties": {
        "name": { "type": "string", "description": "The name of the process." }
      },
      "required": ["name"],
      "additionalProperties": false
    }
    """;

    public async Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken)
    {
        if (!ToolArguments.TryGetString(arguments, "name", out var name, out var error))
            return ToolResult.Error(error);

        var processes = context.Processes;
        if (processes.Manager.Find(name) is not { } process)
            return ToolResult.Error(ProcessText.DescribeUnknown(name, processes.Manager));

        // If the turn is stopped meanwhile, the process is still stopped, and the model gets a note.
        var wasStopped = await processes.Manager.StopAsync(process).WaitAsync(cancellationToken).ConfigureAwait(false);
        processes.Unfollow(process);
        return ToolResult.Ok(wasStopped
            ? $"The background process \"{process.Name}\" was stopped."
            : $"The background process \"{process.Name}\" had already ended.");
    }
}
