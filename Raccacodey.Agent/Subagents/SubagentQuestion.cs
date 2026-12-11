using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Subagents;

/// <summary>Asks the user whether a subagent should go on, after the limit of round trips or an error of the
/// server.</summary>
public sealed class SubagentQuestion : UserQuestion<bool>
{
    internal SubagentQuestion(string? error) : base(RunSubagentTool.ToolName) => Error = error;

    /// <summary>What went wrong. Null if the subagent has reached the limit.</summary>
    public string? Error { get; }

    /// <summary>After the limit, the subagent can make as many round trips again. After an error, it repeats the
    /// request.</summary>
    public void GoOn() => Answer(true);

    /// <summary>Ends the subagent, and the main model goes on.</summary>
    public void Stop() => Answer(false);
}
