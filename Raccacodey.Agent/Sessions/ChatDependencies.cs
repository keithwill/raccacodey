using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Sessions;

/// <summary>What every chat needs from the rest of the app.</summary>
/// <param name="GetServer">The current server settings, or null when there are none yet.</param>
/// <param name="GetContextSize">Returns null when the server doesn't say, and doesn't throw.</param>
internal sealed record ChatDependencies(
    ChatStore Store,
    ToolSet Tools,
    Func<ServerSettings?> GetServer,
    Func<ServerSettings, IChatCompletionClient> CreateClient,
    Func<ServerSettings, Task<int?>> GetContextSize)
{
    /// <summary>Held by the chat that is changing a file, so that no two do at once.</summary>
    public SemaphoreSlim FileGate { get; } = new(1, 1);
}
