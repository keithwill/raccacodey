using System.Text.Json.Serialization;
using Raccacodey.Agent.Storage;

namespace Raccacodey.Agent.Llm;

/// <summary>The OpenAI-compatible server to use.</summary>
/// <param name="Url">The address that <c>models</c> and <c>chat/completions</c> are under.</param>
/// <param name="ApiKey">Sent as a bearer token. Optional.</param>
/// <param name="Model">The model's name. Optional, since many local servers only have one.</param>
/// <param name="ContextSize">The size of the model's context in tokens, as the user entered it. It only counts if
/// the server doesn't report one. One that was edited in the file may be out of range, so use
/// <see cref="GetContextSize"/>.</param>
/// <param name="ReasoningEffort">How much the model reasons, as the <c>reasoning_effort</c> to send. Null or blank
/// sends nothing, which leaves it to the server. A string and not an enum, so that a level the app doesn't know can't
/// make the settings file invalid.</param>
public sealed record ServerSettings(
    string Url,
    string? ApiKey = null,
    string? Model = null,
    [property: JsonConverter(typeof(AnySizeInt32Converter))] int? ContextSize = null,
    string? ReasoningEffort = null)
{
    public const int LowestContextSize = 1_000;
    public const int HighestContextSize = 10_000_000;

    /// <summary>The entered size that counts, or null if there is none. Not a property, because that would be saved
    /// too.</summary>
    public int? GetContextSize() =>
        ContextSize is { } size ? Math.Clamp(size, LowestContextSize, HighestContextSize) : null;

    /// <summary>Without what makes no difference to what the server says about itself and the model: the entered
    /// context size and the reasoning effort. For comparing, and as a key for the server's answers.</summary>
    internal ServerSettings ToKey() => this with { ContextSize = null, ReasoningEffort = null };

    /// <summary>Whether what one of them reports is also right for the other, as <see cref="ToKey"/> says.</summary>
    internal bool IsSameServer(ServerSettings? other) =>
        other is not null && ToKey() == other.ToKey();
}
