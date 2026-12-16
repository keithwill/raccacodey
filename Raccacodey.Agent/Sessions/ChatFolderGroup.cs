using Raccacodey.Agent.Files;

namespace Raccacodey.Agent.Sessions;

/// <summary>One group of chats in the sidebar, by working folder.</summary>
/// <param name="Folder">The group's folder, or null for the chats that use their scratch folder.</param>
/// <param name="Chats">The group's chats, newest first.</param>
public sealed record ChatFolderGroup(string? Folder, IReadOnlyList<ChatListItem> Chats)
{
    /// <summary>Groups chats by working folder, newest group first. Chats with no working folder are in one group of
    /// their own, which takes part in the ordering like the others. Folders are compared like the chat's folders, so
    /// two spellings of one folder are one group, with the spelling of whichever chat came first.</summary>
    internal static IReadOnlyList<ChatFolderGroup> Group(IEnumerable<ChatListItem> chats) =>
    [
        .. chats
            .GroupBy(item => item.Folder, new PathComparer(StringComparer.FromComparison(WriteRules.PathComparison)))
            .Select(group => new ChatFolderGroup(group.Key, [.. NewestFirst(group)]))
            .OrderByDescending(group => group.Chats[0].Updated),
    ];

    /// <summary>The newest first, and those of the same time by id, so that the order stays the same.</summary>
    internal static IEnumerable<ChatListItem> NewestFirst(IEnumerable<ChatListItem> chats) =>
        chats.OrderByDescending(item => item.Updated).ThenBy(item => item.Id);

    private sealed class PathComparer(StringComparer inner) : IEqualityComparer<string?>
    {
        public bool Equals(string? x, string? y) => x is null ? y is null : inner.Equals(x, y);

        public int GetHashCode(string? obj) => obj is null ? 0 : inner.GetHashCode(obj);
    }
}
