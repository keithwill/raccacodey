namespace Raccacodey.Agent.Commands;

/// <summary>Decides whether a tool can run a command, and asks the user if it must.</summary>
public interface ICommandApprover
{
    /// <summary>Returns null if the command can run, and otherwise an error for the model. Can wait for the
    /// user, so check first what can be checked.</summary>
    /// <param name="toolName">The tool that wants to run it.</param>
    /// <param name="command">Exactly what will run.</param>
    /// <param name="workingDirectory">An absolute path.</param>
    /// <param name="suggestions">The prefixes that the model suggests to allow. They can be
    /// anything.</param>
    Task<string?> ApproveAsync(
        string toolName, string command, string workingDirectory, IReadOnlyList<string> suggestions,
        CancellationToken cancellationToken);
}
