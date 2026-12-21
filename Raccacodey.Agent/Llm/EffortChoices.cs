namespace Raccacodey.Agent.Llm;

/// <summary>What the menu for a chat's reasoning effort shows: the choices, the text of its button and what to tell the
/// user. The menu asks the server and passes on its answer.</summary>
public sealed class EffortChoices
{
    /// <param name="chosen">The level of the chat, or null when it uses that of the settings.</param>
    /// <param name="settingsLevel">The level in the settings. Null or blank leaves it to the server.</param>
    /// <param name="isAnswered">Whether the server has been asked and has answered, or couldn't be reached.</param>
    /// <param name="levels">What the server says about the model. Null when it doesn't say.</param>
    /// <param name="isRunning">Whether the chat works, with the level that it had when it started.</param>
    public EffortChoices(
        string? chosen, string? settingsLevel, bool isAnswered, ReasoningLevels? levels, bool isRunning)
    {
        chosen = NullIfBlank(chosen);
        var defaultLevel = NullIfBlank(settingsLevel) ?? levels?.Default;
        var defaultName = defaultLevel is null ? "Default" : $"Default ({ReasoningLevels.GetName(defaultLevel, levels)})";

        // Until the server has answered, there is nothing to offer but what the chat has already.
        var offered = !isAnswered ? [] : levels?.Levels ?? ReasoningLevels.Common;
        List<EffortChoice> choices = [new(null, defaultName, chosen is null)];
        choices.AddRange(offered.Select(level =>
            new EffortChoice(level, ReasoningLevels.GetName(level, levels), level == chosen)));
        if (chosen is not null && !offered.Contains(chosen))
        {
            choices.Add(new(chosen, ReasoningLevels.GetName(chosen, levels), true,
                isAnswered ? "not listed by the server" : null));
        }
        Choices = choices;

        Note = !isAnswered ? "Asking the server…"
            : levels is null ? "The server doesn't say which levels this model has. It may refuse or ignore some."
            : levels.Levels.Count == 0 ? "This model has no levels to choose."
            : null;

        IsOwn = chosen is not null;
        ButtonText = "Reasoning effort: "
            + (chosen is null ? defaultName : $"{ReasoningLevels.GetName(chosen, levels)}, for this chat")
            + (isRunning ? ". A change counts from your next message." : null);
    }

    /// <summary>Default, then the levels, lowest first. A chosen level that isn't among them is at the end.</summary>
    public IReadOnlyList<EffortChoice> Choices { get; }

    /// <summary>The line below the choices, or null if there is nothing to say.</summary>
    public string? Note { get; }

    /// <summary>Whether the chat has a level of its own.</summary>
    public bool IsOwn { get; }

    /// <summary>The tooltip of the button, and its name for a screen reader.</summary>
    public string ButtonText { get; }

    private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}

/// <summary>One choice in the menu for the reasoning effort.</summary>
/// <param name="Level">The value to send, or null for Default.</param>
/// <param name="Name">The name on screen.</param>
/// <param name="IsChosen">Whether the chat has it now. This is so for exactly one of them.</param>
/// <param name="Remark">What to say beside the name, if anything.</param>
public sealed record EffortChoice(string? Level, string Name, bool IsChosen, string? Remark = null);
