namespace Raccacodey.Agent.Tools;

/// <summary>What the model gets back from a tool.</summary>
public sealed record ToolResult(bool IsError, string Content)
{
    /// <summary>If this isn't null, the later calls in the same reply aren't run, and get this error as their
    /// result.</summary>
    public string? ErrorForLaterCalls { get; init; }

    public static ToolResult Ok(string content) => new(false, content);
    public static ToolResult Error(string message) => new(true, message);
}
