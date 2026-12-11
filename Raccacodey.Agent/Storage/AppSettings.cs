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
    string? SystemPrompt = null);

/// <summary>What the agent can do without asking. It applies to every chat.</summary>
/// <param name="AllowedCommands">The saved prefixes. One that was edited in the file may not be
/// valid. Null when there are none.</param>
public sealed record PermissionSettings(
    bool AskBeforeEdits = false,
    bool AllowAllCommands = false,
    IReadOnlyList<string>? AllowedCommands = null);
