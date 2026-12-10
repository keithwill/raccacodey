using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Storage;

/// <summary>What <c>settings.json</c> holds.</summary>
/// <param name="Server">Null until the user has set one.</param>
public sealed record AppSettings(ServerSettings? Server = null);
