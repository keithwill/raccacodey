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

    /// <summary>The longest command, in bytes of UTF-8, that Git Bash gets as an argument. It cuts off longer
    /// arguments without an error, from about 8,180 bytes.</summary>
    private const int MaxGitBashArgument = 8_000;

    /// <summary>Runs a longer command, which comes through standard input and is read up to the end, so the
    /// command itself gets no input. It can see its own text in <c>$REPLY</c>, but its programs can't. This
    /// isn't used for every command, because a timeout or Stop then doesn't reach a program of Git Bash
    /// that comes last, such as <c>sleep</c>.</summary>
    private const string RunCommandFromInput = "read -r -d ''; eval -- \"$REPLY\"";

    /// <summary>Throws <see cref="Win32Exception"/> if the shell can't be started, and
    /// <see cref="OperationCanceledException"/> if it was stopped. On a timeout or when stopped, the
    /// shell and what it started are killed. A process whose parent has already ended isn't
    /// found, and goes on.</summary>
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

        // Not awaited, so that a shell that doesn't read can't hold up the timeout. It ends with the shell.
        _ = SendInputAsync(process.StandardInput.BaseStream, IsSentAsInput(shell, command) ? command : "");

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

        if (shell.Kind == ShellKind.GitBash)
        {
            start.Arguments = "-c -- " + QuoteForGitBash(IsSentAsInput(shell, command) ? RunCommandFromInput : command);
            return start;
        }

        string[] arguments = shell.IsPowerShell
            ? ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", WrapForPowerShell(command)]
            : ["-c", command];
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    private static bool IsSentAsInput(Shell shell, string command) =>
        shell.Kind == ShellKind.GitBash && Encoding.UTF8.GetByteCount(command) > MaxGitBashArgument;

    /// <summary>Git Bash doesn't split its command line like other Windows programs, for which
    /// <see cref="ProcessStartInfo.ArgumentList"/> is made. It turns every <c>\\</c> in quotes into
    /// <c>\</c>, and without quotes around the argument it also takes away single quotes and expands
    /// wildcards. Another command could run than the one that was shown.</summary>
    private static string QuoteForGitBash(string argument) =>
        $"""
        "{argument.Replace(@"\", @"\\").Replace("\"", "\\\"")}"
        """;

    /// <summary>Writes the text and closes the input.</summary>
    private static async Task SendInputAsync(Stream input, string text)
    {
        try
        {
            await using (input.ConfigureAwait(false))
            {
                await input.WriteAsync(Encoding.UTF8.GetBytes(text)).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            // The shell has ended before it read everything.
        }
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
    private sealed class Capture(string scratchFolder, Action<string> reportOutput)
    {
        // Guards everything below it.
        private readonly Lock _gate = new();
        private readonly CommandOutput _output = new(scratchFolder, reportOutput);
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
