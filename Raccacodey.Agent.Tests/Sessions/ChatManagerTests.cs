using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Chat;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Tests.Sessions;

/// <summary>The grouping of the sidebar, which only reads the list of saved chats, so the manager is
/// given a store on a data folder that is never created or touched.</summary>
public class ChatManagerTests
{
    [Test]
    public void WithNoChatsThereAreNoGroups()
    {
        var manager = ChatManagerWith([]);

        Assert.Multiple(() =>
        {
            Assert.That(manager.Chats, Is.Empty);
            Assert.That(manager.ChatsByFolder, Is.Empty);
        });
    }

    [Test]
    public void OneChatsFolderIsOneGroup()
    {
        var (manager, firstId, _) = ChatManagerWithFolders(("one", "C:\\work"));

        Assert.Multiple(() =>
        {
            Assert.That(manager.ChatsByFolder, Has.Count.EqualTo(1));
            Assert.That(manager.ChatsByFolder.Single().Folder, Is.EqualTo("C:\\work"));
            Assert.That(manager.ChatsByFolder.Single().Chats.Select(item => item.Id), Is.EqualTo(new[] { firstId }));
        });
    }

    [Test]
    public void GroupsAreOrderedByTheirNewestChat()
    {
        // The scratch chat is the second newest, so its group is in the middle too.
        var manager = ChatManagerWithSessions(
            ("older", "C:\\first", new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            ("newest", "C:\\second", new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero)),
            ("middle", null, new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero)),
            ("oldest", "C:\\first", new DateTimeOffset(2024, 1, 2, 0, 0, 0, TimeSpan.Zero)));

        Assert.That(manager.ChatsByFolder.Select(group => group.Folder),
            Is.EqualTo(new string?[] { "C:\\second", null, "C:\\first" }));
    }

    [Test]
    public void ChatWithNoFolderIsInTheScratchGroup()
    {
        var (manager, _, _) = ChatManagerWithFolders(("scratch", null), ("folder", "C:\\work"), ("also", null));

        var group = manager.ChatsByFolder.Single(group => group.Folder is null);

        Assert.Multiple(() =>
        {
            Assert.That(manager.ChatsByFolder, Has.Count.EqualTo(2));
            Assert.That(group.Folder, Is.Null);
            Assert.That(group.Chats, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public void WithinAGroupTheNewestIsFirst()
    {
        var manager = ChatManagerWithSessions(
            ("older", "C:\\work", new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            ("newest", "C:\\work", new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero)),
            ("middle", "C:\\work", new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero)));

        Assert.That(manager.ChatsByFolder.Single().Chats.Select(item => item.Title),
            Is.EqualTo(new[] { "newest", "middle", "older" }));
    }

    [Test]
    public void FoldersThatOnlyDifferInCaseAreOneGroup()
    {
        var (manager, firstId, _) = ChatManagerWithFolders(("one", "C:\\Work"), ("other", "c:\\work"));
        if (WriteRules.PathComparison != StringComparison.OrdinalIgnoreCase)
            Assert.Ignore("Paths are compared with case here.");

        var group = manager.ChatsByFolder.Single();

        Assert.Multiple(() =>
        {
            // The group keeps the spelling of whichever chat was read first.
            Assert.That(manager.ChatsByFolder, Has.Count.EqualTo(1));
            Assert.That(group.Folder, Is.EqualTo("C:\\Work"));
            Assert.That(group.Chats, Has.Count.EqualTo(2));
        });
    }

    /// <summary>A manager over saved sessions of the given titles and folders, each with its own id
    /// and no time yet. Returns the manager, the id of the first chat and how paths are
    /// compared.</summary>
    private static (ChatManager Manager, Guid FirstId, StringComparison Comparison) ChatManagerWithFolders(
        params (string Title, string? Folder)[] chats)
    {
        var sessions = chats
            .Select((chat, index) => new SavedSession(
                ChatStore.SchemaVersion, GuidOf(index), chat.Title,
                Created: default, Updated: default, Folder: chat.Folder))
            .ToArray();
        return (ChatManagerWith(sessions), sessions[0].Id, WriteRules.PathComparison);
    }

    [Test]
    public void NewChatsFolderIsItsWorkingFolder()
    {
        var manager = ChatManagerWith([]);

        var chat = manager.Create("C:\\Work\\");
        if (!OperatingSystem.IsWindows()) Assert.Ignore("The folder's path is resolved as Windows spells it.");

        Assert.Multiple(() =>
        {
            Assert.That(chat.Folder, Is.EqualTo("C:\\Work"));
            // Until the first message, it isn't on the list or on disk.
            Assert.That(manager.Chats, Is.Empty);
        });
    }

    [Test]
    public void NewChatWithoutFolderWorksInScratch()
    {
        var chat = ChatManagerWith([]).Create();

        Assert.That(chat.Folder, Is.Null);
    }

    /// <summary>As above, with the given times, oldest first, so a test can tell the order
    /// apart.</summary>
    private static ChatManager ChatManagerWithSessions(
        params (string Title, string? Folder, DateTimeOffset Updated)[] chats) =>
        ChatManagerWith(
        [
            .. chats.Select((chat, index) => new SavedSession(
                ChatStore.SchemaVersion, GuidOf(index), chat.Title,
                Created: chat.Updated, Updated: chat.Updated, Folder: chat.Folder)),
        ]);

    private static ChatManager ChatManagerWith(SavedSession[] sessions)
    {
        var store = new StoreStub { Sessions = sessions };
        return new ChatManager(new ChatDependencies(
            store,
            new ToolSet([new StubTool("read_file")]),
            new ShellResolver(),
            // Never starts anything, and its constructor only looks for output files in its data folder.
            new ProcessManager(new AppPaths(Path.Combine(Path.GetTempPath(), "raccacodey-unit-tests", Guid.NewGuid().ToString()))),
            () => new AppSettings(Server: new ServerSettings("http://localhost/v1")),
            _ => throw new NotSupportedException(),
            _ => throw new NotSupportedException(),
            _ => throw new NotSupportedException(),
            _ => throw new NotSupportedException()));
    }

    /// <summary>An id that differs from the others only in its last byte, so the order of the chats
    /// that share a time can be told apart.</summary>
    private static Guid GuidOf(int index) => new(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)index);

    /// <summary>A <see cref="ChatStore"/> that reads its sessions from memory, without a data
    /// folder.</summary>
    private sealed class StoreStub : ChatStore
    {
        public StoreStub()
            : base(new AppPaths(Path.Combine(Path.GetTempPath(), "raccacodey-unit-tests"))) { }

        public IReadOnlyList<SavedSession> Sessions { get; init; } = [];

        internal override IReadOnlyList<SavedSession> ReadSessions() => Sessions;
    }
}