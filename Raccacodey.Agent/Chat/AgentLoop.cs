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
/// what went wrong: <see cref="HttpRequestException"/>, or <see cref="IOException"/> when the
/// connection is lost partway through a reply. Either way the session can be used
/// for another turn. Only one turn can run on a session at a time.
/// </remarks>
public sealed class AgentLoop
{
    private readonly ChatSession _session;
    private readonly IChatCompletionClient _client;
    private readonly ToolSet _tools;
    private readonly ToolContext _toolContext;
    private readonly Func<int> _getMaxRoundTrips;

    /// <param name="getMaxRoundTrips">How many requests one turn or continuation can make to the model. Asked
    /// before each of them, so that a change counts at once.</param>
    public AgentLoop(
        ChatSession session, IChatCompletionClient client, ToolSet tools, ToolContext toolContext,
        Func<int> getMaxRoundTrips)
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
        for (var roundTrip = 0; roundTrip < _getMaxRoundTrips(); roundTrip++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return ModelRequestStartedEvent.Instance;

            var content = "";
            IReadOnlyList<LlmToolCallRequest> toolCalls = [];
            var streamed = new StringBuilder();
            var finished = false;

            try
            {
                await foreach (var ev in _client.StreamAsync(_session.Messages, _tools.Definitions, cancellationToken)
                                                .ConfigureAwait(false))
                {
                    switch (ev)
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
                            yield return new UsageUpdateEvent(
                                usage.PromptTokens, usage.CompletionTokens, usage.CachedTokens);
                            break;
                        case LlmAssistantTurnComplete done:
                            content = done.Content;
                            toolCalls = done.ToolCalls;
                            break;
                    }
                }
                finished = true;
            }
            finally
            {
                // When the user stops a reply, the model should know what they saw of it. When the
                // server fails, the history stays as it was, so that the request can be repeated.
                if (!finished && cancellationToken.IsCancellationRequested && streamed.Length > 0)
                    _session.AppendAssistant(streamed.ToString(), []);
            }

            _session.AppendAssistant(content, toolCalls);
            yield return new AssistantMessageEvent(content, toolCalls);

            if (toolCalls.Count == 0)
            {
                yield return new TurnCompleteEvent(TurnCompletionReason.AssistantReply);
                yield break;
            }

            foreach (var call in toolCalls)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Raised before the call is checked, so that every failure has a card in the chat.
                yield return new ToolCallStartedEvent(call.CallId, call.ToolName, call.ArgumentsJson);

                var result = await RunToolAsync(call, cancellationToken).ConfigureAwait(false);
                if (_toolContext.Files.TakeNote() is { } note)
                    result = result with { Content = $"{result.Content}\n{note}" };
                _session.AppendToolResult(call.CallId, result.Content);
                yield return new ToolCallResultEvent(call.CallId, call.ToolName, result.IsError, result.Content);
            }
        }

        yield return new TurnCompleteEvent(TurnCompletionReason.RoundTripLimitReached);
    }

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
