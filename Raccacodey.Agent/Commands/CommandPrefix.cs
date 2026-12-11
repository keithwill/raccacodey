namespace Raccacodey.Agent.Commands;

/// <summary>Checks a prefix that the user types. What it covers depends on the shell, and is up to
/// <see cref="CommandRules"/>.</summary>
public static class CommandPrefix
{
    /// <inheritdoc cref="CommandRules.NormalizePrefix"/>
    public static string? Normalize(string prefix) => CommandRules.NormalizePrefix(prefix);

    /// <inheritdoc cref="CommandRules.IsBroad(string)"/>
    public static bool IsBroad(string prefix) => CommandRules.IsBroad(prefix);
}
