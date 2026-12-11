using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Raccacodey.Agent.Commands;

/// <summary>Starts a shell with a command, without a window, and reads what it writes.</summary>
internal static class ShellProcess
{
    /// <summary>The longest command, in bytes of UTF-8, that Git Bash gets as an argument. It cuts off longer
    /// arguments without an error, from about 8,180 bytes.</summary>
    private const int MaxGitBashArgument = 8_000;

    /// <summary>Runs a longer command, which comes through standard input and is read up to the end, so the
    /// command itself gets no input. It can see its own text in <c>$REPLY</c>, but its programs can't. This
    /// isn't used for every command, because of that, and because syntax errors then start with
    /// <c>eval:</c>.</summary>
    private const string RunCommandFromInput = "read -r -d ''; eval -- \"$REPLY\"";

    /// <summary>Starts the shell. Throws <see cref="Win32Exception"/> if that fails. Right after it, put the
    /// process in a <see cref="ProcessGroup"/> and call <see cref="SendInput"/>.</summary>
    public static Process Start(Shell shell, string command, string workingDirectory)
    {
        var process = new Process { StartInfo = CreateStartInfo(shell, command, workingDirectory) };
        try
        {
            process.Start();
            return process;
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    /// <summary>Gives the shell the rest of what it needs. A long command in Git Bash only runs from here on,
    /// so the process should be in its group before.</summary>
    /// <param name="staysOpen">Leaves the input open, with nothing in it, because some watchers end when it is
    /// closed. A long command in Git Bash closes it anyway.</param>
    public static void SendInput(Process process, Shell shell, string command, bool staysOpen)
    {
        var isSentAsInput = IsSentAsInput(shell, command);
        if (staysOpen && !isSentAsInput) return;

        // Not awaited, so that a shell that doesn't read can't hold up the caller. It ends with the shell.
        _ = SendInputAsync(process.StandardInput.BaseStream, isSentAsInput ? command : "");
    }

    /// <summary>Passes on what arrives in one of the output streams, at once, until nothing holds it open any
    /// more. Closes the stream at the end.</summary>
    /// <param name="receive">Is called by one thread at a time, but the other stream can have another.</param>
    public static async Task ReadAsync(Stream stream, Action<ReadOnlySpan<char>> receive)
    {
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
                    receive(characters.AsSpan(0, length));
                }
                while (count > 0);
            }
        }
        catch (IOException)
        {
            // The other end broke off. What has arrived still counts.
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
}
