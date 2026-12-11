using System.ComponentModel;
using System.Diagnostics;
using System.Text;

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
    /// shell and what it started are killed. A process whose parent has already ended isn't
    /// found, and goes on.</summary>
    /// <param name="scratchFolder">Where long output is saved.</param>
    public static async Task<CommandResult> RunAsync(
        Shell shell,
        string command,
        string workingDirectory,
        string scratchFolder,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var process = new Process { StartInfo = CreateStartInfo(shell, command, workingDirectory) };
        try
        {
            process.Start();
        }
        catch
        {
            process.Dispose();
            throw;
        }
        process.StandardInput.Close();

        var capture = new Capture(scratchFolder);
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
                    Kill(process);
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

    private static ProcessStartInfo CreateStartInfo(Shell shell, string command, string workingDirectory)
    {
        var start = new ProcessStartInfo(shell.Path)
        {
            WorkingDirectory = workingDirectory,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["NO_COLOR"] = "1";

        string[] arguments = shell.IsPowerShell
            ? ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", WrapForPowerShell(command)]
            : ["-c", command];
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    /// <summary>Without these lines, PowerShell garbles text that isn't ASCII and turns every failing exit
    /// code into 1. The blank line is for a command that ends with a comment or a backtick. The semicolon
    /// is for one that ends with <c>&amp;&amp;</c> or <c>|</c>: that is then an error in the command,
    /// and nothing runs. Otherwise PowerShell would look for a program named "if".</summary>
    internal static string WrapForPowerShell(string command) =>
        $$"""
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        {{command}}

        ;if (-not $?) { if ($LASTEXITCODE) { exit $LASTEXITCODE }; exit 1 }
        """;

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

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            // It has just ended, or a part of it can't be killed.
        }
    }

    /// <summary>Puts both streams into one output as they arrive. After <see cref="Complete"/> the
    /// streams are still read, so that a process left behind isn't held up, but nothing is kept.</summary>
    private sealed class Capture(string scratchFolder)
    {
        // Guards everything below it.
        private readonly Lock _gate = new();
        private readonly CommandOutput _output = new(scratchFolder);
        private readonly List<TerminalText> _streams = [];
        private string? _result;

        public async Task ReadAsync(Stream stream)
        {
            var text = new TerminalText(_output);
            lock (_gate) _streams.Add(text);

            // Not a StreamReader, which can wait for more before it returns what has arrived.
            var decoder = Encoding.UTF8.GetDecoder();
            var bytes = new byte[4096];
            var characters = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
            try
            {
                await using (stream.ConfigureAwait(false))
                {
                    int count;
                    do
                    {
                        count = await stream.ReadAsync(bytes).ConfigureAwait(false);
                        var length = decoder.GetChars(bytes, 0, count, characters, 0, flush: count == 0);
                        lock (_gate)
                        {
                            if (_result is null) text.Append(characters.AsSpan(0, length));
                        }
                    }
                    while (count > 0);
                }
            }
            catch (IOException)
            {
                // The other end broke off. What has arrived still counts.
            }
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
