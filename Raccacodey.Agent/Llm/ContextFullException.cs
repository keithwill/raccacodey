namespace Raccacodey.Agent.Llm;

/// <summary>The server refused a request because the prompt is too long for the model's context. Thrown for a
/// failed status and for an error inside the stream, with the same message as any other error of the server.</summary>
public sealed class ContextFullException(string message) : HttpRequestException(message)
{
    // llama.cpp, vLLM, and OpenAI with some others. More can be added as they turn up.
    private static readonly string[] Signs =
    [
        "exceed_context_size_error",
        "exceeds the available context size",
        "maximum context length",
        "longer than the maximum",
        "context_length_exceeded",
    ];

    /// <summary>Whether the whole body of an error says that the context is full.</summary>
    public static bool IsContextFull(string errorBody)
    {
        ArgumentNullException.ThrowIfNull(errorBody);
        return Signs.Any(sign => errorBody.Contains(sign, StringComparison.OrdinalIgnoreCase));
    }
}
