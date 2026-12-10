using System.Diagnostics;

namespace Raccacodey.Agent.Tests.Storage;

/// <summary>A link to a folder, which doesn't have to exist. Disposing it removes only the link. Do that
/// before deleting the folder that holds it, because that can fail when the target is gone.</summary>
internal sealed class FolderLink : IDisposable
{
    public FolderLink(string path, string target)
    {
        Path = path;

        if (OperatingSystem.IsWindows())
        {
            // A symbolic link needs extra rights on Windows. A junction doesn't.
            var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"")
            {
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            };
            using var process = Process.Start(start)!;
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
        }
        else
        {
            Directory.CreateSymbolicLink(path, target);
        }

        Assert.That(new DirectoryInfo(path).LinkTarget, Is.Not.Null, "The link wasn't created.");
    }

    public string Path { get; }

    public void Dispose()
    {
        if (Directory.Exists(Path)) Directory.Delete(Path, recursive: false);
    }
}
