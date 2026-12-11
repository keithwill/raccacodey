namespace Raccacodey.Agent.Processes;

/// <summary>The background processes, for the tools of one chat. A tool also says here what it tells the model, so
/// that the chat knows when the model needs a note.</summary>
/// <param name="Manager">The processes of all chats.</param>
/// <param name="Follow">Has to be called for a process that the model is given, before waiting for anything. Once it
/// isn't running any more, the next message to the model says so.</param>
/// <param name="Unfollow">Has to be called when the result says that a process isn't running, so that no message
/// says it again. Does nothing if the model wasn't given one with this name.</param>
public sealed record ProcessAccess(
    ProcessManager Manager,
    Action<BackgroundProcess> Follow,
    Action<BackgroundProcess> Unfollow);
