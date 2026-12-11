using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Subagents;

/// <summary>The subagents of one chat, for its tools. There is one at a time.</summary>
/// <param name="RunAsync">Gives a subagent this prompt, and waits until it has ended or the user has interrupted it
/// with a message. Returns what the main model is told. Throws if the whole turn is stopped.</param>
/// <param name="StopAsync">Stops the paused subagent, and waits until it has ended. Returns what the main model is
/// told, which is an error if there is none.</param>
public sealed record SubagentAccess(
    Func<string, CancellationToken, Task<ToolResult>> RunAsync,
    Func<Task<ToolResult>> StopAsync);
