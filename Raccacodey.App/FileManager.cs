using System.ComponentModel;
using System.Diagnostics;

namespace Raccacodey.App;

/// <summary>The system's file manager, such as File Explorer.</summary>
internal static class FileManager
{
    /// <summary>Opens a folder in it. Returns what went wrong, or null.</summary>
    public static string? Open(string folder)
    {
        // File Explorer would open the user's documents instead.
        if (!Directory.Exists(folder)) return $"{folder} doesn't exist any more.";

        try
        {
            using var process = Process.Start(GetCommand(folder));
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            return $"{folder} couldn't be opened. Details: {ex.Message}";
        }
    }

    private static ProcessStartInfo GetCommand(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            // Always in quotes, because Explorer takes a comma outside them for the end of the path.
            // ArgumentList only adds them when there is a space. A path on Windows can't have a quote in it.
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            return new ProcessStartInfo(explorer, $"\"{folder}\"");
        }

        return new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { ArgumentList = { folder } };
    }
}
