using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Raccacodey.Agent.Tools;

/// <summary>The arguments that every tool with a command has.</summary>
/// <param name="Prefixes">What the model suggests to allow, which can be anything.</param>
/// <param name="Directory">Where to run it. An absolute path to a directory that exists.</param>
internal sealed record CommandArguments(string Command, IReadOnlyList<string> Prefixes, string Directory)
{
    /// <summary>Returns false with an error for the model if the command can't be run like this, so that the user
    /// isn't asked about it.</summary>
    public static bool TryRead(
        JsonElement arguments, ToolContext context, [NotNullWhen(true)] out CommandArguments? read, out string error)
    {
        read = null;
        if (!ToolArguments.TryGetString(arguments, "command", out var command, out error)
            || !ToolArguments.TryGetStrings(arguments, "prefixes", out var prefixes, out error)
            || !ToolArguments.TryGetString(arguments, "working_directory", ".", out var requested, out error)
            || !ToolArguments.TryResolvePath(context, requested, out var directory, out error))
            return false;

        if (string.IsNullOrWhiteSpace(command))
        {
            error = "The command is empty.";
            return false;
        }

        // The shell would only get what comes before it, which isn't the command the user was asked about.
        if (command.Contains('\0'))
        {
            error = "The command has a NUL character (\\u0000), which no shell can run. Nothing was run.";
            return false;
        }

        if (!System.IO.Directory.Exists(directory))
        {
            error = $"Directory not found: {ToolPaths.ToForwardSlashes(directory)}";
            return false;
        }

        read = new CommandArguments(command, prefixes, directory);
        return true;
    }
}
