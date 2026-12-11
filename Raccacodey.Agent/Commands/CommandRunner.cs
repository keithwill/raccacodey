using System.ComponentModel;

namespace Raccacodey.Agent.Commands;

/// <param name="ExitCode">Null if the command timed out.</param>
/// <param name="Output">What it wrote to both streams, shortened if it is long.</param>
/// <param name="IsStillWriting">Something the command started is still running and holds its output
/// open, so there can be more output than this.</param>
internal sealed record CommandResult(int? ExitCode, string Output, bool IsStillWriting)
{
    public bool TimedOut => ExitCode is null;
}

/// <summary>Runs a command in a shell, without a window and without input.</summary>
internal static class CommandRunner
{
    /// <summary>How long to wait for the rest of the output once the shell has ended.</summary>
    private static readonly TimeSpan OutputTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Throws <see cref="Win32Exception"/> if the shell can't be started, and
    /// <see cref="OperationCanceledException"/> if it was stopped. On a timeout or when stopped, the
    /// shell and everything it started are killed, except that a process whose parent has already ended is
    /// only found on Windows. What a command leaves behind when it ends normally goes on.</summary>
    /// <param name="scratchFolder">Where long output is saved.</param>
    /// <param name="reportOutput">Gets the output while the command runs, line by line. It is called by one
    /// thread at a time, and not any more once this has ended.</param>
    public static async Task<CommandResult> RunAsync(
        Shell shell,
        string command,
        string workingDirectory,
        string scratchFolder,
        TimeSpan timeout,
        Action<string> reportOutput,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var process = ShellProcess.Start(shell, command, workingDirectory);
        using var group = ProcessGroup.Attach(process, endsWithApp: false);
        ShellProcess.SendInput(process, shell, command, staysOpen: false);

        var capture = new Capture(scratchFolder, reportOutput);
        var reading = Task.WhenAll(
            capture.ReadAsync(process.StandardOutput.BaseStream),
            capture.ReadAsync(process.StandardError.BaseStream));

        try
        {
            int? exitCode = null;
            using (var ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                ending.CancelAfter(timeout);
                try
                {
                    await process.WaitForExitAsync(ending.Token).ConfigureAwait(false);
                    exitCode = process.ExitCode;
                    await WaitForOutputAsync(reading, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    group.Kill();
                    await WaitForOutputAsync(reading, CancellationToken.None).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }

            var isStillWriting = !reading.IsCompleted;
            return new CommandResult(exitCode, capture.Complete(), isStillWriting);
        }
        finally
        {
            capture.Complete();
            // Not before, because a process left behind would fail when it writes to a closed stream.
            _ = reading.ContinueWith(_ => process.Dispose(), TaskScheduler.Default);
        }
    }

    /// <summary>Waits until nothing holds the output open any more, but not for long.</summary>
    private static async Task WaitForOutputAsync(Task reading, CancellationToken cancellationToken)
    {
        try
        {
            await reading.WaitAsync(OutputTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
    }

    /// <summary>Puts both streams into one output as they arrive. After <see cref="Complete"/> the
    /// streams are still read, so that a process left behind isn't held up, but nothing is kept.</summary>
    private sealed class Capture(string scratchFolder, Action<string> reportOutput)
    {
        // Guards everything below it.
        private readonly Lock _gate = new();
        private readonly CommandOutput _output = new(scratchFolder, reportOutput);
        private readonly List<TerminalText> _streams = [];
        private string? _result;

        public Task ReadAsync(Stream stream)
        {
            var text = new TerminalText(_output.Append);
            lock (_gate) _streams.Add(text);

            return ShellProcess.ReadAsync(stream, characters =>
            {
                lock (_gate)
                {
                    if (_result is null) text.Append(characters);
                }
            });
        }

        public string Complete()
        {
            lock (_gate)
            {
                if (_result is null)
                {
                    foreach (var stream in _streams) stream.Complete();
                    _result = _output.Complete();
                }
                return _result;
            }
        }
    }
}
