using System.Text.Json;

namespace Raccacodey.Agent.Tools;

/// <summary>Something the model can call.</summary>
public interface ITool
{
    string Name { get; }

    /// <summary>What the model is told about the tool.</summary>
    string Description { get; }

    /// <summary>The arguments, as a JSON Schema document.</summary>
    string ParametersSchema { get; }

    /// <summary>Runs the tool. A failure the model can do something about is returned as an error
    /// result, including arguments that are missing or of the wrong type. It throws
    /// <see cref="OperationCanceledException"/> when <paramref name="cancellationToken"/> is
    /// cancelled.</summary>
    Task<ToolResult> ExecuteAsync(JsonElement arguments, ToolContext context, CancellationToken cancellationToken);
}
