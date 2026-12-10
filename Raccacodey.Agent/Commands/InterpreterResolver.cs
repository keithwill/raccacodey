namespace Raccacodey.Agent.Commands;

/// <summary>Finds programs on the PATH.</summary>
/// <param name="path">Used in place of the PATH, for tests.</param>
internal sealed class InterpreterResolver(string? path = null)
{
    private readonly string _path = path ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

    /// <summary>The full path of a program named without its extension, or null if there is none. On
    /// Windows only an <c>.exe</c> counts, because a batch file would read a command's quotes in its own
    /// way.</summary>
    public string? Resolve(string name)
    {
        var fileName = OperatingSystem.IsWindows() ? name + ".exe" : name;
        return _path
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => folder.Trim().Trim('"'))
            .Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, fileName))
            .FirstOrDefault(File.Exists);
    }
}
