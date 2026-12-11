using System.Runtime.CompilerServices;
using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Tests.Chat;

/// <summary>Gives scripted replies, one for each request, and records the requests.</summary>
internal sealed class FakeChatCompletionClient : IChatCompletionClient
{
    private readonly Queue<ScriptedReply> _replies = new();
    private readonly List<RecordedRequest> _requests = [];

    public IReadOnlyList<RecordedRequest> Requests => _requests;
    public int RepliesLeft => _replies.Count;

    public FakeChatCompletionClient EnqueueText(string content) =>
        Enqueue(new ScriptedReply([new LlmContentDelta(content)]));

    public FakeChatCompletionClient EnqueueToolCall(string callId, string toolName, string argumentsJson) =>
        EnqueueToolCalls(new LlmToolCallRequest(callId, toolName, argumentsJson));

    public FakeChatCompletionClient EnqueueToolCalls(params LlmToolCallRequest[] calls) =>
        Enqueue(new ScriptedReply([LlmToolCallStreamStarted.Instance], calls));

    /// <summary>Streams these events, and then nothing until the request is cancelled.</summary>
    public FakeChatCompletionClient EnqueueHanging(params LlmStreamEvent[] events) =>
        Enqueue(new ScriptedReply(events, Hangs: true));

    /// <summary>Streams these events, and then throws.</summary>
    public FakeChatCompletionClient EnqueueFailing(Exception failure, params LlmStreamEvent[] events) =>
        Enqueue(new ScriptedReply(events, Failure: failure));

    public FakeChatCompletionClient Enqueue(ScriptedReply reply)
    {
        _replies.Enqueue(reply);
        return this;
    }

    public async IAsyncEnumerable<LlmStreamEvent> StreamAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ChatTool> tools,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        _requests.Add(new RecordedRequest([.. messages], [.. tools]));

        if (!_replies.TryDequeue(out var reply))
            throw new InvalidOperationException("There are no more scripted replies.");

        foreach (var ev in reply.Events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return ev;
            await Task.Yield();
        }

        if (reply.Failure is not null) throw reply.Failure;
        if (reply.Gate is not null) await reply.Gate.WaitAsync(cancellationToken);
        if (reply.Hangs) await Task.Delay(Timeout.Infinite, cancellationToken);

        var content = string.Concat(reply.Events.OfType<LlmContentDelta>().Select(delta => delta.Text));
        yield return new LlmAssistantTurnComplete(content, reply.ToolCalls ?? [], reply.FinishReason);
    }
}

internal sealed record RecordedRequest(IReadOnlyList<ChatMessage> Messages, IReadOnlyList<ChatTool> Tools);

/// <param name="Gate">What the reply waits for after its events.</param>
internal sealed record ScriptedReply(
    IReadOnlyList<LlmStreamEvent> Events,
    IReadOnlyList<LlmToolCallRequest>? ToolCalls = null,
    Exception? Failure = null,
    bool Hangs = false,
    Task? Gate = null,
    string? FinishReason = null);
