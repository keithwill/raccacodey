using System.Text.Json;
using System.Text.Json.Serialization;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;

namespace Raccacodey.Agent.Storage;

/// <summary>What <c>settings.json</c> holds.</summary>
/// <param name="Server">Null until the user has set one.</param>
/// <param name="Permissions">Null means the defaults.</param>
/// <param name="Shell">The shell that commands run in. Null means the automatic choice.</param>
/// <param name="SystemPrompt">The text that new chats use in place of
/// <see cref="Chat.SystemPrompt.BuiltInText"/>. Null or blank means the built-in one.</param>
/// <param name="MaxRoundTrips">How many requests to the model one turn or continuation can make before it
/// pauses. Null means the default. One that was edited in the file may be out of range, so use
/// <see cref="GetMaxRoundTrips"/>.</param>
/// <param name="SummarizesLongChats">Whether a chat that has filled most of the model's context is summarized by
/// itself, also in a subagent. True if the file doesn't have it.</param>
/// <param name="RecentFolders">The folders chosen in the app, newest first. One that was edited in the file may
/// not be a string. Null when there are none.</param>
public sealed record AppSettings(
    ServerSettings? Server = null,
    PermissionSettings? Permissions = null,
    ShellKind? Shell = null,
    string? SystemPrompt = null,
    [property: JsonConverter(typeof(AnySizeInt32Converter))] int? MaxRoundTrips = null,
    bool SummarizesLongChats = true,
    IReadOnlyList<string>? RecentFolders = null)
{
    public const int DefaultMaxRoundTrips = 100;
    public const int LowestMaxRoundTrips = 1;
    public const int HighestMaxRoundTrips = 10_000;
    public const int MaxRecentFolders = 8;

    /// <summary>The limit that counts. Not a property, because that would be saved too.</summary>
    public int GetMaxRoundTrips() =>
        Math.Clamp(MaxRoundTrips ?? DefaultMaxRoundTrips, LowestMaxRoundTrips, HighestMaxRoundTrips);

    /// <summary>Changes the text for new chats. Blank text and the built-in one aren't saved, so that the
    /// app can still improve its own.</summary>
    public AppSettings WithSystemPrompt(string? text) => this with
    {
        SystemPrompt = string.IsNullOrWhiteSpace(text) || text.Trim() == Chat.SystemPrompt.BuiltInText ? null : text.Trim(),
    };

    /// <summary>The saved folders, without the repeated ones and the non-strings an edited file can have.
    /// Not a property, because that would be saved too.</summary>
    public IReadOnlyList<string> GetRecentFolders() =>
        [.. (RecentFolders ?? []).OfType<string>().Distinct(StringComparer.FromComparison(WriteRules.PathComparison))];

    /// <summary>Puts a folder at the front of the recent ones and keeps at most <see cref="MaxRecentFolders"/>
    /// of them. The path is stored in its normalized form, so the same folder isn't listed twice.</summary>
    public AppSettings WithRecentFolder(string folder) => this with
    {
        RecentFolders = [.. GetRecentFolders().Prepend(LiveChat.NormalizeFolder(folder)).Take(MaxRecentFolders)],
    };

    public AppSettings WithoutRecentFolder(string folder) =>
        this with { RecentFolders = [.. GetRecentFolders().Where(saved => !saved.Equals(folder, WriteRules.PathComparison))] };
}

/// <summary>What the agent can do without asking. It applies to every chat.</summary>
/// <param name="AllowedCommands">The saved prefixes. One that was edited in the file may not be
/// valid. Null when there are none.</param>
/// <param name="YoloMode">Whether every permission question is answered with yes, without being shown: any
/// command runs, and any file can change, also outside the chat's folders. Raccacodey's own data folder stays out
/// of bounds. Turning it on also answers the questions that are open.</param>
public sealed record PermissionSettings(
    bool AskBeforeEdits = false,
    bool AllowAllCommands = false,
    IReadOnlyList<string>? AllowedCommands = null,
    bool YoloMode = false)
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

/// <summary>Reads a number that doesn't fit as the nearest one that does. Otherwise it would make the whole
/// settings file invalid.</summary>
internal sealed class AnySizeInt32Converter : JsonConverter<int>
{
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TryGetInt32(out var value) ? value : (int)Math.Clamp(reader.GetDouble(), int.MinValue, int.MaxValue);

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(value);
}
