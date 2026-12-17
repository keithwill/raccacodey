using System.ComponentModel;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Processes;

/// <summary>What came of starting a process. Either there is a process or an error.</summary>
/// <param name="WasRunning">The same command was already running under this name, so nothing was
/// started.</param>
/// <param name="Error">Why nothing was started, for the model.</param>
internal sealed record ProcessStart(BackgroundProcess? Process, bool WasRunning = false, string? Error = null);

/// <summary>
/// The background processes, which all chats share. Each has a name, and stays in the list after it has ended,
/// until another one takes its name or the app closes. Can be used from any thread. Only create it while
/// holding the <see cref="DataFolderLock"/>, because that empties the folder with their output.
/// </summary>
public sealed class ProcessManager
{
    private const int MaxNameLength = 60;

    private readonly AppPaths _paths;

    // Held from the check of a name until its process runs, so that two starts at once can't both have it.
    private readonly SemaphoreSlim _starting = new(1, 1);

    // Guards the fields below it. Never held while raising an event or using a process.
    private readonly Lock _gate = new();
    private readonly List<BackgroundProcess> _processes = [];
    // How those ended whose name another one has taken, by their ids.
    private readonly Dictionary<Guid, ProcessStatus> _replaced = [];
    private bool _isClosed;

    public ProcessManager(AppPaths paths)
        : this(paths, deletesOldOutput: true)
    {
    }

    /// <summary>For tests, which can leave the disk alone when they start no process.</summary>
    /// <param name="deletesOldOutput">Whether to empty the folder with the output of the last run's
    /// processes.</param>
    internal ProcessManager(AppPaths paths, bool deletesOldOutput)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
        if (deletesOldOutput) DeleteOldOutput();
    }

    /// <summary>A snapshot of the list: first those that are running or left running, and the newest of each
    /// first.</summary>
    public IReadOnlyList<BackgroundProcess> Processes
    {
        get
        {
            lock (_gate)
            {
                return
                [
                    .. _processes
                        .OrderBy(process => process.Status.State == ProcessState.Ended)
                        .ThenByDescending(process => process.Started),
                ];
            }
        }
    }

    /// <summary>Raised on any thread after the list, a process in it or its output has changed, which can be many
    /// times a second. Handlers must return quickly and not throw, because the output waits for them.</summary>
    public event Action? Changed;

    /// <summary>The process with this name, in upper or lower case, also if it has ended.</summary>
    internal BackgroundProcess? Find(string name)
    {
        lock (_gate) return _processes.Find(process => process.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The status of the process with this id, also if another one has taken its name since. Null if
    /// there was none, for example because it was started before the app was closed.</summary>
    internal ProcessStatus? GetStatus(Guid id)
    {
        lock (_gate) return _processes.Find(process => process.Id == id)?.Status ?? _replaced.GetValueOrDefault(id);
    }

    /// <summary>What <see cref="StartAsync"/> would return without starting anything: an error, or the process
    /// that is already running. Null if it would start one.</summary>
    internal ProcessStart? Check(string name, string command, string workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(name)) return Refuse("The name is empty.");
        if (name.Length > MaxNameLength) return Refuse($"The name is longer than {MaxNameLength} characters.");
        if (name.Any(char.IsControl)) return Refuse("The name has a line break or another control character in it.");

        lock (_gate)
        {
            if (_isClosed) return Refuse("Raccacodey is closing.");
        }

        if (Find(name) is not { Status.State: ProcessState.Running } process) return null;
        if (process.Command == command && process.WorkingDirectory.Equals(workingDirectory, WriteRules.PathComparison))
            return new ProcessStart(process, WasRunning: true);
        return Refuse(
            $"The name \"{process.Name}\" is in use. It runs this command in "
            + $"{ToolPaths.ToForwardSlashes(process.WorkingDirectory)}: {process.ShortCommand}\n"
            + "Choose another name, or stop that process first.");
    }

    /// <summary>Starts a command, unless it is already running under this name. If the process that had the name
    /// has ended, the new one takes its place in the list, and what is left of it is stopped.</summary>
    /// <param name="workingDirectory">An absolute path, without a separator at its end.</param>
    /// <param name="cancellationToken">Only counts until the command is started.</param>
    internal async Task<ProcessStart> StartAsync(
        string name, string command, string workingDirectory, Shell shell, CancellationToken cancellationToken)
    {
        BackgroundProcess process;
        await _starting.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Check(name, command, workingDirectory) is { } known) return known;

            // Before the start, because the new one may need its port or its files.
            var old = Find(name);
            if (old is not null) await old.StopAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            process = BackgroundProcess.Start(name, command, workingDirectory, shell, _paths, RaiseChanged);
            lock (_gate)
            {
                if (old is not null)
                {
                    _processes.Remove(old);
                    _replaced[old.Id] = old.Status;
                }
                _processes.Add(process);
            }
        }
        catch (Win32Exception ex)
        {
            return Refuse(DescribeFailure(ex));
        }
        finally
        {
            _starting.Release();
        }
        RaiseChanged();
        return new ProcessStart(process);
    }

    /// <summary>Ends a process and everything it has started. Returns false if it had already ended.</summary>
    // On another thread, because looking for what to end can take a moment.
    public Task<bool> StopAsync(BackgroundProcess process) => Task.Run(process.StopAsync);

    /// <summary>Stops a process if it is running, and starts its command again in the same directory and shell.
    /// Returns why it couldn't be started, or null. It stays in the list in both cases.</summary>
    public Task<string?> RestartAsync(BackgroundProcess process) => Task.Run(async () =>
    {
        await _starting.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (_isClosed) return "Raccacodey is closing.";
                if (!_processes.Contains(process)) return $"Another process has taken the name \"{process.Name}\".";
            }
            await process.RestartAsync().ConfigureAwait(false);
            return null;
        }
        catch (Win32Exception ex)
        {
            return DescribeFailure(ex);
        }
        finally
        {
            _starting.Release();
        }
    });

    /// <summary>Stops every process, and waits until they are gone, but only for some seconds. None can be
    /// started any more. For when the app closes.</summary>
    public async Task StopAllAsync()
    {
        lock (_gate) _isClosed = true;

        // One that is just being started is in the list after this.
        await _starting.WaitAsync().ConfigureAwait(false);
        _starting.Release();

        await Task.WhenAll(Processes.Select(StopAsync)).ConfigureAwait(false);
    }

    private static ProcessStart Refuse(string error) => new(null, Error: error);

    // Also when the command is too long, or the directory is gone.
    private static string DescribeFailure(Win32Exception ex) => $"The command couldn't be started: {ex.Message}";

    private void RaiseChanged() => Changed?.Invoke();

    /// <summary>Removes what the processes of the last run of the app wrote. A file that can't be deleted, because
    /// something has it open, is left.</summary>
    private void DeleteOldOutput()
    {
        try
        {
            foreach (var file in Directory.GetFiles(_paths.ProcessesFolder)) TryDelete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Usually there is no folder yet.
        }

        static void TryDelete(string file)
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
