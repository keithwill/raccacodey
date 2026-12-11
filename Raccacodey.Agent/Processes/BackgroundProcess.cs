using System.ComponentModel;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Storage;

namespace Raccacodey.Agent.Processes;

public enum ProcessState
{
    /// <summary>The shell is running.</summary>
    Running,

    /// <summary>The shell has ended, but something it started hasn't. This can be a game with a window, or only
    /// a compiler server that a build left behind.</summary>
    LeftRunning,

    /// <summary>Nothing is left.</summary>
    Ended,
}

/// <param name="ExitCode">That of the shell. Null while it is running, and if the process was
/// stopped.</param>
/// <param name="WasStopped">Whether it was stopped, and didn't end by itself.</param>
public sealed record ProcessStatus(ProcessState State, int? ExitCode = null, bool WasStopped = false)
{
    /// <summary>A sentence for the model about the process with this name and status.</summary>
    internal string Describe(string name)
    {
        var process = $"The background process \"{name}\"";
        return this switch
        {
            { State: ProcessState.Running } => $"{process} is running.",
            { WasStopped: true } => $"{process} was stopped.",
            { State: ProcessState.LeftRunning } =>
                $"{process} has ended with exit code {ExitCode}, but something it started is still running.",
            _ => $"{process} has ended with exit code {ExitCode}.",
        };
    }
}

/// <summary>A command that runs under a name until it ends or is stopped. <see cref="ProcessManager"/> starts
/// and stops it. It stays the same when it is restarted. Can be used from any thread.</summary>
public sealed class BackgroundProcess
{
    private const int MaxShortCommandLength = 300;

    private readonly AppPaths _paths;
    private readonly Action _reportChange;

    // Held while stopping and restarting, so that a process that is stopped during a restart doesn't go on.
    private readonly SemaphoreSlim _changing = new(1, 1);

    // Guards the fields below it, so that no status is read between a run and the one that takes its place.
    private readonly Lock _gate = new();
    private ProcessRun _run;
    private bool _isRestarting;

    private BackgroundProcess(
        string name, string command, string workingDirectory, Shell shell, AppPaths paths, Action reportChange)
    {
        Name = name;
        Command = command;
        WorkingDirectory = workingDirectory;
        Shell = shell;
        _paths = paths;
        _reportChange = reportChange;
        _run = StartRun();
    }

    /// <summary>Isn't used again, also not after the app has been restarted.</summary>
    public Guid Id { get; } = Guid.NewGuid();

    public string Name { get; }

    public string Command { get; }

    /// <summary>The command on one line, and only the start of a long one. For telling the model about
    /// it.</summary>
    internal string ShortCommand
    {
        get
        {
            var line = string.Join(' ', Command.Split(
                ['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (line.Length <= MaxShortCommandLength) return line;

            // Not between the two halves of an emoji.
            var isSplit = char.IsHighSurrogate(line[MaxShortCommandLength - 1]);
            return line[..(isSplit ? MaxShortCommandLength - 1 : MaxShortCommandLength)] + "…";
        }
    }

    /// <summary>An absolute path.</summary>
    public string WorkingDirectory { get; }

    public Shell Shell { get; }

    /// <summary>When it was started the last time.</summary>
    public DateTimeOffset Started => Run.Started;

    /// <summary>During a restart it is running all the time, or a chat would be told that it was
    /// stopped.</summary>
    public ProcessStatus Status
    {
        get { lock (_gate) return _isRestarting ? new ProcessStatus(ProcessState.Running) : _run.Status; }
    }

    private ProcessRun Run
    {
        get { lock (_gate) return _run; }
    }

    /// <summary>The end of the output since the last start.</summary>
    /// <param name="maxLength">In characters, and at most 100,000.</param>
    public OutputSnapshot ReadOutput(int maxLength = ProcessOutput.MaxLength) => Run.ReadOutput(maxLength);

    /// <summary>Throws <see cref="Win32Exception"/> if the shell can't be started.</summary>
    /// <param name="reportChange">Is called on any thread when there is more output or another status, the
    /// first time possibly before this returns.</param>
    internal static BackgroundProcess Start(
        string name, string command, string workingDirectory, Shell shell, AppPaths paths, Action reportChange) =>
        new(name, command, workingDirectory, shell, paths, reportChange);

    /// <summary>Waits until the process isn't <see cref="ProcessState.Running"/> any more, but no longer than
    /// this.</summary>
    internal async Task WaitForEndAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            await Run.ShellEnded.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
    }

    /// <summary>Returns false if it had already ended.</summary>
    internal async Task<bool> StopAsync()
    {
        await _changing.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Run.StopAsync().ConfigureAwait(false);
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>Stops what is left, and starts the same command again. Throws <see cref="Win32Exception"/> if
    /// the shell can't be started. The process is then as it was after stopping.</summary>
    internal async Task RestartAsync()
    {
        await _changing.WaitAsync().ConfigureAwait(false);
        ProcessRun? next = null;
        try
        {
            lock (_gate) _isRestarting = true;
            await Run.StopAsync().ConfigureAwait(false);
            next = StartRun();
        }
        finally
        {
            lock (_gate)
            {
                _run = next ?? _run;
                _isRestarting = false;
            }
            _changing.Release();
            // Also after a failure, because only now the status says that it has ended.
            _reportChange();
        }
    }

    private ProcessRun StartRun() => ProcessRun.Start(
        Shell, Command, WorkingDirectory, new ProcessOutput(_paths.ProcessesFolder, Name), _reportChange);
}
