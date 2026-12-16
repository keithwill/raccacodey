namespace Raccacodey.Agent.Sessions;

/// <summary>One group of chats in the sidebar, by working folder.</summary>
/// <param name="Folder">The group's folder, or null for the chats that use their scratch folder.</param>
/// <param name="Chats">The group's chats, newest first.</param>
public sealed record ChatFolderGroup(string? Folder, IReadOnlyList<ChatListItem> Chats);