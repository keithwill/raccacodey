using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Chat;

/// <summary>What the user is told when a run of the main model or a subagent fails.</summary>
internal static class ErrorText
{
    /// <summary>What the error of a full context begins with while summarizing is off. For a subagent, it is only
    /// this.</summary>
    public const string ContextFull = "The chat is too long for the model's context.";

    /// <summary>What the error of a full context begins with in the chat while summarizing is off.</summary>
    public const string ContextFullAdvice =
        ContextFull + " Summarize it with the button below the message box, or start a new one.";

    /// <summary>What went wrong, for the user.</summary>
    /// <param name="contextFullAdvice">What comes before the error if the context is full, which is while summarizing
    /// is off. Null for nothing.</param>
    public static string Describe(Exception ex, string? contextFullAdvice = null)
    {
        // Some messages only say "see inner exception".
        var cause = ex.GetBaseException().Message;
        var text = ex.Message.Contains(cause, StringComparison.Ordinal) ? ex.Message : $"{ex.Message} {cause}";
        return ex is ContextFullException && contextFullAdvice is not null ? $"{contextFullAdvice} {text}" : text;
    }
}
