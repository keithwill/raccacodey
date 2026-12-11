using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Tests.Chat;

public class HistoryCutTests
{
    // 400 characters are 100 tokens, so that the short form of a context of 1,000 has room for 600 of them.
    private const int Size = 1000;
    private static readonly string Hundred = new('x', 400);

    private static readonly ChatMessage System = new(ChatRole.System, "sys");

    [Test]
    public void FindRounds_PutsResultsWithTheirReply()
    {
        ChatMessage[] messages =
        [
            System, User("a"), Reply("b", "c1", "c2"), Result("c1"), Result("c2"), Reply("d"), User("e"),
        ];

        Assert.That(HistoryCut.FindRounds(messages), Is.EqualTo(new[] { 1, 2, 5, 6 }));
    }

    [Test]
    public void FindRounds_CanBeginAndEndWithAReplyAndItsResults()
    {
        ChatMessage[] messages = [System, Reply("a", "c1"), Result("c1"), User("b"), Reply("c", "c2"), Result("c2")];

        Assert.That(HistoryCut.FindRounds(messages), Is.EqualTo(new[] { 1, 3, 4 }));
    }

    [Test]
    public void CanReplace_NeedsTwoMessagesAfterTheSystemMessage()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HistoryCut.CanReplace([System]), Is.False);
            Assert.That(HistoryCut.CanReplace([System, User("a")]), Is.False);
            Assert.That(HistoryCut.CanReplace([System, User("a"), Reply("b")]), Is.True);
            Assert.That(HistoryCut.CanReplace([System, Reply("", "c1"), Result("c1")]), Is.True);
        });
    }

    [Test]
    public void Replace_PutsTheSummaryFactsAndMessageOfTheTurnInOneUserMessage()
    {
        ChatMessage[] messages = [System, User("fix it"), Reply("", "c1"), Result("c1"), Reply("", "c2"), Result("c2")];

        var replaced = HistoryCut.Replace(
            messages, "  It was broken.\n", ["You can write in: C:/Work", "Files changed so far: a.cs"], "fix it");

        Assert.That(replaced, Is.EqualTo(new[]
        {
            System,
            new ChatMessage(ChatRole.User, """
                [Summary of this chat so far. The messages themselves are no longer here.]

                It was broken.

                [Added by the app:
                - You can write in: C:/Work
                - Files changed so far: a.cs]

                [The message you are working on, word for word:]

                fix it
                """.ReplaceLineEndings("\n")),
        }));
        Assert.That(HistoryCut.IsSummary(replaced[1]), Is.True);
        CheckReplaced(messages, replaced);
    }

    [Test]
    public void Replace_LeavesOutFactsAndMessageOfTheTurnThatThereAreNot()
    {
        ChatMessage[] messages = [System, User("a"), Reply("b"), User("c"), Reply("d")];

        var replaced = HistoryCut.Replace(messages, "S", [], null);

        Assert.That(replaced, Has.Count.EqualTo(2));
        Assert.That(replaced[1].Content, Is.EqualTo($"{HistoryCut.SummaryHeading}\n\nS"));
        CheckReplaced(messages, replaced);
    }

    [Test]
    public void Replace_KeepsTheMessageOfTheTurnAlsoWhenItIsTheNewest()
    {
        var image = new ChatImage("image/png", "QUJD");
        ChatMessage[] messages =
        [
            System, User("a"), Reply("b"), new(ChatRole.User, "[Note: Commands now run in bash.]\n\nfix it", Images: [image]),
        ];

        var replaced = HistoryCut.Replace(messages, "S", [], "fix it");

        // The notes were for that request, and the image can't be kept without the message it came with.
        Assert.That(replaced[1], Is.EqualTo(new ChatMessage(
            ChatRole.User, $"{HistoryCut.SummaryHeading}\n\nS\n\n{HistoryCut.TurnMessageHeading}\n\nfix it")));
        CheckReplaced(messages, replaced);
    }

    [Test]
    public void Replace_ASecondTime_ReplacesTheFirstSummary()
    {
        ChatMessage[] start = [System, User("fix it"), Reply("", "c1"), Result("c1", Hundred)];
        var first = HistoryCut.Replace(start, "One", [], "fix it");
        CheckReplaced(start, first);
        List<ChatMessage> messages = [.. first, Reply("", "c2"), Result("c2", Hundred)];

        var second = HistoryCut.Replace(messages, "Two", ["Files changed so far: b.cs"], "fix it");

        Assert.That(second, Has.Count.EqualTo(2));
        Assert.That(second[1].Content, Does.Not.Contain("One"));
        Assert.That(second[1].Content, Does.EndWith($"{HistoryCut.TurnMessageHeading}\n\nfix it"));
        CheckReplaced(messages, second);
    }

    [Test]
    public void IsSummary_OnlyForTheUserMessageOfASummary()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HistoryCut.IsSummary(User($"{HistoryCut.SummaryHeading}\n\nS")), Is.True);
            Assert.That(HistoryCut.IsSummary(User($"a\n{HistoryCut.SummaryHeading}")), Is.False);
            Assert.That(HistoryCut.IsSummary(Reply(HistoryCut.SummaryHeading)), Is.False);
        });
    }

    [Test]
    public void ShortForm_ShortensResultsAndLeavesOutNothingWhenThatIsEnough()
    {
        ChatMessage[] messages = [System, User("a"), Reply("", "c1"), Result("c1", new string('x', 5000))];

        var shortForm = HistoryCut.ShortForm(messages, Size);

        Assert.That(shortForm.Take(3), Is.EqualTo(messages.Take(3)));
        Assert.That(shortForm[3].Content, Is.EqualTo($"{new string('x', 2000)}\n{HistoryCut.ShortenedNote}"));
        Assert.That(shortForm[3].ToolCallId, Is.EqualTo("c1"));
        CheckMessages(shortForm);
    }

    [Test]
    public void ShortForm_LeavesOutTheOldestRoundsAndSaysSo()
    {
        ChatMessage[] messages =
        [
            System, User(Hundred), Reply(Hundred, "c1"), Result("c1", Hundred), User(Hundred), Reply(Hundred),
            User(Hundred), Reply(Hundred),
        ];

        var shortForm = HistoryCut.ShortForm(messages, Size);

        // Without the first two rounds, about 400 tokens are left of 700. A user message begins them.
        Assert.That(shortForm[1], Is.EqualTo(new ChatMessage(ChatRole.User, $"{HistoryCut.MissingRoundsLine}\n\n{Hundred}")));
        Assert.That(shortForm.Skip(2), Is.EqualTo(messages.Skip(5)));
        CheckMessages(shortForm);
    }

    [Test]
    public void ShortForm_PutsTheLineInAUserMessageOfItsOwnBeforeAReply()
    {
        ChatMessage[] messages =
        [
            System, User(Hundred), Reply(Hundred), Reply(Hundred, "c1"), Result("c1", Hundred), User(Hundred),
            Reply(Hundred), Reply(Hundred),
        ];

        var shortForm = HistoryCut.ShortForm(messages, Size);

        Assert.That(shortForm[1], Is.EqualTo(new ChatMessage(ChatRole.User, HistoryCut.MissingRoundsLine)));
        Assert.That(shortForm.Skip(2), Is.EqualTo(messages.Skip(3)));
        CheckMessages(shortForm);
    }

    [Test]
    public void ShortForm_AlwaysKeepsTheNewestRound()
    {
        ChatMessage[] messages = [System, User(Hundred), Reply(new string('x', 8000))];

        var shortForm = HistoryCut.ShortForm(messages, Size);

        Assert.That(shortForm, Is.EqualTo(new[] { System, new ChatMessage(ChatRole.User, HistoryCut.MissingRoundsLine), messages[2] }));
    }

    [Test]
    public void ShortenNewestResults_ShortensTheLongestFirst()
    {
        ChatMessage[] messages =
        [
            System, Reply("", "c0"), Result("c0", new string('o', 9000)),
            Reply("", "c1", "c2", "c3"), Result("c1", new string('a', 6000)), Result("c2", new string('b', 9000)),
            Result("c3", new string('c', 3000)),
        ];

        // 2,000 characters are gained from the longest.
        var shortened = HistoryCut.ShortenNewestResults(messages, 500);

        Assert.That(shortened[5].Content.Length, Is.EqualTo(7000));
        Assert.That(shortened[5].Content, Does.StartWith("bbb").And.EndWith($"b\n{HistoryCut.ShortenedNote}"));
        Assert.That(shortened.Where((_, i) => i != 5), Is.EqualTo(messages.Where((_, i) => i != 5)));
        CheckMessages(shortened);
    }

    [Test]
    public void ShortenNewestResults_ShortensNoneBelowTheLeast()
    {
        ChatMessage[] messages =
        [
            System, Reply("", "c1", "c2", "c3"), Result("c1", new string('a', 6000)), Result("c2", new string('b', 9000)),
            Result("c3", new string('c', 2050)),
        ];

        var shortened = HistoryCut.ShortenNewestResults(messages, 100_000);

        var least = 2000 + 1 + HistoryCut.ShortenedNote.Length;
        Assert.That(shortened.Skip(2).Select(message => message.Content.Length), Is.EqualTo(new[] { least, least, 2050 }));
        CheckMessages(shortened);
    }

    [Test]
    public void ShortenNewestResults_ChangesNothingWithoutResultsInTheNewestRound()
    {
        ChatMessage[] messages = [System, Reply("", "c1"), Result("c1", new string('a', 6000)), User("a")];

        Assert.That(HistoryCut.ShortenNewestResults(messages, 1000), Is.EqualTo(messages));
    }

    [Test]
    public void ShortenResult_DoesNotCutAnEmojiInTwo()
    {
        // The emoji is two chars, the 2,000th and the 2,001st.
        var content = new string('x', 1999) + "😀" + new string('y', 500);

        var shortened = HistoryCut.ShortenResult(content, 2000);

        Assert.That(shortened, Is.EqualTo($"{new string('x', 1999)}\n{HistoryCut.ShortenedNote}"));
    }

    [Test]
    public void ShortenResult_KeepsAWholeEmojiBeforeTheCut()
    {
        var content = new string('x', 1998) + "😀" + new string('y', 500);

        Assert.That(HistoryCut.ShortenResult(content, 2000), Does.StartWith(new string('x', 1998) + "😀\n"));
    }

    [Test]
    public void ShortenResult_KeepsWhatWouldNotGetShorter()
    {
        var content = new string('x', 2050);

        Assert.That(HistoryCut.ShortenResult(content, 2000), Is.SameAs(content));
    }

    [Test]
    public void ShortForm_DoesNotCutAnEmojiInTwo()
    {
        ChatMessage[] messages = [System, Reply("", "c1"), Result("c1", new string('x', 1999) + "😀😀" + Hundred)];

        var shortForm = HistoryCut.ShortForm(messages, Size);

        Assert.That(shortForm[2].Content, Does.StartWith(new string('x', 1999) + "\n"));
    }

    private static void CheckReplaced(IReadOnlyList<ChatMessage> before, IReadOnlyList<ChatMessage> after)
    {
        Assert.That(after[0], Is.EqualTo(before[0]));
        Assert.That(after[1].Role, Is.EqualTo(ChatRole.User));
        Assert.That(after[1].Content, Does.StartWith(HistoryCut.SummaryHeading));
        CheckMessages(after);
    }

    /// <summary>Each result follows its call, no two user messages are next to each other, and only the
    /// first is the system message.</summary>
    private static void CheckMessages(IReadOnlyList<ChatMessage> messages)
    {
        Assert.That(messages[0], Is.EqualTo(System));
        Assert.That(messages.Skip(1).Select(message => message.Role), Has.None.EqualTo(ChatRole.System));

        IReadOnlyList<ChatToolCall> calls = [];
        for (var i = 1; i < messages.Count; i++)
        {
            var message = messages[i];
            if (message.Role == ChatRole.Tool)
                Assert.That(calls.Select(call => call.Id), Does.Contain(message.ToolCallId), $"The result at {i}");
            else
                calls = message.ToolCalls ?? [];

            if (message.Role == ChatRole.User)
                Assert.That(messages[i - 1].Role, Is.Not.EqualTo(ChatRole.User), $"The user message at {i}");
        }
    }

    private static ChatMessage User(string text) => new(ChatRole.User, text);

    private static ChatMessage Reply(string text, params string[] callIds) =>
        new(ChatRole.Assistant, text,
            ToolCalls: callIds.Length > 0 ? callIds.Select(id => new ChatToolCall(id, "grep", "")).ToList() : null);

    private static ChatMessage Result(string callId, string text = "ok") => new(ChatRole.Tool, text, ToolCallId: callId);
}
