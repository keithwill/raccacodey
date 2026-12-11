using System.Text.Json;
using Raccacodey.Agent.Processes;

namespace Raccacodey.Agent.Tools;

public sealed class StartProcessTool : ITool
{
    public string Name => "start_process";

    public string Description => "Start a command that keeps running in the background, such as a dev server, a watcher or a game with a window. It runs in the shell named in the system prompt, and gets no input. Waits up to 3 seconds, and returns the first output. If the same command is already running under this name, nothing is started. All chats share the processes. The user may be asked first.";

    public string ParametersSchema => """
    {
      "type": "object",
      "properties": {
        "name":              { "type": "string", "description": "A short name for the process, such as \"web\". The other process tools need it." },
        "command":           { "type": "string", "description": "The command, in the syntax of that shell." },
        "prefixes":          { "type": "array", "items": { "type": "string" }, "description": "The start of each program call in the command, such as [\"npm run\"] for 'npm run dev'. The user can allow these for good." },
        "working_directory": { "type": "string", "description": "Directory to run in, relative to the working folder, or absolute. Default: the working folder. Use this instead of 'cd'." }
      },
      "required": ["name", "command", "prefixes"],
      "additionalProperties": false
    }
    """;

    /// <summary>How long to wait for the command to end, so that one that fails at once shows up.</summary>
    internal TimeSpan WaitTime { get; init; } = TimeSpan.FromSeconds(3);

    public async Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken)
    {
        if (!ToolArguments.TryGetString(arguments, "name", out var name, out var error)
            || !CommandArguments.TryRead(arguments, context, out var read, out error))
            return ToolResult.Error(error);

        var (command, prefixes, directory) = read;
        var processes = context.Processes;
        var start = processes.Manager.Check(name, command, directory);
        if (start is null)
        {
            var refusal = await context.Commands.ApproveAsync(Name, command, directory, prefixes, cancellationToken)
                .ConfigureAwait(false);
            if (refusal is not null) return ToolResult.Error(refusal);

            // Only after asking. If the process above has ended in the meantime, it isn't started again.
            start = await processes.Manager.StartAsync(name, command, directory, context.Shell, cancellationToken)
                .ConfigureAwait(false);
        }
        if (start.Process is not { } process) return ToolResult.Error(start.Error!);

        processes.Follow(process, !start.WasRunning);
        if (!start.WasRunning) await process.WaitForEndAsync(WaitTime, cancellationToken).ConfigureAwait(false);

        var status = process.Status;
        var isRunning = status.State == ProcessState.Running;
        if (!isRunning) processes.Unfollow(process);

        var text = start.WasRunning && isRunning
            ? $"The background process \"{process.Name}\" was already running with this command, so nothing was started."
            : status.Describe(process.Name);
        // There is no exit code if it is running, or if somebody has stopped it.
        return new ToolResult(status.ExitCode is not (null or 0), $"{text}\n{ProcessText.DescribeOutput(process)}");
    }
}
