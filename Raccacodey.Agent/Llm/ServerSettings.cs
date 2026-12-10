namespace Raccacodey.Agent.Llm;

/// <summary>The OpenAI-compatible server to use.</summary>
/// <param name="Url">The address that <c>models</c> and <c>chat/completions</c> are under.</param>
/// <param name="ApiKey">Sent as a bearer token. Optional.</param>
/// <param name="Model">The model's name. Optional, since many local servers only have one.</param>
public sealed record ServerSettings(string Url, string? ApiKey = null, string? Model = null);
