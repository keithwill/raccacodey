using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Chat;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.Tests.Sessions;

/// <summary>A chat that is summarized by itself, or with the button, and what it keeps of that.</summary>
public class ChatSummaryTests
{
    // A context of 4,000 starts a summary above 3,000 tokens, and the short form is used at once above 3,600. Big is
    // 2,900 tokens, at four characters each, so that it is only above 3,000 together with the system prompt.
    private const int Size = 4000;
    private static readonly string Big = new('x', 11_600);

    private MemoryChatStore _store = null!;
    private TestChats _chats = null!;
    private LiveChat _chat = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new MemoryChatStore();
        _chats = new TestChats(_store);
        _chats.Settings = new AppSettings(new ServerSettings("http://localhost/v1", ContextSize: Size));
        _chat = _chats.Manager.Create();
    }

    [TearDown]
    public async Task TearDown() => await _chats.DisposeAsync();

    // By itself.

    [Test]
    public async Task FullChat_IsSummarizedAtTheStartOfTheNextTurn()
    {
        _chats.Llm.EnqueueText(Big).EnqueueText("The summary").EnqueueText("hello");
        await _chat.SendAsync("one");
        var before = _chat.ContextTokens;

        await _chat.SendAsync("two");

        var summary = _chats.Llm.Requests[1];
        var after = _chats.Llm.Requests[2].Messages;
        Assert.Multiple(() =>
        {
            Assert.That(Describe(_chat.Turns[1]), Is.EqualTo(new[] { "summary: The summary", "text: hello" }));
            Assert.That(_chat.Turns[1].Status, Is.EqualTo(TurnStatus.Completed));
            // The request before it, and the new message with the text joined to it.
            Assert.That(summary.Messages.Take(2), Is.EqualTo(_chats.Llm.Requests[0].Messages));
            Assert.That(Describe(summary)[1..^1], Is.EqualTo(new[] { "User: one", $"Assistant: {Big}" }));
            Assert.That(summary.Messages[^1].Content, Is.EqualTo($"two\n\n{ContextSummarizer.Request}"));
            Assert.That(summary.Tools, Is.Not.Empty);
            Assert.That(after, Has.Count.EqualTo(2));
            Assert.That(after[1].Content, Is.EqualTo(
                $"{HistoryCut.SummaryHeading}\n\nThe summary\n\n[Added by the app:\n"
                + $"- You can write in: {Slashes(_chat.ScratchFolder)}\n"
                + $"- Commands run in: {_chats.Shells.Resolve(null).Name}]\n\n"
                + $"{HistoryCut.TurnMessageHeading}\n\ntwo"));
            Assert.That(_chat.ContextTokens, Is.LessThan(before / 2));
        });
    }

    [Test]
    public async Task FullChat_IsSummarizedInTheMiddleOfATurn_AndSavedWithTheSummary()
    {
        var violations = new List<string>();
        _chat.Changed += () =>
        {
            SavedChat saved;
            try
            {
                saved = _chats.Store.ReadChat(_chat.Id);
            }
            catch (FileNotFoundException)
            {
                // Not saved yet.
                return;
            }
            var isSummarized = saved.Messages[1].Content.StartsWith(HistoryCut.SummaryHeading, StringComparison.Ordinal);
            var summaries = saved.Turns.SelectMany(turn => turn.Items).OfType<SavedSummary>().Count();
            if (isSummarized != (summaries == 1)) violations.Add($"{summaries} summaries, summarized: {isSummarized}");
        };
        ScriptBigCall();
        _chats.Llm.EnqueueText("The summary").EnqueueToolCall("c2", "read_file", "{}").EnqueueText("done");

        await _chat.SendAsync("go");

        var after = _chats.Llm.Requests[2].Messages;
        Assert.Multiple(() =>
        {
            Assert.That(Describe(_chat.Turns[0]), Is.EqualTo(new[]
            {
                $"text: {Big}", "read_file Succeeded: read_file ok", "summary: The summary",
                "read_file Succeeded: read_file ok", "text: done",
            }));
            // Joined to the newest result.
            Assert.That(_chats.Llm.Requests[1].Messages[^1].Content,
                Is.EqualTo($"read_file ok\n\n{ContextSummarizer.Request}"));
            Assert.That(after, Has.Count.EqualTo(2));
            Assert.That(after[1].Content, Does.EndWith($"]\n\n{HistoryCut.TurnMessageHeading}\n\ngo"));
            Assert.That(Describe(_chats.Llm.Requests[3])[2..],
                Is.EqualTo(new[] { "Assistant: ", "Tool: read_file ok" }));
            Assert.That(violations, Is.Empty);
            Assert.That(_store.ChatJson(_chat.Id), Does.Contain("\"kind\": \"summary\""));
        });

        // After a restart, the summary is still there, and the model has it.
        _chats.Reload();
        var loaded = await _chats.OpenAsync(_chat.Id);
        Assert.That(Describe(loaded.Turns[0]), Is.EqualTo(Describe(_chat.Turns[0])));
        _chats.Llm.EnqueueText("ok");
        await loaded.SendAsync("next");
        Assert.That(Describe(_chats.Llm.Requests[^1])[1..], Is.EqualTo(new[]
        {
            $"User: {after[1].Content}", "Assistant: ", "Tool: read_file ok", "Assistant: done", "User: next",
        }));
    }

    [Test]
    public async Task RefusedRequest_IsSummarizedAndSentOnceMore()
    {
        // As a server that doesn't say how large its context is.
        _chats.Settings = new AppSettings(new ServerSettings("http://localhost/v1"));
        _chats.Llm.EnqueueText(Big).EnqueueFailing(new ContextFullException("full"))
            .EnqueueText("The summary").EnqueueText("hello");
        await _chat.SendAsync("one");

        await _chat.SendAsync("two");

        Assert.That(Describe(_chat.Turns[1]), Is.EqualTo(new[] { "summary: The summary", "text: hello" }));
        Assert.That(_chats.Llm.Requests[3].Messages[1].Content, Does.StartWith(HistoryCut.SummaryHeading));
    }

    [Test]
    public async Task FailedSummary_CanBeTriedAgain()
    {
        _chats.Llm.EnqueueText(Big).EnqueueToolCall("s1", "read_file", "{}").EnqueueToolCall("s2", "read_file", "{}");
        await _chat.SendAsync("one");

        await _chat.SendAsync("two");

        var saved = _chats.Store.ReadChat(_chat.Id);
        Assert.Multiple(() =>
        {
            Assert.That(_chat.Turns[1].Status, Is.EqualTo(TurnStatus.Failed));
            Assert.That(_chat.Turns[1].Error, Is.EqualTo(
                $"{SummaryFailedException.Heading} The model called a tool instead of writing it."));
            Assert.That(_chat.Turns[1].Items, Is.Empty);
            Assert.That(_chats.Tool.Invocations, Is.Empty);
            Assert.That(saved.Messages.Select(message => message.Content), Is.EqualTo(new[]
            {
                saved.Messages[0].Content, "one", Big, "two",
            }));
            Assert.That(_chat.CanContinue, Is.True);
        });

        _chats.Llm.EnqueueText("The summary").EnqueueText("hello");
        await _chat.ContinueAsync();

        Assert.That(Describe(_chat.Turns[1]), Is.EqualTo(new[] { "summary: The summary", "text: hello" }));
        Assert.That(_chats.Llm.Requests[^1].Messages[1].Content, Does.EndWith("]\n\ntwo"));
    }

    [Test]
    public async Task Limit_DoesNotCountTheSummary()
    {
        _chats.Settings = _chats.Settings with { MaxRoundTrips = 3 };
        ScriptBigCall();
        _chats.Llm.EnqueueText("The summary").EnqueueToolCall("c2", "read_file", "{}")
            .EnqueueToolCall("c3", "read_file", "{}").EnqueueText("done");

        await _chat.SendAsync("go");

        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.RoundTripLimitReached));
        Assert.That(_chats.Llm.Requests, Has.Count.EqualTo(4));
        Assert.That(_chats.Tool.Invocations, Has.Count.EqualTo(3));

        await _chat.ContinueAsync();

        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Completed));
        Assert.That(Describe(_chat.Turns[0])[^2..], Is.EqualTo(new[] { "read_file Succeeded: read_file ok", "text: done" }));
    }

    [Test]
    public async Task SwitchOff_FailsWithWhatToDo_AndTheButtonStillHelps()
    {
        _chats.Settings = _chats.Settings with { SummarizesLongChats = false };
        _chats.Llm.EnqueueText(Big).EnqueueFailing(new ContextFullException("Too long."));
        await _chat.SendAsync("one");

        await _chat.SendAsync("two");

        Assert.That(_chat.Turns[1].Error, Is.EqualTo($"{ErrorText.ContextFullAdvice} Too long."));
        Assert.That(_chats.Llm.Requests, Has.Count.EqualTo(2));

        _chats.Llm.EnqueueText("The summary").EnqueueText("hello");
        Assert.That(await _chat.SummarizeAsync(), Is.Null);
        await _chat.ContinueAsync();

        Assert.That(Describe(_chat.Turns[1]), Is.EqualTo(new[] { "summary: The summary", "text: hello" }));
    }

    // With the button.

    [TestCase(TurnStatus.Completed)]
    [TestCase(TurnStatus.Stopped)]
    [TestCase(TurnStatus.Failed)]
    [TestCase(TurnStatus.RoundTripLimitReached)]
    public async Task Button_SummarizesAfterATurn_AndTheChatGoesOn(TurnStatus status)
    {
        Assert.That(_chat.CanSummarize, Is.False, "Before the first message");
        _chats.Llm.EnqueueText("a");
        await _chat.SendAsync("one");
        Assert.That(_chat.CanSummarize, Is.True, "After the first reply");
        Task sending;
        switch (status)
        {
            case TurnStatus.Completed:
                _chats.Llm.EnqueueText("b");
                sending = _chat.SendAsync("two");
                break;
            case TurnStatus.Stopped:
                _chats.Llm.EnqueueHanging(new LlmContentDelta("b"));
                sending = _chat.SendAsync("two");
                await UntilAsync(() => _chat.Turns[1].LastItem is AssistantTextItem);
                _chat.Stop();
                break;
            case TurnStatus.Failed:
                _chats.Llm.EnqueueFailing(new HttpRequestException("gone"));
                sending = _chat.SendAsync("two");
                break;
            default:
                _chats.Settings = _chats.Settings with { MaxRoundTrips = 1 };
                _chats.Llm.EnqueueToolCall("c1", "read_file", "{}");
                sending = _chat.SendAsync("two");
                break;
        }
        await sending;
        Assert.That(_chat.Turns[1].Status, Is.EqualTo(status));
        var items = Describe(_chat.Turns[1]);
        var canContinue = _chat.CanContinue;
        Assert.That(_chat.CanSummarize, Is.True);
        _chats.Llm.EnqueueHanging(new LlmContentDelta("The "));

        var summarizing = _chat.SummarizeAsync();

        Assert.That(_chat.IsRunning, Is.True);
        Assert.That(_chat.CanSummarize, Is.False);
        await UntilAsync(() => _chat.Turns[1].IsSummarizing && _chat.Turns[1].LastItem is SummaryItem { Text: "The " });
        Assert.That(_chat.Turns[1].Status, Is.EqualTo(status));
        _chat.Stop();
        Assert.That(await summarizing, Is.Null);
        Assert.That(Describe(_chat.Turns[1]), Is.EqualTo(items));
        Assert.That(_chat.CanSummarize, Is.True);

        _chats.Llm.EnqueueText("The summary");
        Assert.That(await _chat.SummarizeAsync(), Is.Null);

        var request = _chats.Llm.Requests[^1].Messages;
        var messages = _chats.Store.ReadChat(_chat.Id).Messages;
        Assert.Multiple(() =>
        {
            Assert.That(Describe(_chat.Turns[1]), Is.EqualTo(items.Append("summary: The summary")));
            Assert.That(_chat.Turns[1].Status, Is.EqualTo(status));
            Assert.That(_chat.CanContinue, Is.EqualTo(canContinue));
            Assert.That(_chat.IsRunning, Is.False);
            Assert.That(_chat.CanSummarize, Is.False);
            Assert.That(request[^1].Content, Does.EndWith(ContextSummarizer.Request));
            Assert.That(request[1].Content, Is.EqualTo("one"));
            Assert.That(messages[1].Content, Does.StartWith(HistoryCut.SummaryHeading));
            Assert.That(messages, Has.Count.EqualTo(2));
            // Only a turn that can go on is still worked on.
            Assert.That(messages[1].Content.EndsWith($"{HistoryCut.TurnMessageHeading}\n\ntwo", StringComparison.Ordinal),
                Is.EqualTo(canContinue));
            Assert.That(_chats.Store.ReadChat(_chat.Id).Turns[1].Items[^1], Is.EqualTo(new SavedSummary("The summary")));
        });

        if (canContinue)
        {
            _chats.Llm.EnqueueText("continued");
            await _chat.ContinueAsync();
            Assert.That(_chats.Llm.Requests[^1].Messages.Skip(1).First().Content, Is.EqualTo(messages[1].Content));
        }
        _chats.Llm.EnqueueText("ok");
        await _chat.SendAsync("next");
        if (canContinue)
        {
            Assert.That(_chats.Llm.Requests[^1].Messages[1].Content, Is.EqualTo(messages[1].Content));
            Assert.That(_chats.Llm.Requests[^1].Messages[^1].Content, Is.EqualTo("next"));
        }
        else
        {
            // Joined to the summary, so that there are never two user messages in a row.
            Assert.That(Describe(_chats.Llm.Requests[^1])[1..],
                Is.EqualTo(new[] { $"User: {messages[1].Content}\n\nnext" }));
        }
        Assert.That(_chat.Turns[^1].Status, Is.EqualTo(TurnStatus.Completed));
    }

    [Test]
    public async Task Button_Error_IsReturnedAndChangesNothing()
    {
        await SendTwoAsync();
        var before = _chats.Store.ReadChat(_chat.Id);
        _chats.Llm.EnqueueFailing(new HttpRequestException("gone"), new LlmContentDelta("The "));

        Assert.That(await _chat.SummarizeAsync(), Is.EqualTo("gone"));

        var after = _chats.Store.ReadChat(_chat.Id);
        Assert.That(Describe(_chat.Turns[1]), Is.EqualTo(new[] { "text: b" }));
        Assert.That(after.Messages, Is.EqualTo(before.Messages));
        Assert.That(_chat.CanSummarize, Is.True);

        _chats.Llm.EnqueueToolCall("s1", "read_file", "{}").EnqueueToolCall("s2", "read_file", "{}");
        Assert.That(await _chat.SummarizeAsync(),
            Is.EqualTo($"{SummaryFailedException.Heading} The model called a tool instead of writing it."));
        Assert.That(Describe(_chat.Turns[1]), Is.EqualTo(new[] { "text: b" }));
    }

    [Test]
    public async Task Button_WithoutAServer_SaysSo()
    {
        await SendTwoAsync();
        _chats.Settings = new AppSettings();

        Assert.That(await _chat.SummarizeAsync(), Does.StartWith("There is no server"));
        Assert.That(_chat.IsRunning, Is.False);
    }

    [Test]
    public async Task Button_DuringATurn_DoesNothing()
    {
        await SendTwoAsync();
        _chats.Llm.EnqueueHanging();
        var sending = _chat.SendAsync("three");
        await UntilAsync(() => _chats.Llm.Requests.Count == 3);

        Assert.That(_chat.CanSummarize, Is.False);
        Assert.That(await _chat.SummarizeAsync(), Is.Null);

        _chat.Stop();
        await sending;
        Assert.That(_chats.Llm.Requests, Has.Count.EqualTo(3));
    }

    [Test]
    public async Task Button_WhenTheAppCloses_LeavesTheChatAsItWas()
    {
        await SendTwoAsync();
        var before = _chats.Store.ReadChat(_chat.Id);
        _chats.Llm.EnqueueHanging(new LlmContentDelta("The "));
        var summarizing = _chat.SummarizeAsync();
        await UntilAsync(() => _chat.Turns[1].IsSummarizing);

        await _chats.Manager.StopAllAsync();

        Assert.That(await summarizing, Is.Null);
        _chats.Reload();
        var loaded = await _chats.OpenAsync(_chat.Id);
        Assert.That(Describe(loaded.Turns[1]), Is.EqualTo(new[] { "text: b" }));
        Assert.That(_chats.Store.ReadChat(_chat.Id).Messages, Is.EqualTo(before.Messages));
        Assert.That(loaded.CanSummarize, Is.True);
    }

    [Test]
    public async Task ChatFromBefore_CanBeSummarized()
    {
        _chats.Llm.EnqueueText("ok");
        await _chat.SendAsync("hi");
        _store.WriteChat(_chat.Id, ChatStore.DeserializeChat("""
            {
              "schemaVersion": 1,
              "messages": [
                { "role": "system", "content": "sys" }, { "role": "user", "content": "one" },
                { "role": "assistant", "content": "a" }, { "role": "user", "content": "two" },
                { "role": "assistant", "content": "b" }
              ],
              "turns": [
                { "userMessage": "one", "status": "completed", "items": [{ "kind": "text", "text": "a" }] },
                { "userMessage": "two", "status": "completed", "items": [{ "kind": "text", "text": "b" }] }
              ]
            }
            """, _ => null));
        _chats.Reload();
        var loaded = await _chats.OpenAsync(_chat.Id);
        Assert.That(loaded.CanSummarize, Is.True);
        _chats.Llm.EnqueueText("The summary").EnqueueText("ok");

        Assert.That(await loaded.SummarizeAsync(), Is.Null);
        await loaded.SendAsync("three");

        var request = _chats.Llm.Requests[^1].Messages;
        Assert.That(request, Has.Count.EqualTo(2));
        Assert.That(request[1].Content, Does.StartWith(HistoryCut.SummaryHeading).And.EndWith("]\n\nthree"));
        Assert.That(request[1].Content, Does.Not.Contain(HistoryCut.TurnMessageHeading));
        Assert.That(Describe(loaded.Turns[1]), Is.EqualTo(new[] { "text: b", "summary: The summary" }));
    }

    /// <summary>Has the model reply with <see cref="Big"/> and a call, in one reply.</summary>
    private void ScriptBigCall() =>
        _chats.Llm.Enqueue(new ScriptedReply([new LlmContentDelta(Big)], [new LlmToolCallRequest("c1", "read_file", "{}")]));

    /// <summary>Sends "one" and "two", to which the model replies "a" and "b".</summary>
    private async Task SendTwoAsync()
    {
        _chats.Llm.EnqueueText("a").EnqueueText("b");
        await _chat.SendAsync("one");
        await _chat.SendAsync("two");
    }

    private static string Slashes(string path) => path.Replace(Path.DirectorySeparatorChar, '/');
}
