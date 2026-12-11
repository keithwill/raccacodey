using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Chat;

/// <summary>
/// Runs turns: sends the history to the model, passes on what it streams, runs the tools it calls,
/// and repeats until it replies without calling one.
/// </summary>
/// <remarks>
/// A turn that is stopped throws <see cref="OperationCanceledException"/>, and one that fails throws
/// what went wrong: <see cref="HttpRequestException"/>, <see cref="IOException"/> when the
/// connection is lost partway through a reply, or <see cref="SummaryFailedException"/>. Either way the session can be
/// used for another turn. Only one turn can run on a session at a time.
/// </remarks>
public sealed class AgentLoop
{
    private readonly ChatSession _session;
    private readonly IChatCompletionClient _client;
    private readonly ToolSet _tools;
    private readonly ToolContext _toolContext;
    private readonly Func<int> _getMaxRoundTrips;
    private readonly LoopPause? _pause;
    private readonly ContextSummarizer? _summarizer;

    /// <param name="getMaxRoundTrips">How many requests one turn or continuation can make to the model. Asked
    /// before each of them, so that a change counts at once.</param>
    /// <param name="pause">Can pause the loop before each request and each tool call, and during a request, which
    /// is then sent again later. A tool that is running goes on. Null if the loop can't be paused.</param>
    /// <param name="summarizer">Makes room in the context before each request, and when it turns out to be full.
    /// Null if the chat is never summarized.</param>
    public AgentLoop(
        ChatSession session, IChatCompletionClient client, ToolSet tools, ToolContext toolContext,
        Func<int> getMaxRoundTrips, LoopPause? pause = null, ContextSummarizer? summarizer = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(toolContext);
        ArgumentNullException.ThrowIfNull(getMaxRoundTrips);

        _session = session;
        _client = client;
        _tools = tools;
        _toolContext = toolContext;
        _getMaxRoundTrips = getMaxRoundTrips;
        _pause = pause;
        _summarizer = summarizer;
    }

    /// <summary>Runs a turn for a new message. The message is in the history as soon as this
    /// returns, before any event is read.</summary>
    public IAsyncEnumerable<ChatStreamEvent> RunTurnAsync(
        string userMessage,
        IReadOnlyList<ChatImage>? images = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userMessage);
        _session.CloseOpenToolCalls();
        _session.AppendUser(userMessage, images);
        return RunLoopAsync(cancellationToken);
    }

    /// <summary>Carries on without a new message, after the round trip limit or a failure.</summary>
    public IAsyncEnumerable<ChatStreamEvent> ContinueTurnAsync(CancellationToken cancellationToken = default)
    {
        _session.CloseOpenToolCalls();
        return RunLoopAsync(cancellationToken);
    }

    private async IAsyncEnumerable<ChatStreamEvent> RunLoopAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The last request found the context full, so room is made without the usual conditions.
        var isFull = false;
        // The request is sent once more after that. If it finds the context full again, the turn fails or keeps
        // the reply.
        var isResent = false;
        for (var roundTrip = 0; roundTrip < _getMaxRoundTrips(); roundTrip++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var paused = await WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);

            if (_summarizer is not null)
            {
                // A summary doesn't count as a request.
                ChatStreamEvent? last = null;
                await foreach (var ev in _summarizer
                                   .MakeRoomAsync(_session, _client, _tools.Definitions, isFull, paused, cancellationToken)
                                   .ConfigureAwait(false))
                    yield return last = ev;
                if (last is SummaryDroppedEvent)
                {
                    roundTrip--;
                    continue;
                }
                if (isFull) (isFull, isResent) = (false, true);
            }

            yield return ModelRequestStartedEvent.Instance;

            var content = "";
            IReadOnlyList<LlmToolCallRequest> toolCalls = [];
            string? finishReason = null;
            LlmUsageUpdate? lastUsage = null;
            var streamed = new StringBuilder();
            var finished = false;
            var isDropped = false;

            using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, paused);
            var reply = _client.StreamAsync(_session.Messages, _tools.Definitions, request.Token)
                .ConfigureAwait(false).GetAsyncEnumerator();
            try
            {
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
                    catch (ContextFullException) when (CanMakeRoom(isResent))
                    {
                        isFull = true;
                        break;
                    }

                    switch (reply.Current)
                    {
                        case LlmContentDelta delta:
                            streamed.Append(delta.Text);
                            yield return new AssistantTokenEvent(delta.Text);
                            break;
                        case LlmReasoningDelta delta:
                            yield return new ReasoningTokenEvent(delta.Text);
                            break;
                        case LlmReasoningClose:
                            yield return ReasoningCompleteEvent.Instance;
                            break;
                        case LlmToolCallStreamStarted:
                            yield return ToolCallGenerationStartedEvent.Instance;
                            break;
                        case LlmUsageUpdate usage:
                            // The reply isn't in the history yet, so the number is for the messages as they are.
                            _session.ReportInputTokens(usage.PromptTokens);
                            lastUsage = usage;
                            yield return new UsageUpdateEvent(
                                usage.PromptTokens, usage.CompletionTokens, usage.CachedTokens);
                            break;
                        case LlmAssistantTurnComplete done:
                            content = done.Content;
                            toolCalls = done.ToolCalls;
                            finishReason = done.FinishReason;
                            break;
                    }
                }
                finished = !isDropped && !isFull;
            }
            finally
            {
                // When the user stops a reply, the model should know what they saw of it. When the
                // server fails, the history stays as it was, so that the request can be repeated.
                if (!finished && cancellationToken.IsCancellationRequested && streamed.Length > 0)
                    _session.AppendAssistant(streamed.ToString(), []);
                await reply.DisposeAsync();
            }

            // A reply that was cut off because the context is full is dropped, as in a pause.
            if (finished && CanMakeRoom(isResent) && _summarizer!.IsCutOffByContext(finishReason, lastUsage))
                isFull = true;

            if (isDropped || isFull)
            {
                yield return ReplyDroppedEvent.Instance;
                roundTrip--;
                continue;
            }

            isResent = false;
            // The reply isn't in the history yet, so this is the count of the request.
            _summarizer?.RequestWorked(_session.CountInputTokens(_tools.Definitions));
            _session.AppendAssistant(content, toolCalls);
            yield return new AssistantMessageEvent(content, toolCalls);

            if (toolCalls.Count == 0)
            {
                yield return new TurnCompleteEvent(TurnCompletionReason.AssistantReply);
                yield break;
            }

            string? errorForLaterCalls = null;
            foreach (var call in toolCalls)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);

                // Raised before the call is checked, so that every failure has a card in the chat.
                yield return new ToolCallStartedEvent(call.CallId, call.ToolName, call.ArgumentsJson);

                var result = errorForLaterCalls is null
                    ? await RunToolAsync(call, cancellationToken).ConfigureAwait(false)
                    : ToolResult.Error(errorForLaterCalls);
                errorForLaterCalls ??= result.ErrorForLaterCalls;
                if (_toolContext.Files.TakeNote() is { } note)
                    result = result with { Content = $"{result.Content}\n{note}" };
                _session.AppendToolResult(call.CallId, result.Content);
                yield return new ToolCallResultEvent(call.CallId, call.ToolName, result.IsError, result.Content);
            }
        }

        yield return new TurnCompleteEvent(TurnCompletionReason.RoundTripLimitReached);
    }

    /// <summary>Whether room can be made when the context turns out to be full. The switch is asked each time.</summary>
    private bool CanMakeRoom(bool isResent) => !isResent && _summarizer is { IsOn: true };

    /// <summary>Returns the token that the next pause cancels.</summary>
    private async Task<CancellationToken> WaitWhilePausedAsync(CancellationToken cancellationToken) =>
        _pause is null ? CancellationToken.None : await _pause.WaitAsync(cancellationToken).ConfigureAwait(false);

    private async Task<ToolResult> RunToolAsync(LlmToolCallRequest call, CancellationToken cancellationToken)
    {
        if (_tools.Get(call.ToolName) is not { } tool)
            return ToolResult.Error($"Unknown tool '{call.ToolName}'.");

        JsonElement arguments;
        try
        {
            arguments = JsonElement.Parse(string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson);
        }
        catch (JsonException ex)
        {
            return ToolResult.Error($"Invalid JSON arguments: {ex.Message}");
        }

        try
        {
            return await tool.ExecuteAsync(arguments, _toolContext, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ToolResult.Error($"Tool '{tool.Name}' threw: {ex.Message}");
        }
    }
}
