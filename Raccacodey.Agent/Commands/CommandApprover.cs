using Raccacodey.Agent.Storage;

namespace Raccacodey.Agent.Commands;

/// <summary>Applies the user's permissions to the commands of one run.</summary>
/// <param name="shell">The shell that the commands run in.</param>
/// <param name="getPermissions">The current permissions, or null for the defaults.</param>
/// <param name="savePrefixes">Adds prefixes to the permissions. Throws if they can't be saved.</param>
/// <param name="ask">Shows the question and waits for the answer. Returns null if the question was taken away. The
/// permissions can have changed then.</param>
internal sealed class CommandApprover(
    Shell shell,
    Func<PermissionSettings?> getPermissions,
    Action<IReadOnlyList<string>> savePrefixes,
    Func<CommandQuestion, CancellationToken, Task<CommandAnswer?>> ask) : ICommandApprover
{
    private readonly ShellSyntax _syntax = shell.IsPowerShell ? ShellSyntax.PowerShell : ShellSyntax.Bash;

    public async Task<string?> ApproveAsync(
        string toolName, string command, string workingDirectory, IReadOnlyList<string> suggestions,
        CancellationToken cancellationToken)
    {
        var split = CommandSplitter.Split(command, _syntax);
        var rules = new CommandRules(_syntax, OperatingSystem.IsWindows());
        CommandAnswer? answer;
        do
        {
            var permissions = getPermissions() ?? new PermissionSettings();
            if (permissions.AllowAllCommands || permissions.YoloMode) return null;

            IReadOnlyList<CommandPart>? uncovered = null;
            if (split.Parts is { } parts)
            {
                // The list can have nulls if the file was edited.
                uncovered = rules.FindUncovered(parts, (permissions.AllowedCommands ?? []).OfType<string>());
                if (uncovered.Count == 0) return null;
            }

            answer = await ask(
                new CommandQuestion(
                    toolName, command, workingDirectory, rules, uncovered, split.Reason, suggestions, savePrefixes),
                cancellationToken).ConfigureAwait(false);
        }
        while (answer is null);
        if (answer.IsAllowed) return null;

        const string refused = "The command wasn't run, because the user didn't allow it. "
            + "Don't try again unless they ask for it.";
        return answer.Note is { } note ? $"{refused} They said: {note}" : refused;
    }
}
