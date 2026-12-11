using Raccacodey.Agent.Commands;

namespace Raccacodey.Agent.IntegrationTests.Tools;

/// <summary>Records what it is asked, and allows everything unless there is a <see cref="Refusal"/>.</summary>
internal sealed class TestApprover : ICommandApprover
{
    public string? Refusal { get; set; }

    public List<(string Tool, string Command, string Directory, string Suggestions)> Asked { get; } = [];

    public Task<string?> ApproveAsync(
        string toolName, string command, string workingDirectory, IReadOnlyList<string> suggestions,
        CancellationToken cancellationToken)
    {
        Asked.Add((toolName, command, workingDirectory, string.Join(", ", suggestions)));
        return Task.FromResult(Refusal);
    }
}
