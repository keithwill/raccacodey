using System.Text.Json;
using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Chat;

/// <summary>The messages of one chat, as they are sent to the model. The first is the only system
/// message, because the templates of some models ignore any other. Not thread safe.</summary>
public sealed class ChatSession
{
    /// <summary>What <see cref="CloseOpenToolCalls"/> tells the model.</summary>
    public const string StoppedToolResult = "Stopped by the user before this finished.";

    /// <summary>What an image counts for in the estimate. The real cost depends on its size and the
    /// server.</summary>
    private const int ImageCharEstimate = 1000;

    private readonly List<ChatMessage> _messages = [];
    private int _estimatedChars;

    public ChatSession(string systemPrompt)
    {
        ArgumentNullException.ThrowIfNull(systemPrompt);
        Add(new ChatMessage(ChatRole.System, systemPrompt));
    }

    private ChatSession(IEnumerable<ChatMessage> messages)
    {
        foreach (var message in messages) Add(message);
    }

    /// <summary>Continues from saved messages, which are kept exactly as they are. The first must be
    /// the system message.</summary>
    public static ChatSession Restore(IReadOnlyList<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count == 0 || messages[0].Role != ChatRole.System)
            throw new ArgumentException("The messages must begin with a system message.", nameof(messages));
        return new ChatSession(messages);
    }

    /// <summary>The live list, not a copy.</summary>
    public IReadOnlyList<ChatMessage> Messages => _messages;

    /// <summary>A rough count of the tokens in the next request, at four characters each. Doesn't
    /// include the tool definitions.</summary>
    public int EstimatedInputTokens => (_estimatedChars + 3) / 4;

    public void AppendUser(string content, IReadOnlyList<ChatImage>? images = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        Add(new ChatMessage(ChatRole.User, content, Images: images));
    }

    /// <summary>Arguments that aren't a JSON object are kept as <c>{}</c>. Some servers parse the
    /// arguments of earlier calls, and would reject every later request.</summary>
    public void AppendAssistant(string content, IReadOnlyList<LlmToolCallRequest> toolCalls)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(toolCalls);

        var calls = toolCalls
            .Select(call => new ChatToolCall(
                call.CallId, call.ToolName, IsJsonObject(call.ArgumentsJson) ? call.ArgumentsJson : "{}"))
            .ToList();
        Add(new ChatMessage(ChatRole.Assistant, content, ToolCalls: calls.Count > 0 ? calls : null));
    }

    public void AppendToolResult(string toolCallId, string content)
    {
        ArgumentNullException.ThrowIfNull(toolCallId);
        ArgumentNullException.ThrowIfNull(content);
        Add(new ChatMessage(ChatRole.Tool, content, ToolCallId: toolCallId));
    }

    /// <summary>Adds <see cref="StoppedToolResult"/> to every tool call that has no result, since
    /// some servers reject a history with such calls.</summary>
    public void CloseOpenToolCalls()
    {
        for (var i = 0; i < _messages.Count; i++)
        {
            if (_messages[i].ToolCalls is not { Count: > 0 } calls) continue;

            // Results come straight after their calls. Looking no further matters because some
            // servers use the same ids again in later replies.
            var open = calls.Select(call => call.Id).ToList();
            while (i + 1 < _messages.Count && _messages[i + 1].Role == ChatRole.Tool)
                open.Remove(_messages[++i].ToolCallId!);

            foreach (var id in open)
                Insert(++i, new ChatMessage(ChatRole.Tool, StoppedToolResult, ToolCallId: id));
        }
    }

    private void Add(ChatMessage message) => Insert(_messages.Count, message);

    private void Insert(int index, ChatMessage message)
    {
        _messages.Insert(index, message);

        _estimatedChars += message.Content.Length + (message.Images?.Count ?? 0) * ImageCharEstimate;
        foreach (var call in message.ToolCalls ?? [])
            _estimatedChars += call.Name.Length + call.ArgumentsJson.Length;
    }

    private static bool IsJsonObject(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
