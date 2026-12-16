using Raccacodey.Agent.Files;
using Raccacodey.Agent.Sessions;

namespace Raccacodey.Agent.Tests.Sessions;

/// <summary>The grouping of the sidebar's chats.</summary>
public class ChatFolderGroupTests
{
    private static readonly DateTimeOffset January = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Test]
    public void WithNoChatsThereAreNoGroups()
    {
        Assert.That(ChatFolderGroup.Group([]), Is.Empty);
    }

    [Test]
    public void OneChatsFolderIsOneGroup()
    {
        var chat = Chat(0, "one", "C:\\work");

        var groups = ChatFolderGroup.Group([chat]);

        Assert.Multiple(() =>
        {
            Assert.That(groups, Has.Count.EqualTo(1));
            Assert.That(groups.Single().Folder, Is.EqualTo("C:\\work"));
            Assert.That(groups.Single().Chats, Is.EqualTo(new[] { chat }));
        });
    }

    [Test]
    public void GroupsAreOrderedByTheirNewestChat()
    {
        // The scratch chat is the second newest, so its group is in the middle too.
        var groups = ChatFolderGroup.Group(
        [
            Chat(0, "older", "C:\\first", January),
            Chat(1, "newest", "C:\\second", January.AddMonths(2)),
            Chat(2, "middle", null, January.AddMonths(1)),
            Chat(3, "oldest", "C:\\first", January.AddDays(1)),
        ]);

        Assert.That(groups.Select(group => group.Folder), Is.EqualTo(new string?[] { "C:\\second", null, "C:\\first" }));
    }

    [Test]
    public void ChatWithNoFolderIsInTheScratchGroup()
    {
        var groups = ChatFolderGroup.Group([Chat(0, "scratch", null), Chat(1, "folder", "C:\\work"), Chat(2, "also", null)]);

        var group = groups.Single(group => group.Folder is null);

        Assert.Multiple(() =>
        {
            Assert.That(groups, Has.Count.EqualTo(2));
            Assert.That(group.Chats, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public void WithinAGroupTheNewestIsFirst()
    {
        var groups = ChatFolderGroup.Group(
        [
            Chat(0, "older", "C:\\work", January),
            Chat(1, "newest", "C:\\work", January.AddMonths(2)),
            Chat(2, "middle", "C:\\work", January.AddMonths(1)),
        ]);

        Assert.That(groups.Single().Chats.Select(item => item.Title), Is.EqualTo(new[] { "newest", "middle", "older" }));
    }

    [Test]
    public void ChatsOfTheSameTimeAreOrderedById()
    {
        var chats = ChatFolderGroup.NewestFirst([Chat(2, "c", null), Chat(0, "a", null), Chat(1, "b", null)]);

        Assert.That(chats.Select(item => item.Title), Is.EqualTo(new[] { "a", "b", "c" }));
    }

    [Test]
    public void FoldersThatOnlyDifferInCaseAreOneGroup()
    {
        if (WriteRules.PathComparison != StringComparison.OrdinalIgnoreCase)
            Assert.Ignore("Paths are compared with case here.");

        var group = ChatFolderGroup.Group([Chat(0, "one", "C:\\Work"), Chat(1, "other", "c:\\work")]).Single();

        Assert.Multiple(() =>
        {
            // The group keeps the spelling of whichever chat came first.
            Assert.That(group.Folder, Is.EqualTo("C:\\Work"));
            Assert.That(group.Chats, Has.Count.EqualTo(2));
        });
    }

    /// <summary>A chat whose id differs from the others only in its last byte, so the order of the chats that share
    /// a time can be told apart.</summary>
    private static ChatListItem Chat(int index, string title, string? folder, DateTimeOffset updated = default) =>
        new(new Guid(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)index), title, updated, folder, IsRunning: false,
            IsWaiting: false);
}
