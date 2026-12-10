namespace Raccacodey.Agent.Sessions;

/// <summary>A chat in the sidebar.</summary>
/// <param name="Updated">When its last turn started or ended.</param>
/// <param name="IsWaiting">Whether it is running, but waits for the user to answer a question.</param>
public sealed record ChatListItem(Guid Id, string Title, DateTimeOffset Updated, bool IsRunning, bool IsWaiting);
