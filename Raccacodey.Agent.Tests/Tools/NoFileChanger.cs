using Raccacodey.Agent.Files;

namespace Raccacodey.Agent.Tests.Tools;

/// <summary>For tools that mustn't change any files.</summary>
internal sealed class NoFileChanger : IFileChanger
{
    public Task<FileTargetResult> OpenAsync(string path, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("This tool shouldn't change files.");

    public string? TakeNote() => null;
}
