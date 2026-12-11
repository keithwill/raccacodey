using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Chat;

/// <summary>
/// The plain functions for putting a summary in place of the older messages of a chat: the rounds,
/// what to keep, the new user message, the short form of the request for a summary, and shortening
/// results of tools. They change no list, and return a new one instead.
/// </summary>
/// <remarks>
/// A <em>round</em> is a user message, or a reply of the model together with the results of its tool
/// calls. A round is never split. The messages are expected to have a result for every call, as
/// after <see cref="ChatSession.CloseOpenToolCalls"/>, and the first of them is the system message.
/// </remarks>
internal static class HistoryCut
{
    /// <summary>How much of the context the kept rounds can take up together, apart from the newest one,
    /// which is always kept.</summary>
    public const double KeptShare = 0.20;

    /// <summary>How much of the context the short form can take up.</summary>
    public const double ShortFormShare = 0.60;

    /// <summary>How long a shortened result of a tool is at least, without its note.</summary>
    public const int ShortenedResultChars = 2000;

    public const string ShortenedNote =
        "[Shortened by the app, because the context was full. Read a smaller part if you need more.]";

    public const string SummaryHeading =
        "[Summary of this chat so far. The messages themselves are no longer here.]";

    public const string TurnMessageHeading = "[The message you are working on, word for word:]";

    public const string MissingRoundsLine =
        "[The oldest messages of this chat are left out here, because there isn't room for them.]";

    /// <summary>Where each round begins, in order. The system message is in none.</summary>
    public static IReadOnlyList<int> FindRounds(IReadOnlyList<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var rounds = new List<int>();
        for (var i = 1; i < messages.Count; i++)
        {
            // A result belongs to the reply before it.
            if (rounds.Count == 0 || messages[i].Role != ChatRole.Tool) rounds.Add(i);
        }
        return rounds;
    }

    /// <summary>Where the messages that are kept begin: the newest round, and those before it as long
    /// as all of them together are at most <see cref="KeptShare"/> of the context. Everything before
    /// that, apart from the system message, is replaced. Null if that is fewer than two
    /// messages.</summary>
    /// <param name="onlyNewestRound">Keeps only the newest round, as when the user asks for a summary.</param>
    public static int? FindFirstKept(IReadOnlyList<ChatMessage> messages, int contextSize, bool onlyNewestRound = false)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var rounds = FindRounds(messages);
        if (rounds.Count == 0) return null;

        var first = rounds.Count - 1;
        var tokens = EstimateRound(messages, rounds, first);
        while (!onlyNewestRound && first > 0)
        {
            var more = tokens + EstimateRound(messages, rounds, first - 1);
            if (more > contextSize * KeptShare) break;
            tokens = more;
            first--;
        }

        var firstKept = rounds[first];
        return firstKept - 1 >= 2 ? firstKept : null;
    }

    /// <summary>What the model has after a summary: the system message, one user message with the
    /// summary, and the messages from <paramref name="firstKept"/> on. If the first of those is a user
    /// message, it is joined to the end of the new one, so that there are never two in a row.</summary>
    /// <param name="facts">Lines that the app adds about what it knows itself. Can be empty.</param>
    /// <param name="turnMessage">The message that the model is working on, which is added word for
    /// word unless a kept user message ends with it. Null if there is none.</param>
    public static List<ChatMessage> Replace(
        IReadOnlyList<ChatMessage> messages, int firstKept, string summary, IReadOnlyList<string> facts,
        string? turnMessage)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentOutOfRangeException.ThrowIfLessThan(firstKept, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(firstKept, messages.Count);

        var kept = messages.Skip(firstKept).ToList();
        var text = $"{SummaryHeading}\n\n{summary.Trim()}";
        if (facts.Count > 0)
            text += $"\n\n[Added by the app:\n{string.Join("\n", facts.Select(fact => $"- {fact}"))}]";
        // The notes that came with a message are before it.
        if (turnMessage is not null && !kept.Any(message =>
                message.Role == ChatRole.User && message.Content.EndsWith(turnMessage, StringComparison.Ordinal)))
            text += $"\n\n{TurnMessageHeading}\n\n{turnMessage}";

        IReadOnlyList<ChatImage>? images = null;
        if (kept.Count > 0 && kept[0].Role == ChatRole.User)
        {
            text += $"\n\n{kept[0].Content}";
            images = kept[0].Images;
            kept.RemoveAt(0);
        }

        return [messages[0], new ChatMessage(ChatRole.User, text, Images: images), .. kept];
    }

    /// <summary>The messages for the short form of the request for a summary: the results of tools
    /// shortened to <see cref="ShortenedResultChars"/>, and without the oldest rounds until the estimate
    /// is at most <see cref="ShortFormShare"/> of the context. The newest round is always there. If
    /// rounds are left out, <see cref="MissingRoundsLine"/> is at the start.</summary>
    /// <param name="messages">The system message and the messages that are to be replaced.</param>
    public static List<ChatMessage> ShortForm(IReadOnlyList<ChatMessage> messages, int contextSize)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var shortened = messages
            .Select(message => message.Role == ChatRole.Tool
                ? message with { Content = ShortenResult(message.Content, ShortenedResultChars) }
                : message)
            .ToList();

        var rounds = FindRounds(shortened);
        var tokens = ChatSession.EstimateTokens(shortened);
        var dropped = 0;
        while (dropped < rounds.Count - 1 && tokens > contextSize * ShortFormShare)
            tokens -= EstimateRound(shortened, rounds, dropped++);
        if (dropped == 0) return shortened;

        List<ChatMessage> rest = [.. shortened.Skip(rounds[dropped])];
        if (rest[0].Role == ChatRole.User)
            rest[0] = rest[0] with { Content = $"{MissingRoundsLine}\n\n{rest[0].Content}" };
        else
            rest.Insert(0, new ChatMessage(ChatRole.User, MissingRoundsLine));
        return [shortened[0], .. rest];
    }

    /// <summary>Shortens the results of tools in the newest round, the longest first, until about
    /// <paramref name="tokensToFree"/> are gained or none can be shortened more. None gets shorter
    /// than <see cref="ShortenedResultChars"/>.</summary>
    public static List<ChatMessage> ShortenNewestResults(IReadOnlyList<ChatMessage> messages, int tokensToFree)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var shortened = messages.ToList();
        var rounds = FindRounds(messages);
        if (rounds.Count == 0) return shortened;

        var neededChars = (long)tokensToFree * 4;
        var results = Enumerable.Range(rounds[^1], messages.Count - rounds[^1])
            .Where(i => messages[i].Role == ChatRole.Tool)
            .OrderByDescending(i => messages[i].Content.Length);
        foreach (var i in results)
        {
            if (neededChars <= 0) break;

            var content = messages[i].Content;
            var keep = (int)Math.Max(ShortenedResultChars, content.Length - 1 - ShortenedNote.Length - neededChars);
            var result = ShortenResult(content, keep);
            if (result.Length >= content.Length) continue;

            shortened[i] = messages[i] with { Content = result };
            neededChars -= content.Length - result.Length;
        }
        return shortened;
    }

    /// <summary>The first <paramref name="keepChars"/> of a result and <see cref="ShortenedNote"/>, or
    /// the result as it is if that isn't shorter. Never cuts a character in two.</summary>
    public static string ShortenResult(string content, int keepChars)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfNegative(keepChars);

        if (content.Length <= keepChars + 1 + ShortenedNote.Length) return content;
        if (keepChars > 0 && char.IsHighSurrogate(content[keepChars - 1])) keepChars--;
        return $"{content[..keepChars]}\n{ShortenedNote}";
    }

    private static int EstimateRound(IReadOnlyList<ChatMessage> messages, IReadOnlyList<int> rounds, int round)
    {
        var end = round + 1 < rounds.Count ? rounds[round + 1] : messages.Count;
        return ChatSession.EstimateTokens(messages.Skip(rounds[round]).Take(end - rounds[round]));
    }
}
