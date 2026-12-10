namespace Raccacodey.Agent.Tools;

/// <summary>What a tool needs to know about the chat that calls it.</summary>
/// <param name="WorkingFolder">An absolute path. Relative paths and searches start here.</param>
public sealed record ToolContext(string WorkingFolder);
