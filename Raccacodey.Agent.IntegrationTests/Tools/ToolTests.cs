using System.Text.Json;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.Tests.Tools;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.IntegrationTests.Tools;

/// <summary>For tests that run a tool in a temporary working folder. The folder is inside another
/// temporary one, so that there is somewhere outside it to put files.</summary>
public abstract class ToolTests
{
    private TemporaryFolder _outer = null!;

    private protected string OuterFolder => _outer.Path;

    private protected string WorkingFolder { get; private set; } = null!;

    /// <summary>What the tools change files with.</summary>
    private protected virtual IFileChanger Files { get; } = new NoFileChanger();

    [SetUp]
    public void CreateFolders()
    {
        _outer = new TemporaryFolder();
        WorkingFolder = Path.Combine(_outer.Path, "work");
        Directory.CreateDirectory(WorkingFolder);
    }

    [TearDown]
    public void DeleteFolders() => _outer.Dispose();

    /// <summary>Writes a file in the working folder, or in the outer one with <c>../</c>.</summary>
    private protected string WriteFile(string relativePath, string content = "") =>
        _outer.WriteFile("work/" + relativePath, content);

    private protected Task<ToolResult> RunAsync(
        ITool tool, object arguments, CancellationToken cancellationToken = default) =>
        tool.ExecuteAsync(
            JsonSerializer.SerializeToElement(arguments), CreateContext(), cancellationToken);

    private protected virtual ToolContext CreateContext() => TestToolContext.Create(WorkingFolder, Files);

    private protected static string Slashes(string path) => path.Replace(Path.DirectorySeparatorChar, '/');

    private protected static string[] Lines(ToolResult result) =>
        result.Content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
