using System.Diagnostics.CodeAnalysis;

namespace Raccacodey.Agent.Llm;

/// <summary>What <see cref="ServerProbe.ConnectAsync"/> found.</summary>
/// <param name="Url">The URL to save. After a success it is the one that answered. After a failure
/// it is the first one tried, so the settings can be saved while the server is off. It is null only
/// when the address can't be used at all.</param>
/// <param name="Models">The model names, sorted. Can be empty even after a success.</param>
/// <param name="Error">What went wrong, worded for the user. Null after a success.</param>
public sealed record ConnectResult(string? Url, IReadOnlyList<string> Models, string? Error)
{
    [MemberNotNullWhen(true, nameof(Url))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool Success => Error is null;
}
