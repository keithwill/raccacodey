using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Commands;

/// <summary>Asks the user whether a command can run.</summary>
public sealed class CommandQuestion : UserQuestion<CommandAnswer>
{
    private readonly CommandRules _rules;
    private readonly IReadOnlyList<CommandPart>? _uncovered;
    private readonly Action<IReadOnlyList<string>> _savePrefixes;

    /// <param name="uncovered">The parts that nothing covers yet. Null if the command can only be run
    /// once.</param>
    /// <param name="suggestions">What the model suggested, which can be anything.</param>
    /// <param name="savePrefixes">Throws if they can't be saved.</param>
    internal CommandQuestion(
        string toolName, string command, string workingDirectory, CommandRules rules,
        IReadOnlyList<CommandPart>? uncovered, string? runOnceReason, IReadOnlyList<string> suggestions,
        Action<IReadOnlyList<string>> savePrefixes)
        : base(toolName)
    {
        Command = command;
        WorkingDirectory = workingDirectory;
        RunOnceReason = runOnceReason;
        Uncovered = [.. (uncovered ?? []).Select(part => new Range(part.Start, part.Start + part.Length))];
        Prefixes = uncovered is null ? [] : rules.FitSuggestions(uncovered, suggestions);
        _rules = rules;
        _uncovered = uncovered;
        _savePrefixes = savePrefixes;
    }

    /// <summary>The whole command, as the model wrote it. It can have invisible characters.</summary>
    public string Command { get; }

    /// <summary>An absolute path.</summary>
    public string WorkingDirectory { get; }

    /// <summary>The parts of <see cref="Command"/> that aren't allowed yet. Empty if it can only be run
    /// once.</summary>
    public IReadOnlyList<Range> Uncovered { get; }

    /// <summary>Why the command can only be run once, as a short sentence. Null if
    /// <see cref="AlwaysAllow"/> is possible.</summary>
    public string? RunOnceReason { get; }

    /// <summary>The suggestions of the model that fit. They can be too few, see
    /// <see cref="CanAlwaysAllow"/>.</summary>
    public IReadOnlyList<string> Prefixes { get; }

    /// <summary>Whether these prefixes are all valid, and enough for the command to run without
    /// asking.</summary>
    public bool CanAlwaysAllow(IReadOnlyList<string> prefixes)
    {
        ArgumentNullException.ThrowIfNull(prefixes);
        return _uncovered is not null
            && prefixes.All(prefix => CommandRules.NormalizePrefix(prefix) is not null)
            && _rules.FindUncovered(_uncovered, prefixes).Count == 0;
    }

    /// <summary>Allows only this command, this time.</summary>
    public void RunOnce() => Answer(new CommandAnswer(IsAllowed: true, Note: null));

    /// <summary>Saves the prefixes for every chat, and allows the command. Throws unless
    /// <see cref="CanAlwaysAllow"/>.</summary>
    /// <param name="prefixes">Those of <see cref="Prefixes"/>, or as the user edited them.</param>
    /// <returns>Why they couldn't be saved, in which case the question stays open. Otherwise
    /// null.</returns>
    public string? AlwaysAllow(IReadOnlyList<string> prefixes)
    {
        if (!CanAlwaysAllow(prefixes))
            throw new ArgumentException("The prefixes aren't valid, or don't cover the command.", nameof(prefixes));

        string[] normalized = [.. prefixes.Select(prefix => CommandRules.NormalizePrefix(prefix)!).Distinct()];
        try
        {
            Answer(new CommandAnswer(IsAllowed: true, Note: null), before: () => _savePrefixes(normalized));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"This couldn't be saved: {ex.Message}";
        }
    }

    /// <param name="note">What to tell the model besides that. Can be null or blank.</param>
    public void Refuse(string? note = null) =>
        Answer(new CommandAnswer(IsAllowed: false, string.IsNullOrWhiteSpace(note) ? null : note.Trim()));
}

/// <summary>What the user said to a <see cref="CommandQuestion"/>.</summary>
/// <param name="Note">What the user wants the model to know. Null if there is nothing.</param>
public sealed record CommandAnswer(bool IsAllowed, string? Note);
