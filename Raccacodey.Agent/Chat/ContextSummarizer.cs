using System.Runtime.CompilerServices;
using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Chat;

/// <summary>
/// Makes room in the model's context before a request of an <see cref="AgentLoop"/>: the model summarizes the whole
/// chat, which the summary then replaces, and the newest results of tools are shortened if no summary is made.
/// Keep one for a chat, because it remembers the size of the last request that worked.
/// </summary>
/// <remarks>
/// Before a request, it summarizes when the count is above <see cref="StartShare"/> of the size and the messages
/// after the system prompt are at least <see cref="GainShare"/> of it, and then shortens results while the count is
/// above <see cref="ShortenShare"/>. When the context turned out to be full, it does both without those conditions.
/// The summary is asked for at the end of the whole history, with the same tools, so that the server can take nearly
/// all of the request from its cache. If that fails, or the count is already above <see cref="ShortenShare"/>, it is
/// asked for in the short form of <see cref="HistoryCut.ShortForm"/>. The history only changes once a summary has
/// worked. None of this happens while the switch is off.
/// </remarks>
public sealed class ContextSummarizer
{
    /// <summary>How full the context is before a summary.</summary>
    public const double StartShare = 0.75;

    /// <summary>How full the context is before the newest results are shortened, and before a summary is asked for in
    /// the short form at once.</summary>
    public const double ShortenShare = 0.90;

    /// <summary>How much of the context the messages after the system prompt have to be at least, for a summary.
    /// Otherwise a long system prompt in a small context would start one before every request.</summary>
    public const double GainShare = 0.15;

    /// <summary>How much of the context a reply that was cut off with <c>length</c> has used, together with its
    /// prompt, for the context to count as full.</summary>
    public const double FullShare = 0.95;

    public const string Request =
        "Stop here, and don't use any tools. Don't answer or carry out anything from the messages above. This "
        + "chat has become too long, so the messages above will be replaced by a summary that you write now. You go "
        + "on with your work from that summary. Write down: what the user wants, with every wish and limit they "
        + "gave; what was decided and why; what is done, and what you found out, with the exact names, paths and "
        + "commands that matter; errors, and how they were solved; what is left to do, and the next step. Leave out "
        + "the content of files, because you can read them again. Use at most 500 words. Write only the summary.";

    private readonly Func<int?> _getContextSize;
    private readonly Func<bool> _isOn;
    private readonly Func<string?> _getTurnMessage;
    private readonly Func<IReadOnlyList<string>> _getFacts;
    private int? _lastWorkingTokens;

    /// <param name="getContextSize">The size of the model's context in tokens, or null if it isn't known.</param>
    /// <param name="isOn">The switch. Asked before every request, so that a change counts at once.</param>
    /// <param name="getTurnMessage">The message that the model is working on, which the summary keeps word for word.
    /// Null if there is none.</param>
    /// <param name="getFacts">What the app knows itself and adds to the summary, as lines without the "- ". Asked
    /// once a summary has worked.</param>
    public ContextSummarizer(
        Func<int?> getContextSize, Func<bool> isOn, Func<string?> getTurnMessage, Func<IReadOnlyList<string>> getFacts)
    {
        ArgumentNullException.ThrowIfNull(getContextSize);
        ArgumentNullException.ThrowIfNull(isOn);
        ArgumentNullException.ThrowIfNull(getTurnMessage);
        ArgumentNullException.ThrowIfNull(getFacts);

        _getContextSize = getContextSize;
        _isOn = isOn;
        _getTurnMessage = getTurnMessage;
        _getFacts = getFacts;
    }

    internal bool IsOn => _isOn();

    /// <summary>Summarizes now, as the user asked. Also works with the switch off. Does nothing if there is too little
    /// to replace.</summary>
    /// <remarks>Stop throws <see cref="OperationCanceledException"/>, and the history stays as it was. A failure
    /// throws <see cref="SummaryFailedException"/>, or what went wrong with the request.</remarks>
    public async IAsyncEnumerable<ChatStreamEvent> SummarizeNowAsync(
        ChatSession session, IChatCompletionClient client, IReadOnlyList<ChatTool> tools,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(tools);

        session.CloseOpenToolCalls();
        if (!HistoryCut.CanReplace(session.Messages)) yield break;
        var tokens = session.CountInputTokens(tools);
        var size = GetSizeForFullContext(tokens);
        // Nothing says that the context is full, so the full form is tried first while the size isn't known.
        var isShort = _getContextSize() is not null && tokens > size * ShortenShare;

        await foreach (var ev in SummarizeAsync(
                           session, client, tools, size, isShort, CancellationToken.None, cancellationToken)
                           .ConfigureAwait(false))
            yield return ev;
    }

    /// <summary>Whether a reply that has ended was cut off because the context is full: it ended with
    /// <c>length</c>, and the server's numbers reach <see cref="FullShare"/> of a known size.</summary>
    internal bool IsCutOffByContext(string? finishReason, LlmUsageUpdate? usage) =>
        finishReason == "length" && usage is not null && _getContextSize() is { } size
        && (long)usage.PromptTokens + usage.CompletionTokens >= size * FullShare;

    /// <summary>Takes the count of a request that worked, which stands in for the size while it isn't
    /// known.</summary>
    internal void RequestWorked(int tokens) => _lastWorkingTokens = tokens;

    /// <summary>Makes room in the context, if needed, before the next request. Ends with
    /// <see cref="SummaryDroppedEvent"/> exactly when a pause has dropped the summary, which then has to be asked for
    /// again.</summary>
    /// <param name="isFull">The context turned out to be full, so room is made without the usual
    /// conditions.</param>
    /// <param name="paused">Cancelled by the next pause.</param>
    internal async IAsyncEnumerable<ChatStreamEvent> MakeRoomAsync(
        ChatSession session, IChatCompletionClient client, IReadOnlyList<ChatTool> tools, bool isFull,
        CancellationToken paused, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!_isOn()) yield break;

        var tokens = session.CountInputTokens(tools);
        int size;
        if (isFull) size = GetSizeForFullContext(tokens);
        else if (_getContextSize() is { } known && tokens > known * StartShare) size = known;
        else yield break;

        if (HistoryCut.CanReplace(session.Messages)
            && (isFull || ChatSession.EstimateTokens(session.Messages.Skip(1)) >= size * GainShare))
        {
            ChatStreamEvent? last = null;
            await foreach (var ev in SummarizeAsync(
                               session, client, tools, size, tokens > size * ShortenShare, paused, cancellationToken)
                               .ConfigureAwait(false))
                yield return last = ev;
            if (last is SummaryDroppedEvent) yield break;
            tokens = session.CountInputTokens(tools);
        }

        if (tokens > size * (isFull ? StartShare : ShortenShare))
        {
            var shortened = HistoryCut.ShortenNewestResults(session.Messages, tokens - (int)(size * StartShare));
            // Replacing drops the server's number, so only if something has changed.
            if (!shortened.SequenceEqual(session.Messages)) session.ReplaceMessages(shortened);
        }
    }

    /// <summary>The size, or else the count of the last request that worked, or else that of this one.</summary>
    private int GetSizeForFullContext(int tokens) => _getContextSize() ?? _lastWorkingTokens ?? tokens;

    /// <summary>Asks for the summary, once more in the short form if that fails, and puts it in place of all messages
    /// but the system prompt.</summary>
    /// <param name="isShort">Asks for the short form at once, because the full form would hardly fit.</param>
    private async IAsyncEnumerable<ChatStreamEvent> SummarizeAsync(
        ChatSession session, IChatCompletionClient client, IReadOnlyList<ChatTool> tools, int size, bool isShort,
        CancellationToken paused, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        List<ChatMessage> history = [.. session.Messages];
        while (true)
        {
            var messages = WithRequest(isShort ? HistoryCut.ShortForm(history, size) : history);
            IReadOnlyList<ChatTool> requestTools = isShort ? [] : tools;
            yield return SummaryStartedEvent.Instance;

            LlmAssistantTurnComplete? done = null;
            LlmUsageUpdate? usage = null;
            ContextFullException? full = null;
            var isDropped = false;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, paused);
            await using var reply = client.StreamAsync(messages, requestTools, request.Token)
                .ConfigureAwait(false).GetAsyncEnumerator();
            // Not await foreach, because nothing can be yielded inside a try with a catch.
            while (true)
            {
                try
                {
                    if (!await reply.MoveNextAsync()) break;
                }
                catch (Exception) when (paused.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    isDropped = true;
                    break;
                }
                catch (ContextFullException ex)
                {
                    full = ex;
                    break;
                }

                switch (reply.Current)
                {
                    case LlmContentDelta delta:
                        yield return new SummaryTokenEvent(delta.Text);
                        break;
                    case LlmUsageUpdate update:
                        usage = update;
                        break;
                    case LlmAssistantTurnComplete complete:
                        done = complete;
                        break;
                }
            }

            if (isDropped)
            {
                yield return SummaryDroppedEvent.Instance;
                yield break;
            }

            var reason =
                full is not null ? full.Message
                : done is not null && IsCutOffByContext(done.FinishReason, usage) ? "It didn't fit in the model's context."
                : done is { ToolCalls.Count: > 0 } ? "The model called a tool instead of writing it."
                : string.IsNullOrWhiteSpace(done?.Content) ? "The model's reply had no text."
                : null;
            if (reason is null)
            {
                session.ReplaceMessages(
                    HistoryCut.Replace(session.Messages, done!.Content, _getFacts(), _getTurnMessage()));
                yield return new SummaryCompleteEvent(done.Content.Trim());
                yield break;
            }

            if (isShort) throw new SummaryFailedException(reason, full);
            yield return SummaryDroppedEvent.Instance;
            isShort = true;
        }
    }

    /// <summary>The messages with <see cref="Request"/> at the end: joined to a copy of the last one if that is from
    /// the user or a tool, and otherwise in a user message of its own.</summary>
    private static List<ChatMessage> WithRequest(IReadOnlyList<ChatMessage> messages)
    {
        List<ChatMessage> request = [.. messages];
        if (request[^1].Role is ChatRole.User or ChatRole.Tool)
            request[^1] = request[^1] with { Content = $"{request[^1].Content}\n\n{Request}" };
        else
            request.Add(new ChatMessage(ChatRole.User, Request));
        return request;
    }
}
