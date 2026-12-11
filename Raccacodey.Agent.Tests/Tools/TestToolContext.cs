using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Tests.Tools;

/// <summary>Contexts for tools that are run without a chat.</summary>
internal static class TestToolContext
{
    /// <summary>For tools that mustn't run commands, use processes or report output, and that mustn't change files unless
    /// there is something to do it with.</summary>
    public static ToolContext Create(string workingFolder, IFileChanger? files = null) => new(
        workingFolder,
        Path.Combine(workingFolder, "scratch"),
        files ?? new NoFileChanger(),
        new Shell(ShellKind.Sh, "none", "none"),
        new NoCommands(),
        // Doesn't touch the disk, because there is no such folder.
        new ProcessAccess(
            new ProcessManager(new AppPaths(Path.Combine(workingFolder, "no data"))),
            (_, _) => throw new InvalidOperationException("This tool shouldn't start processes."),
            _ => throw new InvalidOperationException("This tool shouldn't use processes.")),
        _ => throw new InvalidOperationException("This tool shouldn't report output."));

    private sealed class NoCommands : ICommandApprover
    {
        public Task<string?> ApproveAsync(
            string toolName, string command, string workingDirectory, IReadOnlyList<string> suggestions,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("This tool shouldn't run commands.");
    }
}
