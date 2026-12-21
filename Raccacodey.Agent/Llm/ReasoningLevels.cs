namespace Raccacodey.Agent.Llm;

/// <summary>The reasoning efforts that a server says a model has. When the server doesn't say, there is none of
/// these, and <see cref="Common"/> has the levels to offer.</summary>
/// <param name="Levels">The values to send as <c>reasoning_effort</c>, lowest first. Empty when the model has none to
/// choose.</param>
/// <param name="Default">The level the model uses when nothing is sent, or null if the server doesn't say.</param>
/// <param name="IsSwitch">The model is only on or off, which are <see cref="On"/> and <see cref="Off"/>. If it can't
/// be turned off, <paramref name="Levels"/> is empty.</param>
public sealed record ReasoningLevels(IReadOnlyList<string> Levels, string? Default = null, bool IsSwitch = false)
{
    /// <summary>No reasoning.</summary>
    public const string Off = "none";

    /// <summary>What turns on a model that is only on or off. Servers refuse or misread the word <c>on</c>, but take
    /// any level they know.</summary>
    public const string On = "medium";

    /// <summary>The levels in use, lowest first. There are no others in OpenRouter's list, and they are what llama.cpp
    /// tries on a template.</summary>
    public static IReadOnlyList<string> Common { get; } =
        Array.AsReadOnly([Off, "minimal", "low", On, "high", "xhigh", "max"]);

    /// <summary>A model without levels to choose.</summary>
    internal static ReasoningLevels None { get; } = new([]);

    /// <summary>The name of <paramref name="level"/> on screen. One that isn't known is shown as it is.</summary>
    /// <param name="level">A value to send.</param>
    /// <param name="levels">What the server says about the model, if anything. It makes the difference between Medium
    /// and On.</param>
    public static string GetName(string level, ReasoningLevels? levels = null) => level switch
    {
        On when levels is { IsSwitch: true } => "On",
        Off => "Off",
        "minimal" => "Minimal",
        "low" => "Low",
        "medium" => "Medium",
        "high" => "High",
        "xhigh" => "Extra high",
        "max" => "Max",
        _ => level,
    };

    /// <summary>Puts a server's own words in order, with <c>off</c>, <c>on</c>, <c>false</c> and <c>true</c> turned
    /// into what to send. Null if there are no words, which says nothing.</summary>
    internal static ReasoningLevels? Read(IEnumerable<string> words, string? defaultWord)
    {
        var levels = new List<string>();
        var hasOn = false;
        foreach (var word in words)
        {
            if (string.IsNullOrWhiteSpace(word)) continue;
            if (IsOn(word)) hasOn = true;
            else if (ToLevel(word) is var level && !levels.Contains(level)) levels.Add(level);
        }
        if (levels.Count == 0 && !hasOn) return null;

        var isSwitch = hasOn && levels.All(level => level == Off);
        // A model that is always on has nothing to choose.
        if (isSwitch) levels = levels.Count == 0 ? [] : [Off, On];

        var defaultLevel = string.IsNullOrWhiteSpace(defaultWord) ? null
            : !IsOn(defaultWord) ? ToLevel(defaultWord)
            // With named levels, "on" doesn't say which of them it is.
            : isSwitch ? On : null;

        // The sort is stable, so names that aren't known stay in the server's order.
        return new ReasoningLevels(levels.OrderBy(Rank).ToList(), defaultLevel, isSwitch);
    }

    private static bool IsOn(string word) => word is "on" or "true";

    private static string ToLevel(string word) => word is "off" or "false" ? Off : word;

    private static int Rank(string level)
    {
        for (var i = 0; i < Common.Count; i++)
            if (Common[i] == level) return i;
        return Common.Count;
    }
}
