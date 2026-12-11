using System.Text.Json;

namespace Raccacodey.Agent.Tools;

public sealed class StopSubagentTool : ITool
{
    internal const string ToolName = "stop_subagent";

    public string Name => ToolName;

    public string Description => "Stop the subagent that is paused because the user sent a message. Only use this if the user wants it to stop, because it goes on by itself once you have finished your reply. Returns which files it has changed.";

    public string ParametersSchema => """
    {
      "type": "object",
      "properties": {},
      "additionalProperties": false
    }
    """;

    public async Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken)
    {
        if (context.Subagents is not { } subagents) return ToolResult.Error("A subagent can't stop another one.");

        // Not stopped by the token, because the subagent is stopped by it too.
        return await subagents.StopAsync().ConfigureAwait(false);
    }
}
