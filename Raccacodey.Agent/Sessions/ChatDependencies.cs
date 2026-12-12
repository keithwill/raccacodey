using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Sessions;

/// <summary>What every chat needs from the rest of the app.</summary>
/// <param name="GetSettings">The current settings, which can change at any time.</param>
/// <param name="UpdateSettings">Like <see cref="SettingsStore.Update"/>.</param>
/// <param name="GetContextSize">Returns null when the server doesn't say, and doesn't throw.</param>
/// <param name="GetVision">Whether the server's model takes images. Returns null when the server doesn't say, and
/// doesn't throw.</param>
internal sealed record ChatDependencies(
    ChatStore Store,
    ToolSet Tools,
    ShellResolver Shells,
    ProcessManager Processes,
    Func<AppSettings> GetSettings,
    Action<Func<AppSettings, AppSettings>> UpdateSettings,
    Func<ServerSettings, IChatCompletionClient> CreateClient,
    Func<ServerSettings, Task<int?>> GetContextSize,
    Func<ServerSettings, Task<bool?>> GetVision)
{
    /// <summary>Held by the chat that is changing a file, so that no two do at once.</summary>
    public SemaphoreSlim FileGate { get; } = new(1, 1);
}
