namespace Raccacodey.Agent.Tests.Storage;

/// <summary>A new, empty folder for one test, removed when disposed.</summary>
internal sealed class TemporaryFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("raccacodey-test-").FullName;

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
