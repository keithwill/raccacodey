using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Storage;

/// <summary>What <c>settings.json</c> holds.</summary>
/// <param name="Server">Null until the user has set one.</param>
/// <param name="Permissions">Null means the defaults.</param>
/// <param name="Shell">The shell that commands run in. Null means the automatic choice.</param>
/// <param name="SystemPrompt">The text that new chats use in place of
/// <see cref="Chat.SystemPrompt.BuiltInText"/>. Null or blank means the built-in one.</param>
public sealed record AppSettings(
    ServerSettings? Server = null,
    PermissionSettings? Permissions = null,
    ShellKind? Shell = null,
    string? SystemPrompt = null)
{
    /// <summary>Changes the text for new chats. Blank text and the built-in one aren't saved, so that the
    /// app can still improve its own.</summary>
    public AppSettings WithSystemPrompt(string? text) => this with
    {
        SystemPrompt = string.IsNullOrWhiteSpace(text) || text.Trim() == Chat.SystemPrompt.BuiltInText ? null : text.Trim(),
    };
}

/// <summary>What the agent can do without asking. It applies to every chat.</summary>
/// <param name="AllowedCommands">The saved prefixes. One that was edited in the file may not be
/// valid. Null when there are none.</param>
public sealed record PermissionSettings(
    bool AskBeforeEdits = false,
    bool AllowAllCommands = false,
    IReadOnlyList<string>? AllowedCommands = null)
{
    /// <summary>The saved prefixes, without the repeated ones and the nulls that an edited file can have.
    /// Not a property, because that would be saved too.</summary>
    public IReadOnlyList<string> GetPrefixes() => [.. (AllowedCommands ?? []).OfType<string>().Distinct()];

    /// <summary>Adds a prefix, or puts it in the place of another.</summary>
    /// <param name="replaced">The prefix that was edited. If it is gone, the new one is added.</param>
    /// <exception cref="ArgumentException">The prefix isn't valid.</exception>
    public PermissionSettings WithPrefix(string prefix, string? replaced = null)
    {
        var valid = CommandPrefix.Normalize(prefix) ?? throw new ArgumentException("The prefix isn't valid.", nameof(prefix));
        var prefixes = GetPrefixes().Select(saved => saved == replaced ? valid : saved);
        return this with { AllowedCommands = [.. prefixes.Append(valid).Distinct()] };
    }

    public PermissionSettings WithoutPrefix(string prefix) =>
        this with { AllowedCommands = [.. GetPrefixes().Where(saved => saved != prefix)] };
}
