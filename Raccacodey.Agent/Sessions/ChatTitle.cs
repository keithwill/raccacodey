namespace Raccacodey.Agent.Sessions;

/// <summary>What a chat is called in the list and on its page.</summary>
internal static class ChatTitle
{
    public const string Untitled = "New chat";

    internal const int MaxLength = 60;

    /// <summary>The name the user gave the chat, or else the first line of its first message, cut to
    /// <see cref="MaxLength"/>, or else <see cref="Untitled"/>.</summary>
    /// <param name="firstMessage">Null before the first message.</param>
    public static string Get(string? customTitle, string? firstMessage)
    {
        if (customTitle is not null) return customTitle;
        if (firstMessage is null) return Untitled;

        var line = firstMessage.Trim().Split('\n', '\r')[0].TrimEnd();
        // A message can be only images.
        if (line.Length == 0) return Untitled;
        if (line.Length <= MaxLength) return line;

        // Not between the two halves of an emoji.
        var length = char.IsHighSurrogate(line[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
        return line[..length].TrimEnd() + "…";
    }

    /// <summary>The name to keep for what the user entered: null, for no name, if it is blank.</summary>
    public static string? Normalize(string? title) => string.IsNullOrWhiteSpace(title) ? null : title.Trim();
}
