namespace Raccacodey.Agent.IntegrationTests.Storage;

/// <summary>A new, empty folder for one test, removed when disposed.</summary>
internal sealed class TemporaryFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("raccacodey-test-").FullName;

    /// <summary>Writes a file, creating its folder if needed, and returns its path.</summary>
    public string WriteFile(string relativePath, string content)
    {
        var path = System.IO.Path.GetFullPath(relativePath, Path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
