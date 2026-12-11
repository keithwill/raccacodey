using System.Text.Json;

namespace Raccacodey.Agent.Tools;

public sealed class RunSubagentTool : ITool
{
    internal const string ToolName = "run_subagent";

    public string Name => ToolName;

    public string Description => "Give a unit of work to a subagent and get its result. It works in a context of its own, and only its result comes back, so this chat stays small. Use it for each part of a larger task that can be described on its own, such as finding out how something works, making a change, or getting the tests to pass. It has the same folders and tools, but can't see this chat. Say everything it needs to know, and what to report.";

    public string ParametersSchema => """
    {
      "type": "object",
      "properties": {
        "prompt": { "type": "string", "description": "The task, with everything the subagent needs to know, and what to report." }
      },
      "required": ["prompt"],
      "additionalProperties": false
    }
    """;

    public async Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken)
    {
        if (!ToolArguments.TryGetString(arguments, "prompt", out var prompt, out var error))
            return ToolResult.Error(error);
        if (string.IsNullOrWhiteSpace(prompt)) return ToolResult.Error("The prompt is empty.");
        if (context.Subagents is not { } subagents) return ToolResult.Error("A subagent can't start another one.");

        return await subagents.RunAsync(prompt, cancellationToken).ConfigureAwait(false);
    }
}
