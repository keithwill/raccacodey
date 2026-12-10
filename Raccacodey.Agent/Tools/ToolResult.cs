namespace Raccacodey.Agent.Tools;

/// <summary>What the model gets back from a tool.</summary>
public sealed record ToolResult(bool IsError, string Content)
{
    public static ToolResult Ok(string content) => new(false, content);
    public static ToolResult Error(string message) => new(true, message);
}
