namespace Raccacodey.Agent.Chat;

/// <summary>The model couldn't summarize the chat, in the full form or the short one. The history is as it was, so
/// trying again repeats it.</summary>
public sealed class SummaryFailedException(string reason, Exception? innerException = null)
    : Exception($"{Heading} {reason}", innerException)
{
    public const string Heading = "The chat couldn't be summarized.";
}
