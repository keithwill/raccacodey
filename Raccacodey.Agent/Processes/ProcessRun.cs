using System.ComponentModel;
using System.Diagnostics;
using Raccacodey.Agent.Commands;

namespace Raccacodey.Agent.Processes;

/// <summary>
/// One start of a background process: the shell, everything it starts, and their output. It watches them
/// until nothing is left. Can be used from any thread, but only one at a time can stop it.
/// </summary>
internal sealed class ProcessRun
{
    /// <summary>How long what the shell started can take to end with it, before it counts as left
    /// running.</summary>
    private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(500);

    /// <summary>How often to check whether what was left running has ended.</summary>
    private static readonly TimeSpan LeftRunningInterval = TimeSpan.FromSeconds(1);

    /// <summary>How long stopping waits until nothing is left.</summary>
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    /// <summary>How long to wait for the rest of the output once nothing is left.</summary>
    private static readonly TimeSpan OutputTimeout = TimeSpan.FromSeconds(2);

    private readonly Process _process;
    private readonly ProcessGroup _group;
    private readonly ProcessOutput _output;
    private readonly Action _reportChange;
    private readonly Task _reading;
    private readonly Task _watching;

    // Ends the watching when the process is stopped.
    private readonly CancellationTokenSource _stopping = new();

    // Whoever sets it first, the watching or Stop, decides how the process has ended.
    private int _isEnding;
    private volatile ProcessStatus _status = new(ProcessState.Running);
    private readonly TaskCompletionSource _shellEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private ProcessRun(Process process, ProcessGroup group, ProcessOutput output, Action reportChange)
    {
        _process = process;
        _group = group;
        _output = output;
        _reportChange = reportChange;
        _output.Changed += reportChange;
        _reading = Task.WhenAll(
            ShellProcess.ReadAsync(process.StandardOutput.BaseStream, output.AddStream()),
            ShellProcess.ReadAsync(process.StandardError.BaseStream, output.AddStream()));
        _watching = WatchAsync();
    }

    public DateTimeOffset Started { get; } = DateTimeOffset.UtcNow;

    public ProcessStatus Status => _status;

    /// <summary>Ends once the status isn't <see cref="ProcessState.Running"/> any more.</summary>
    public Task ShellEnded => _shellEnded.Task;

    /// <summary>Throws <see cref="Win32Exception"/> if the shell can't be started.</summary>
    /// <param name="output">A new one, which nothing else writes to.</param>
    /// <param name="reportChange">Is called on any thread when there is more output or another
    /// status.</param>
    public static ProcessRun Start(
        Shell shell, string command, string workingDirectory, ProcessOutput output, Action reportChange)
    {
        var process = ShellProcess.Start(shell, command, workingDirectory);
        var group = ProcessGroup.Attach(process, endsWithApp: true);
        ShellProcess.SendInput(process, shell, command, staysOpen: true);
        return new ProcessRun(process, group, output, reportChange);
    }

    public OutputSnapshot ReadOutput(int maxLength) => _output.Read(maxLength);

    /// <summary>Ends everything that is left, and waits until it is gone, but not for long. Returns false if
    /// nothing was left, because the process has ended by itself.</summary>
    public async Task<bool> StopAsync()
    {
        if (Interlocked.Exchange(ref _isEnding, 1) != 0)
        {
            await _watching.ConfigureAwait(false);
            return false;
        }

        await _stopping.CancelAsync().ConfigureAwait(false);
        await _watching.ConfigureAwait(false);

        _group.Kill();
        var isEmpty = await WaitUntilEmptyAsync(StopTimeout, CancellationToken.None).ConfigureAwait(false);
        await EndAsync(new ProcessStatus(ProcessState.Ended, WasStopped: true), waitsForOutput: isEmpty)
            .ConfigureAwait(false);
        return true;
    }

    private bool IsEmpty => _process.HasExited && !(_group.HasRunning ?? !_reading.IsCompleted);

    private async Task WatchAsync()
    {
        int exitCode;
        try
        {
            await _process.WaitForExitAsync(_stopping.Token).ConfigureAwait(false);
            exitCode = _process.ExitCode;

            if (!await WaitUntilEmptyAsync(SettleTime, _stopping.Token).ConfigureAwait(false))
            {
                SetStatus(new ProcessStatus(ProcessState.LeftRunning, exitCode));
                while (!IsEmpty) await Task.Delay(LeftRunningInterval, _stopping.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (Interlocked.Exchange(ref _isEnding, 1) != 0) return;
        await EndAsync(new ProcessStatus(ProcessState.Ended, exitCode), waitsForOutput: true).ConfigureAwait(false);
    }

    /// <summary>Returns false if something is still left after that time.</summary>
    private async Task<bool> WaitUntilEmptyAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        while (!IsEmpty)
        {
            if (Stopwatch.GetElapsedTime(start) > timeout) return false;
            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }
        return true;
    }

    private async Task EndAsync(ProcessStatus status, bool waitsForOutput)
    {
        if (waitsForOutput) await Task.WhenAny(_reading, Task.Delay(OutputTimeout)).ConfigureAwait(false);
        _output.Complete();
        _group.Dispose();
        // Not before, because something that isn't in the group would fail when it writes to a closed stream.
        _ = _reading.ContinueWith(_ => _process.Dispose(), TaskScheduler.Default);
        SetStatus(status);
    }

    private void SetStatus(ProcessStatus status)
    {
        _status = status;
        _shellEnded.TrySetResult();
        _reportChange();
    }
}
