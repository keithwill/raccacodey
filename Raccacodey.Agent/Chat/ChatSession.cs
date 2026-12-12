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
    // What the server last said that a request with these messages counts, and the estimate of the messages then.
    // Null until a server has said it, and after messages were replaced.
    private int? _reportedTokens;
    private int _estimatedCharsWhenReported;
    // The tool definitions that were last estimated, which rarely change.
    private IReadOnlyList<ChatTool>? _estimatedTools;
    private int _estimatedToolChars;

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

    /// <summary>A rough count of the tokens in the messages, at four characters each. Doesn't
    /// include the tool definitions.</summary>
    public int EstimatedInputTokens => ToTokens(_estimatedChars);

    /// <summary>How many tokens the next request with these tools counts. After a request, what the
    /// server reported for it and an estimate of what was added since. Without that, an estimate of
    /// the messages and the tools. Never less than <see cref="EstimatedInputTokens"/>, because some
    /// servers may only count what wasn't in their cache.</summary>
    public int CountInputTokens(IReadOnlyList<ChatTool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);

        if (_reportedTokens is { } reported)
            return Math.Max(reported + ToTokens(_estimatedChars - _estimatedCharsWhenReported), EstimatedInputTokens);

        if (!ReferenceEquals(tools, _estimatedTools))
        {
            _estimatedToolChars = tools.Sum(tool =>
                tool.Name.Length + tool.Description.Length + tool.ParametersJsonSchema.Length);
            _estimatedTools = tools;
        }
        return ToTokens(_estimatedChars + _estimatedToolChars);
    }

    /// <summary>Takes what the server said that the request with the messages as they are now
    /// counts: its <c>prompt_tokens</c>.</summary>
    public void ReportInputTokens(int promptTokens)
    {
        _reportedTokens = promptTokens;
        _estimatedCharsWhenReported = _estimatedChars;
    }

    /// <summary>Puts other messages in place of all of these, such as a summary. The first must be
    /// the same system message. Drops the number of the server, which was for the old ones.</summary>
    public void ReplaceMessages(IReadOnlyList<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count == 0 || messages[0] != _messages[0])
            throw new ArgumentException("The messages must begin with the same system message.", nameof(messages));

        _messages.Clear();
        _estimatedChars = 0;
        foreach (var message in messages) Add(message);
        _reportedTokens = null;
    }

    /// <summary>A rough count of the tokens in some messages, at four characters each, as in
    /// <see cref="EstimatedInputTokens"/>.</summary>
    internal static int EstimateTokens(IEnumerable<ChatMessage> messages) =>
        ToTokens(messages.Sum(EstimateChars));

    /// <summary>Adds a message of the user. If the only message after the system message is a summary, as after the
    /// button's, the new one is joined to its end, so that there are never two user messages in a row.</summary>
    public void AppendUser(string content, IReadOnlyList<ChatImage>? images = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (_messages.Count == 2 && HistoryCut.IsSummary(_messages[1]))
        {
            var summary = _messages[1];
            ReplaceMessages(
                [_messages[0], summary with { Content = $"{summary.Content}\n\n{content}", Images = images }]);
            return;
        }
        Add(new ChatMessage(ChatRole.User, content, Images: images));
    }

    /// <summary>Takes these images out of the last user message that has any of them, for a model that can't take
    /// images. The images are found by reference, so that equal ones in earlier messages stay. Returns whether a
    /// message had them, which it may not after a summary.</summary>
    public bool RemoveImages(IReadOnlyList<ChatImage> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        if (images.Count == 0) return false;

        for (var i = _messages.Count - 1; i >= 0; i--)
        {
            var message = _messages[i];
            if (message.Role != ChatRole.User || message.Images is not { Count: > 0 } had) continue;
            if (!had.Any(image => images.Any(removed => ReferenceEquals(image, removed)))) continue;

            ChatImage[] kept = [.. had.Where(image => !images.Any(removed => ReferenceEquals(image, removed)))];
            _estimatedChars -= EstimateChars(message);
            _messages[i] = message with { Images = kept.Length > 0 ? kept : null };
            _estimatedChars += EstimateChars(_messages[i]);
            return true;
        }
        return false;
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
        _estimatedChars += EstimateChars(message);
    }

    private static int EstimateChars(ChatMessage message) =>
        message.Content.Length + (message.Images?.Count ?? 0) * ImageCharEstimate
        + (message.ToolCalls ?? []).Sum(call => call.Name.Length + call.ArgumentsJson.Length);

    private static int ToTokens(int chars) => (chars + 3) / 4;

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
