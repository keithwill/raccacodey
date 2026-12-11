using System.ComponentModel;
using System.Text.Json;
using Raccacodey.Agent.Commands;

namespace Raccacodey.Agent.Tools;

public sealed class RunCommandTool : ITool
{
    private const int DefaultTimeout = 60;
    private const int MaxTimeout = 600;

    public string Name => "run_command";

    public string Description => "Run a command in the shell named in the system prompt, and wait until it ends. Use start_process for anything that doesn't end by itself, such as a server, a watcher or a program with a window. It gets no input. Returns the exit code and the output. Long output is shortened and saved to a file that you can read or search, so there is no need to filter it. The user may be asked first.";

    public string ParametersSchema => """
    {
      "type": "object",
      "properties": {
        "command":           { "type": "string",  "description": "The command, in the syntax of that shell." },
        "prefixes":          { "type": "array", "items": { "type": "string" }, "description": "The start of each program call in the command, such as [\"dotnet build\"] for 'dotnet build src/App.csproj'. The user can allow these for good." },
        "working_directory": { "type": "string",  "description": "Directory to run in, relative to the working folder, or absolute. Default: the working folder. Use this instead of 'cd'." },
        "timeout_seconds":   { "type": "integer", "description": "The command is stopped after this time. Default 60, cap 600.", "minimum": 1, "maximum": 600 }
      },
      "required": ["command", "prefixes"],
      "additionalProperties": false
    }
    """;

    public async Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken)
    {
        if (!CommandArguments.TryRead(arguments, context, out var read, out var error)
            || !ToolArguments.TryGetInt(
                arguments, "timeout_seconds", DefaultTimeout, 1, MaxTimeout, out var timeout, out error))
            return ToolResult.Error(error);

        var (command, prefixes, directory) = read;
        var refusal = await context.Commands.ApproveAsync(Name, command, directory, prefixes, cancellationToken)
            .ConfigureAwait(false);
        if (refusal is not null) return ToolResult.Error(refusal);

        try
        {
            var result = await CommandRunner.RunAsync(
                context.Shell, command, directory, context.ScratchFolder, TimeSpan.FromSeconds(timeout),
                context.ReportOutput, cancellationToken).ConfigureAwait(false);
            return new ToolResult(result.ExitCode != 0, Describe(result, context.Shell, timeout));
        }
        catch (Win32Exception ex)
        {
            // Also when the command is too long, or the directory has been deleted in the meantime.
            return ToolResult.Error($"The command couldn't be started: {ex.Message}");
        }
    }

    private static string Describe(CommandResult result, Shell shell, int timeout)
    {
        var text = result.TimedOut
            ? $"The command was stopped, because it took longer than {timeout} seconds. "
                + "If it doesn't end by itself, use start_process."
            : $"Exit code: {result.ExitCode}";
        text += "\n" + (result.Output.Length > 0 ? result.Output : "(no output)");

        // The other shells say what is wrong.
        if (result is { TimedOut: false, ExitCode: not 0, Output: "" } && shell.Kind == ShellKind.Pwsh)
            text += "\nPowerShell also says nothing when a quote or bracket is missing.";
        if (result.IsStillWriting)
            text += "\n[Something the command started is still running, so this may not be all of its output.]";
        return text;
    }
}
