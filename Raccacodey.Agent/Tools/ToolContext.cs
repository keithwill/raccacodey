using Raccacodey.Agent.Files;

namespace Raccacodey.Agent.Tools;

/// <summary>What a tool needs to know about the chat that calls it.</summary>
/// <param name="WorkingFolder">An absolute path. Relative paths and searches start here.</param>
/// <param name="Files">The only way for a tool to change files. One call can change one file,
/// once.</param>
public sealed record ToolContext(string WorkingFolder, IFileChanger Files);
