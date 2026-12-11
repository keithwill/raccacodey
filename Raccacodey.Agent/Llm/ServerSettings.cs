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
public sealed record ServerSettings(
    string Url,
    string? ApiKey = null,
    string? Model = null,
    [property: JsonConverter(typeof(AnySizeInt32Converter))] int? ContextSize = null)
{
    public const int LowestContextSize = 1_000;
    public const int HighestContextSize = 10_000_000;

    /// <summary>The entered size that counts, or null if there is none. Not a property, because that would be saved
    /// too.</summary>
    public int? GetContextSize() =>
        ContextSize is { } size ? Math.Clamp(size, LowestContextSize, HighestContextSize) : null;

    /// <summary>Whether a size that one of them reports is also right for the other. What the user entered makes no
    /// difference.</summary>
    internal bool IsSameServer(ServerSettings? other) =>
        other is not null && this with { ContextSize = null } == other with { ContextSize = null };
}
