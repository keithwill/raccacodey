using System.Text.Json;

namespace Raccacodey.Agent.Tools;

/// <summary>How a subagent passes on its result, which ends it. Each subagent has one of its own, and chats have
/// none.</summary>
internal sealed class SubagentResultTool : ITool
{
    public string Name => "subagent_result";

    public string Description => "Pass on your result and end. Call this once, when you have finished the task.";

    public string ParametersSchema => """
    {
      "type": "object",
      "properties": {
        "result": { "type": "string", "description": "What the task asks for, what you changed, and anything that is left to do. Only this is passed on." }
      },
      "required": ["result"],
      "additionalProperties": false
    }
    """;

    /// <summary>Null until the subagent has passed on something that isn't blank.</summary>
    public string? Result { get; private set; }

    public Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken)
    {
        if (!ToolArguments.TryGetString(arguments, "result", out var result, out var error))
            return Task.FromResult(ToolResult.Error(error));
        if (string.IsNullOrWhiteSpace(result))
            return Task.FromResult(ToolResult.Error("The result is empty, so nothing was passed on. Call this again with your complete result."));

        Result = result.Trim();
        return Task.FromResult(ToolResult.Ok("The result was passed on."));
    }
}
