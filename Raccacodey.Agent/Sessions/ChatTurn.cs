using System.Text;
using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Sessions;

/// <summary>
/// One message from the user and everything that came of it, as the chat shows it. It is written by
/// the thread that runs the turn while the UI reads it. The work of a subagent is a turn too, on the card
/// of the call that started it. Its message is the prompt.
/// </summary>
public sealed class ChatTurn
{
    private readonly Lock _gate = new();
    private readonly List<ChatTurnItem> _items = [];
    // Where the items of the current reply start.
    private int _replyStart;

    /// <summary>A turn that is about to run.</summary>
    internal ChatTurn(string userMessage, IReadOnlyList<ChatImage>? images = null)
    {
        UserMessage = userMessage;
        Images = images ?? [];
    }

    public string UserMessage { get; }

    /// <summary>The images the user sent with the message, the same objects that the model's history has. Empty when
    /// there are none. Replaced by a new list, never changed in place, so that the page sees the change.</summary>
    public IReadOnlyList<ChatImage> Images { get; private set; }

    /// <summary>How many images of the message weren't there when the chat was read, and so aren't in
    /// <see cref="Images"/>.</summary>
    public int MissingImages { get; internal init; }

    /// <summary>A snapshot, so that it can be enumerated while the turn runs.</summary>
    public IReadOnlyList<ChatTurnItem> Items
    {
        get { lock (_gate) return [.. _items]; }
    }

    public TurnStatus Status { get; private set; } = TurnStatus.Running;

    /// <summary>What went wrong. Only set when <see cref="Status"/> is
    /// <see cref="TurnStatus.Failed"/>.</summary>
    public string? Error { get; private set; }

    /// <summary>What the turn is waiting for, if it is running.</summary>
    public TurnActivity Activity { get; internal set; } = TurnActivity.ProcessingPrompt;

    /// <summary>Whether this is the turn of a subagent that is paused while the main model answers the user. A tool
    /// that was running goes on.</summary>
    public bool IsPaused { get; internal set; }

    /// <summary>Whether the model is writing a summary of the chat, which is then the last item. Also in a turn that
    /// has ended, when the user has asked for one.</summary>
    public bool IsSummarizing => LastItem is SummaryItem { IsComplete: false };

    /// <summary>Whether the turn can carry on without a new message. A stopped turn can't, because
    /// the history can then end with part of a reply. An undone one can't either.</summary>
    public bool CanContinue => !IsUndone && Status is TurnStatus.RoundTripLimitReached or TurnStatus.Failed;

    /// <summary>The real paths of the files that the turn and its subagents changed, in the order they
    /// first did. Those in the scratch folder aren't included.</summary>
    public IReadOnlyList<string> ChangedFiles =>
        [.. Changes.Select(change => change.Path).Distinct(StringComparer.FromComparison(WriteRules.PathComparison))];

    /// <summary>Whether the files are back as they were before the turn.</summary>
    public bool IsUndone { get; internal set; }

    /// <summary>Whether <see cref="LiveChat.UndoAsync"/> can undo the turn, while the chat isn't
    /// running.</summary>
    public bool CanUndo => !IsUndone && Status != TurnStatus.Running && Changes.Any();

    /// <summary>What the user has allowed until the turn ends.</summary>
    internal TurnAllowance Allowance { get; } = new();

    /// <summary>What the turn and its subagents did to files, oldest first.</summary>
    // Not in the order of the cards, because both can change files while a subagent is paused. Those without a
    // number are from before there were any, and come first in that order.
    internal IEnumerable<FileChange> Changes =>
        Items.OfType<ToolCallItem>().SelectMany(call => call.Changes).OrderBy(change => change.Number);

    /// <summary>The last item. Unlike <see cref="Items"/> this copies nothing, which matters because
    /// it is needed for every token.</summary>
    internal ChatTurnItem? LastItem
    {
        get { lock (_gate) return _items.Count > 0 ? _items[^1] : null; }
    }

    internal void AddItem(ChatTurnItem item)
    {
        lock (_gate) _items.Add(item);
    }

    /// <summary>A request is about to be sent, and what is added from now on is the reply to it.</summary>
    internal void StartReply()
    {
        lock (_gate) _replyStart = _items.Count;
    }

    /// <summary>Removes all text and reasoning since <see cref="StartReply"/>, because the model doesn't have
    /// it.</summary>
    internal void DropReply()
    {
        lock (_gate) _items.RemoveRange(_replyStart, _items.Count - _replyStart);
    }

    /// <summary>The last card with this id that has no result yet. Some servers use the same ids
    /// again in later replies, so there can be earlier cards with it.</summary>
    internal ToolCallItem? FindPendingToolCall(string callId)
    {
        lock (_gate)
        {
            return _items.OfType<ToolCallItem>()
                .LastOrDefault(call => call.CallId == callId && call.State == ToolCallState.Pending);
        }
    }

    /// <summary>Marks all text and reasoning as complete. Some reasoning never gets an event that
    /// says it has ended.</summary>
    internal void CompleteText()
    {
        lock (_gate)
        {
            foreach (var item in _items.OfType<StreamedTextItem>()) item.IsComplete = true;
        }
    }

    /// <summary>The turn has ended by itself.</summary>
    internal void Complete(TurnCompletionReason reason) =>
        End(reason == TurnCompletionReason.RoundTripLimitReached
            ? TurnStatus.RoundTripLimitReached
            : TurnStatus.Completed);

    /// <summary>The user has stopped the turn. What they saw of the reply stays, because the model
    /// gets it too.</summary>
    internal void Stop() => End(TurnStatus.Stopped, ChatSession.StoppedToolResult);

    /// <summary>A reply has failed partway. Its text is removed, because the model doesn't have it and
    /// writes it again when the turn goes on. So is a summary that isn't complete.</summary>
    internal void DropUnfinishedText()
    {
        lock (_gate)
            _items.RemoveAll(item => item is AssistantTextItem { IsComplete: false } or SummaryItem { IsComplete: false });
        CompleteText();
    }

    /// <summary>Removes a summary that isn't complete, because the messages are still those it would have
    /// replaced.</summary>
    internal void DropUnfinishedSummary()
    {
        lock (_gate) _items.RemoveAll(item => item is SummaryItem { IsComplete: false });
    }

    /// <summary>The turn can't go on, unless the user continues it.</summary>
    internal void Fail(string error)
    {
        DropUnfinishedText();
        Error = error;
        End(TurnStatus.Failed, error);
    }

    /// <summary>The message no longer has its images, because the model couldn't take them.</summary>
    internal void RemoveImages() => Images = [];

    /// <summary>The turn runs again, without a new message.</summary>
    internal void Resume()
    {
        Error = null;
        Activity = TurnActivity.ProcessingPrompt;
        Status = TurnStatus.Running;
    }

    private void End(TurnStatus status, string? pendingResult = null)
    {
        DropUnfinishedSummary();
        CompleteText();
        foreach (var call in Items.OfType<ToolCallItem>().Where(call => call.State == ToolCallState.Pending))
            call.Finish(isError: true, pendingResult);
        Activity = TurnActivity.Idle;
        Status = status;
    }
}

public enum TurnStatus
{
    Running,

    /// <summary>The model finished its reply.</summary>
    Completed,

    /// <summary>The model was still calling tools after <see cref="Storage.AppSettings.MaxRoundTrips"/>.</summary>
    RoundTripLimitReached,

    /// <summary>Stopped by the user, or because the app closed.</summary>
    Stopped,

    /// <summary><see cref="ChatTurn.Error"/> says why.</summary>
    Failed,
}

/// <summary>What a running turn is waiting for.</summary>
public enum TurnActivity
{
    /// <summary>Nothing that needs an indicator: text is arriving, or the turn has ended.</summary>
    Idle,

    /// <summary>The model is processing the prompt, and nothing has come back yet.</summary>
    ProcessingPrompt,

    /// <summary>The model is writing tool calls, or they are running.</summary>
    RunningTools,

    /// <summary>A tool can't go on until the user answers <see cref="LiveChat.Question"/>.</summary>
    WaitingForUser,
}

/// <summary>Part of a turn, in the order it happened.</summary>
public abstract class ChatTurnItem;

/// <summary>Text that arrives in pieces.</summary>
public abstract class StreamedTextItem : ChatTurnItem
{
    // A StringBuilder can't be read while it is written to.
    private readonly Lock _gate = new();
    private readonly StringBuilder _buffer = new();

    private protected StreamedTextItem(string text) => _buffer.Append(text);

    public string Text
    {
        get { lock (_gate) return _buffer.ToString(); }
    }

    /// <summary>Whether no more text will come.</summary>
    public bool IsComplete { get; internal set; }

    internal void Append(string text)
    {
        lock (_gate) _buffer.Append(text);
    }
}

/// <summary>Part of the model's reply.</summary>
public sealed class AssistantTextItem(string text = "") : StreamedTextItem(text);

/// <summary>The model's reasoning before a reply, which it doesn't get back.</summary>
public sealed class ReasoningItem(string text = "") : StreamedTextItem(text);

/// <summary>A summary that the model wrote of the older messages, which it has in their place from here on.
/// One that isn't complete is never saved.</summary>
public sealed class SummaryItem(string text = "") : StreamedTextItem(text);

/// <summary>A message that the user sent while the turn was running, which paused its subagent.</summary>
public sealed class UserMessageItem(string text) : ChatTurnItem
{
    public string Text => text;
}

/// <summary>A tool call and, once it has ended, its result.</summary>
public sealed class ToolCallItem(string callId, string toolName, string argumentsJson) : ChatTurnItem
{
    private const int MaxLiveLines = 200;
    // For output with very long lines.
    private const int MaxLiveLength = 40_000;

    // A StringBuilder can't be read while it is written to.
    private readonly Lock _gate = new();
    // Holds up to twice what is shown, so that it isn't cut for every line.
    private readonly StringBuilder _liveOutput = new();

    public string CallId => callId;
    public string ToolName => toolName;

    /// <summary>As the model wrote it, which may not be valid JSON.</summary>
    public string ArgumentsJson => argumentsJson;

    public ToolCallState State { get; private set; }

    /// <summary>What the model got back. Null while the call is pending.</summary>
    public string? Result { get; private set; }

    /// <summary>What the call did to a file. Null if it changed none, or only one in the scratch
    /// folder.</summary>
    public FileChange? Change { get; internal set; }

    /// <summary>The work of the subagent that the call started. Null if it started none.</summary>
    public ChatTurn? Subagent { get; internal set; }

    /// <summary>What the call did to files, with everything its subagent did.</summary>
    internal IEnumerable<FileChange> Changes
    {
        get
        {
            if (Change is { } change) yield return change;
            foreach (var ofSubagent in Subagent?.Changes ?? []) yield return ofSubagent;
        }
    }

    /// <summary>The last 200 lines that the tool has reported while it ran. Empty if it reported nothing.
    /// It isn't saved, because <see cref="Result"/> has what matters once the call has ended.</summary>
    public string LiveOutput
    {
        get
        {
            string text;
            lock (_gate) text = _liveOutput.ToString();

            var start = Math.Max(0, text.Length - MaxLiveLength);
            // Not between the two halves of an emoji.
            if (start > 0 && char.IsLowSurrogate(text[start])) start++;

            return string.Join('\n', text[start..].Split('\n').TakeLast(MaxLiveLines));
        }
    }

    internal void AppendLiveOutput(string text)
    {
        lock (_gate)
        {
            _liveOutput.Append(text);
            if (_liveOutput.Length > 2 * MaxLiveLength) _liveOutput.Remove(0, _liveOutput.Length - MaxLiveLength);
        }
    }

    internal void Finish(bool isError, string? result)
    {
        // In this order, so that a card that has ended always has its result.
        Result = result;
        State = isError ? ToolCallState.Failed : ToolCallState.Succeeded;
    }
}

public enum ToolCallState
{
    Pending,
    Succeeded,
    Failed,
}
