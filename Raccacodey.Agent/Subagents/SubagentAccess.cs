using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Subagents;

/// <summary>The subagents of one chat, for its tools.</summary>
/// <param name="RunAsync">Gives a subagent this prompt, and waits until it has ended. Returns what the main model
/// is told. Throws if the whole turn is stopped, but not before the subagent has ended too.</param>
public sealed record SubagentAccess(Func<string, CancellationToken, Task<ToolResult>> RunAsync);
