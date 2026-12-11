using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Subagents;

namespace Raccacodey.Agent.Tools;

/// <summary>What a tool needs to know about the chat that calls it.</summary>
/// <param name="WorkingFolder">An absolute path. Relative paths and searches start here.</param>
/// <param name="ScratchFolder">The chat's own folder for temporary files. An absolute path.</param>
/// <param name="Files">The only way for a tool to change files. One call can change one file,
/// once.</param>
/// <param name="Shell">What commands run in.</param>
/// <param name="Commands">Has to be asked before every command.</param>
/// <param name="Processes">The background processes.</param>
/// <param name="ReportOutput">Shows more output to the user while the tool runs. The texts are put together
/// as they are. Can be called from any thread, but not by two at once, or after the tool has
/// ended.</param>
/// <param name="Subagents">Null for a subagent, which can't have any.</param>
public sealed record ToolContext(
    string WorkingFolder,
    string ScratchFolder,
    IFileChanger Files,
    Shell Shell,
    ICommandApprover Commands,
    ProcessAccess Processes,
    Action<string> ReportOutput,
    SubagentAccess? Subagents = null);
