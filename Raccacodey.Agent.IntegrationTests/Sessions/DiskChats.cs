using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Sessions;

namespace Raccacodey.Agent.IntegrationTests.Sessions;

/// <summary>Makes <see cref="TestChats"/> on a temporary data folder, with the real store, shells, processes and
/// instructions.</summary>
internal static class DiskChats
{
    public static TestChats Create()
    {
        var folder = new TemporaryFolder();
        var paths = new AppPaths(folder.Path);
        return new TestChats(
            paths,
            new ChatStore(paths),
            new ShellResolver(),
            processPaths => new ProcessManager(processPaths),
            SystemPrompt.ReadInstructions,
            folder);
    }
}
