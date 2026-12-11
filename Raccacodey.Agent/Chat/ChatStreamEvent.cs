using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Chat;

/// <summary>What happens during one turn, in order. The chat shows messages, reasoning and tool
/// cards from these.</summary>
public abstract record ChatStreamEvent;

/// <summary>A request is about to be sent to the model. Nothing comes back until the server has
/// processed the prompt, so the UI can show that it is waiting.</summary>
public sealed record ModelRequestStartedEvent : ChatStreamEvent
{
    public static readonly ModelRequestStartedEvent Instance = new();
}

/// <summary>The next piece of the reply's text.</summary>
public sealed record AssistantTokenEvent(string Delta) : ChatStreamEvent;

/// <summary>The next piece of the model's reasoning, which isn't kept in the history.</summary>
public sealed record ReasoningTokenEvent(string Delta) : ChatStreamEvent;

/// <summary>A block of reasoning has ended, so the UI can collapse it.</summary>
public sealed record ReasoningCompleteEvent : ChatStreamEvent
{
    public static readonly ReasoningCompleteEvent Instance = new();
}

/// <summary>A pause has cut off the reply, or the context turned out to be full, and the reply isn't in the
/// history. Its text and reasoning, since the last <see cref="ModelRequestStartedEvent"/>, don't count any more.
/// The request is sent again, after the pause or after making room, and counts once.</summary>
public sealed record ReplyDroppedEvent : ChatStreamEvent
{
    public static readonly ReplyDroppedEvent Instance = new();
}

/// <summary>A summary of the older messages is about to be asked for, because the context is getting full. The
/// request doesn't count as one of the turn.</summary>
public sealed record SummaryStartedEvent : ChatStreamEvent
{
    public static readonly SummaryStartedEvent Instance = new();
}

/// <summary>The next piece of the summary's text.</summary>
public sealed record SummaryTokenEvent(string Delta) : ChatStreamEvent;

/// <summary>The summary has worked, and is now in the history in place of the older messages.</summary>
/// <param name="Summary">What the model wrote, without the facts that the app added.</param>
public sealed record SummaryCompleteEvent(string Summary) : ChatStreamEvent;

/// <summary>The text of the summary since the last <see cref="SummaryStartedEvent"/> doesn't count any more, and
/// the history is as it was. Either it is asked for again at once in a short form, after another
/// <see cref="SummaryStartedEvent"/>, or a pause has dropped it, and it is asked for again once the loop goes
/// on.</summary>
public sealed record SummaryDroppedEvent : ChatStreamEvent
{
    public static readonly SummaryDroppedEvent Instance = new();
}

/// <summary>The model has started writing one or more tool calls, which can take a while. Comes
/// before <see cref="AssistantMessageEvent"/>.</summary>
public sealed record ToolCallGenerationStartedEvent : ChatStreamEvent
{
    public static readonly ToolCallGenerationStartedEvent Instance = new();
}

/// <summary>The model has finished one reply, which is now in the history. If it has tool calls,
/// they run next.</summary>
public sealed record AssistantMessageEvent(
    string Content,
    IReadOnlyList<LlmToolCallRequest> ToolCalls) : ChatStreamEvent;

/// <summary>A tool call is about to be checked and run. Raised for every call, also when the tool
/// doesn't exist or <paramref name="ArgumentsJson"/> isn't valid JSON.</summary>
public sealed record ToolCallStartedEvent(string CallId, string ToolName, string ArgumentsJson) : ChatStreamEvent;

/// <summary>A tool call has ended, and its result is now in the history. Always follows a
/// <see cref="ToolCallStartedEvent"/> with the same id, unless the turn is stopped first.</summary>
public sealed record ToolCallResultEvent(string CallId, string ToolName, bool IsError, string Content) : ChatStreamEvent;

/// <summary>The token counts the server reported for the current reply.</summary>
public sealed record UsageUpdateEvent(
    int PromptTokens,
    int CompletionTokens,
    int? CachedTokens) : ChatStreamEvent;

/// <summary>The turn has ended by itself. A turn that is stopped or fails throws instead.</summary>
public sealed record TurnCompleteEvent(TurnCompletionReason Reason) : ChatStreamEvent;

public enum TurnCompletionReason
{
    /// <summary>The model replied without calling a tool.</summary>
    AssistantReply,

    /// <summary>The model was still calling tools after <see cref="Storage.AppSettings.MaxRoundTrips"/>.</summary>
    RoundTripLimitReached,
}
