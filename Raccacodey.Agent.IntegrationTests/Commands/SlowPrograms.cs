using System.Diagnostics;

namespace Raccacodey.Agent.IntegrationTests.Commands;

/// <summary>Programs that run for a minute and are found by a number in their command line, so that
/// nothing else on the PC is mistaken for them. Those that still run are ended when this is disposed. Only for
/// Windows.</summary>
internal sealed class SlowPrograms(bool isPowerShell) : IDisposable
{
    private readonly string _number = Random.Shared.Next(100_000_000, 1_000_000_000).ToString();

    /// <summary>One program of the shell, without output.</summary>
    public string Wait => isPowerShell ? $"{Ping} > $null" : $"sleep 60.{_number}";

    /// <summary>Starts one whose parent ends at once, and goes on.</summary>
    public string LeaveBehind => isPowerShell ? $"cmd /c 'start /b {Ping} > nul'" : $"(sleep 60.{_number} &)";

    /// <summary>A program with a window, which stays open. PowerShell doesn't wait for it.</summary>
    public string Window => $"winver {_number}";

    private string Ping => $"ping -n 61 -w {_number} 127.0.0.1";

    /// <summary>The ids of those that are running, without the shells that have the number in their command.</summary>
    public int[] FindRunning()
    {
        var start = new ProcessStartInfo("powershell.exe") { RedirectStandardOutput = true, CreateNoWindow = true };
        string[] arguments =
        [
            "-NoProfile", "-NonInteractive", "-Command",
            $"(Get-CimInstance Win32_Process -Filter \"(Name='ping.exe' OR Name='sleep.exe' OR Name='winver.exe') AND CommandLine LIKE '%{_number}%'\").ProcessId",
        ];
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, "Looking for the programs");
        return [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(int.Parse)];
    }

    /// <summary>Waits until so many are running.</summary>
    public void WaitForRunning(int count) =>
        Assert.That(() => FindRunning(), Has.Length.EqualTo(count).After(20_000, 100));

    public void Dispose() => EndAll();

    public void EndAll()
    {
        foreach (var id in FindRunning())
        {
            try
            {
                using var process = Process.GetProcessById(id);
                process.Kill();
                // The folder it runs in can't be removed before.
                process.WaitForExit();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // It has just ended.
            }
        }
    }
}
