using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Tests.Tools;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Tests.Chat;

/// <summary>Summaries in the loop. The tool definitions count for about 18 tokens.</summary>
public class ContextSummarizerTests
{
    // 400 characters are 100 tokens, so that a context of 1,000 starts a summary above 750, and uses the short form at
    // once above 900.
    private const int Size = 1000;
    private static readonly string Hundred = new('x', 400);
    private static readonly ToolContext Context = TestToolContext.Create(Path.GetTempPath());
    private static readonly IReadOnlyList<string> Facts = ["Commands run in: PowerShell 7"];

    private ChatSession _session = null!;
    private FakeChatCompletionClient _llm = null!;
    private StubTool _tool = null!;
    private ToolSet _tools = null!;
    private LoopPause _pause = null!;
    private ContextSummarizer _summarizer = null!;
    private AgentLoop _loop = null!;
    private int? _size;
    private bool _isOn;
    private int _maxRoundTrips;

    [SetUp]
    public void SetUp()
    {
        _session = new ChatSession("sys");
        _llm = new FakeChatCompletionClient();
        _tool = new StubTool("read_file");
        _tools = new ToolSet([_tool]);
        _pause = new LoopPause();
        _size = Size;
        _isOn = true;
        // A summary or a request that is sent once more doesn't count.
        _maxRoundTrips = 1;
        _summarizer = new ContextSummarizer(() => _size, () => _isOn, () => "go", () => Facts);
        _loop = new AgentLoop(_session, _llm, _tools, Context, () => _maxRoundTrips, _pause, _summarizer);
    }

    // When.

    [Test]
    public async Task BelowTheShare_SendsTheRequestAsItIs()
    {
        AddPairs(3);
        _llm.EnqueueText("hello");

        var events = await CollectAsync(_loop.RunTurnAsync("go"));

        Assert.That(events, Has.None.InstanceOf<SummaryStartedEvent>());
        Assert.That(_llm.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task AboveTheShare_SummarizesBeforeTheRequest()
    {
        // 800 tokens and the tools.
        AddPairs(4);
        _llm.EnqueueText("The summary").EnqueueText("hello");

        var turn = _loop.RunTurnAsync("go");
        var before = _session.Messages.ToList();
        var events = await CollectAsync(turn);

        var summarized = HistoryCut.Replace(before, "The summary", Facts, "go");
        Assert.Multiple(() =>
        {
            Assert.That(events.Where(ev => ev is not AssistantMessageEvent), Is.EqualTo(new ChatStreamEvent[]
            {
                SummaryStartedEvent.Instance,
                new SummaryTokenEvent("The summary"),
                new SummaryCompleteEvent("The summary"),
                ModelRequestStartedEvent.Instance,
                new AssistantTokenEvent("hello"),
                new TurnCompleteEvent(TurnCompletionReason.AssistantReply),
            }));
            // The same messages and tools as the request would have had, and the text joined to the last of them.
            Assert.That(_llm.Requests[0].Messages, Is.EqualTo(WithRequest(before)));
            Assert.That(_llm.Requests[0].Tools, Is.EqualTo(_tools.Definitions));
            Assert.That(_llm.Requests[1].Messages, Is.EqualTo(summarized));
            Assert.That(_session.Messages, Is.EqualTo(summarized.Append(Reply("hello"))));
        });
    }

    [Test]
    public async Task TooLittleToGain_SendsTheRequestAsItIs()
    {
        // The system prompt is 800 tokens, and what is after it is too small to be worth it.
        UseSystemPrompt(string.Concat(Enumerable.Repeat(Hundred, 8)));
        _session.AppendUser("a");
        _session.AppendAssistant("b", []);
        _session.AppendUser("c");
        AddToolRound("c1", Hundred);
        var before = _session.Messages.ToList();
        _llm.EnqueueText("ok");

        var events = await CollectAsync(_loop.ContinueTurnAsync());

        Assert.That(events, Has.None.InstanceOf<SummaryStartedEvent>());
        Assert.That(_llm.Requests.Single().Messages, Is.EqualTo(before));
    }

    [Test]
    public async Task AboveTheShareForShortening_ShortensTheNewestResults()
    {
        // Of 10,000 tokens, the system prompt has 8,000, and the result 1,400, which is too little to summarize. The
        // result can only lose about 875.
        _size = 10_000;
        UseSystemPrompt(string.Concat(Enumerable.Repeat(Hundred, 80)));
        _session.AppendUser("c");
        AddToolRound("c1", string.Concat(Enumerable.Repeat(Hundred, 14)));
        _llm.EnqueueText("ok");

        var events = await CollectAsync(_loop.ContinueTurnAsync());

        var sent = _llm.Requests.Single().Messages;
        Assert.Multiple(() =>
        {
            Assert.That(events, Has.None.InstanceOf<SummaryStartedEvent>());
            Assert.That(sent[^1].Content, Is.EqualTo($"{new string('x', 2000)}\n{HistoryCut.ShortenedNote}"));
            Assert.That(_session.Messages.SkipLast(1), Is.EqualTo(sent));
        });
    }

    [Test]
    public async Task Switch_IsAskedBeforeEveryRequest()
    {
        _isOn = false;
        _maxRoundTrips = 2;
        AddPairs(4);
        _llm.EnqueueToolCall("c1", "read_file", "{}").EnqueueText("The summary").EnqueueText("done");

        await foreach (var ev in _loop.RunTurnAsync("go"))
            if (ev is ToolCallResultEvent) _isOn = true;

        Assert.Multiple(() =>
        {
            Assert.That(_llm.Requests, Has.Count.EqualTo(3));
            Assert.That(_llm.Requests[0].Messages, Has.Count.EqualTo(10));
            Assert.That(_llm.Requests[1].Messages[^1].Content, Does.EndWith(ContextSummarizer.Request));
            Assert.That(_llm.Requests[2].Messages[1].Content, Does.StartWith(HistoryCut.SummaryHeading));
        });
    }

    [Test]
    public async Task SwitchOff_NeverSummarizes()
    {
        _isOn = false;
        AddPairs(4);
        _llm.EnqueueFailing(new ContextFullException("full"));

        var events = new List<ChatStreamEvent>();
        Assert.That(async () => await CollectAsync(_loop.RunTurnAsync("go"), events),
            Throws.InstanceOf<ContextFullException>().With.Message.EqualTo("full"));
        Assert.That(events, Has.None.InstanceOf<SummaryStartedEvent>());
        Assert.That(events, Has.None.InstanceOf<ReplyDroppedEvent>());
        Assert.That(_llm.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task UnknownSize_DoesNotSummarizeBeforeARequest()
    {
        _size = null;
        AddPairs(10);
        _llm.EnqueueText("hello");

        var events = await CollectAsync(_loop.RunTurnAsync("go"));

        Assert.That(events, Has.None.InstanceOf<SummaryStartedEvent>());
        Assert.That(_llm.Requests, Has.Count.EqualTo(1));
    }

    [TestCase(2000)]
    [TestCase(null)]
    public async Task RefusedRequest_IsSummarizedAndSentOnceMore(int? size)
    {
        // Below 75% of either size, which is the count itself when it isn't known.
        _size = size;
        AddPairs(4);
        _llm.EnqueueFailing(new ContextFullException("full")).EnqueueText("The summary").EnqueueText("hello");

        var events = await CollectAsync(_loop.RunTurnAsync("go"));

        Assert.Multiple(() =>
        {
            Assert.That(events.Where(ev => ev is not AssistantMessageEvent), Is.EqualTo(new ChatStreamEvent[]
            {
                ModelRequestStartedEvent.Instance,
                ReplyDroppedEvent.Instance,
                SummaryStartedEvent.Instance,
                new SummaryTokenEvent("The summary"),
                new SummaryCompleteEvent("The summary"),
                ModelRequestStartedEvent.Instance,
                new AssistantTokenEvent("hello"),
                new TurnCompleteEvent(TurnCompletionReason.AssistantReply),
            }));
            Assert.That(_llm.Requests[2].Messages, Has.Count.EqualTo(2));
            Assert.That(_llm.Requests[2].Messages[1].Content, Does.StartWith(HistoryCut.SummaryHeading)
                .And.EndWith($"{HistoryCut.TurnMessageHeading}\n\ngo"));
            // Without a size, the count is the size, and it is above 90% of itself.
            Assert.That(_llm.Requests[1].Tools, size is null ? Is.Empty : Is.EqualTo(_tools.Definitions));
        });
    }

    [Test]
    public async Task RefusedRequest_WithoutASize_UsesTheCountOfTheLastRequestThatWorked()
    {
        _size = null;
        _maxRoundTrips = 2;
        AddPairs(2);
        _tool.Responder = _ => Task.FromResult(ToolResult.Ok(new string('y', 2400)));
        _llm.EnqueueToolCall("c1", "read_file", "{}")
            .EnqueueFailing(new ContextFullException("full"))
            .EnqueueText("The summary")
            .EnqueueText("done");

        await CollectAsync(_loop.RunTurnAsync("go"));

        // About 420 tokens worked, and the count of about 1,020 is above 90% of that, so the short form is used at
        // once. It would not be above 90% of itself.
        Assert.Multiple(() =>
        {
            Assert.That(_llm.Requests[2].Tools, Is.Empty);
            Assert.That(_llm.Requests[2].Messages.Single(m => m.Role == ChatRole.Tool).Content,
                Does.Contain($"y\n{HistoryCut.ShortenedNote}\n\n{ContextSummarizer.Request}"));
            Assert.That(_llm.Requests[3].Messages, Has.Count.EqualTo(2));
            Assert.That(_session.Messages[^1], Is.EqualTo(Reply("done")));
        });
    }

    [Test]
    public async Task ReplyCutOffByTheContext_IsDroppedAndSentOnceMore()
    {
        AddPairs(3);
        _llm.Enqueue(CutOffReply("The ans", 700, 250)).EnqueueText("The summary").EnqueueText("The answer");

        var events = await CollectAsync(_loop.RunTurnAsync("go"));

        Assert.Multiple(() =>
        {
            Assert.That(events.Where(ev => ev is not AssistantMessageEvent), Is.EqualTo(new ChatStreamEvent[]
            {
                ModelRequestStartedEvent.Instance,
                new AssistantTokenEvent("The ans"),
                new UsageUpdateEvent(700, 250, null),
                ReplyDroppedEvent.Instance,
                SummaryStartedEvent.Instance,
                new SummaryTokenEvent("The summary"),
                new SummaryCompleteEvent("The summary"),
                ModelRequestStartedEvent.Instance,
                new AssistantTokenEvent("The answer"),
                new TurnCompleteEvent(TurnCompletionReason.AssistantReply),
            }));
            Assert.That(_session.Messages.Select(m => m.Content), Has.None.EqualTo("The ans"));
            Assert.That(_session.Messages[^1], Is.EqualTo(Reply("The answer")));
        });
    }

    [Test]
    public async Task ReplyCutOffByALimitOfTheServer_IsKept()
    {
        AddPairs(3);
        _llm.Enqueue(CutOffReply("The ans", 700, 240));

        var events = await CollectAsync(_loop.RunTurnAsync("go"));

        Assert.That(events, Has.None.InstanceOf<ReplyDroppedEvent>());
        Assert.That(_llm.Requests, Has.Count.EqualTo(1));
        Assert.That(_session.Messages[^1], Is.EqualTo(Reply("The ans")));
    }

    [Test]
    public void RefusedAgainAfterASummary_FailsWithTheErrorOfTheServer()
    {
        AddPairs(4);
        _size = 2000;
        _llm.EnqueueFailing(new ContextFullException("full"))
            .EnqueueText("The summary")
            .EnqueueFailing(new ContextFullException("still full"));

        Assert.That(async () => await CollectAsync(_loop.RunTurnAsync("go")),
            Throws.InstanceOf<ContextFullException>().With.Message.EqualTo("still full"));
        Assert.That(_llm.Requests, Has.Count.EqualTo(3));
    }

    [Test]
    public async Task CutOffAgainAfterASummary_KeepsTheReply()
    {
        AddPairs(3);
        _llm.Enqueue(CutOffReply("The ans", 700, 250))
            .EnqueueText("The summary")
            .Enqueue(CutOffReply("Still cut", 700, 250));

        await CollectAsync(_loop.RunTurnAsync("go"));

        Assert.That(_llm.Requests, Has.Count.EqualTo(3));
        Assert.That(_session.Messages[^1], Is.EqualTo(Reply("Still cut")));
    }

    // The request.

    [Test]
    public async Task Request_IsJoinedToAToolResult()
    {
        // About 840 tokens.
        _session.AppendUser("a");
        for (var i = 0; i < 8; i++) AddToolRound($"c{i}", Hundred);
        var before = _session.Messages.ToList();
        _llm.EnqueueText("The summary").EnqueueText("ok");

        await CollectAsync(_loop.ContinueTurnAsync());

        Assert.Multiple(() =>
        {
            Assert.That(_llm.Requests[0].Messages, Is.EqualTo(WithRequest(before)));
            Assert.That(_llm.Requests[0].Messages[^1].Role, Is.EqualTo(ChatRole.Tool));
            Assert.That(_llm.Requests[0].Tools, Is.EqualTo(_tools.Definitions));
            Assert.That(_llm.Requests[1].Messages, Is.EqualTo(HistoryCut.Replace(before, "The summary", Facts, "go")));
        });
    }

    [Test]
    public async Task Request_IsAUserMessageOfItsOwnAfterAReply()
    {
        AddPairs(4);
        var before = _session.Messages.ToList();
        _llm.EnqueueText("The summary").EnqueueText("ok");

        await CollectAsync(_loop.ContinueTurnAsync());

        Assert.That(_llm.Requests[0].Messages,
            Is.EqualTo(before.Append(new ChatMessage(ChatRole.User, ContextSummarizer.Request))));
    }

    [TestCase("tool call")]
    [TestCase("no text")]
    [TestCase("context full")]
    public async Task FailedSummary_IsAskedForOnceMoreInTheShortForm(string failure)
    {
        AddPairs(4);
        _ = failure switch
        {
            "tool call" => _llm.Enqueue(new ScriptedReply(
                [new LlmContentDelta("Let me look."), LlmToolCallStreamStarted.Instance],
                [new LlmToolCallRequest("c1", "read_file", "{}")])),
            "no text" => _llm.EnqueueText(" \n"),
            _ => _llm.EnqueueFailing(new ContextFullException("full")),
        };
        _llm.EnqueueText("The summary").EnqueueText("hello");

        var turn = _loop.RunTurnAsync("go");
        var before = _session.Messages.ToList();
        var events = await CollectAsync(turn);

        Assert.Multiple(() =>
        {
            Assert.That(events.SkipWhile(ev => ev is not SummaryDroppedEvent).Take(4), Is.EqualTo(new ChatStreamEvent[]
            {
                SummaryDroppedEvent.Instance,
                SummaryStartedEvent.Instance,
                new SummaryTokenEvent("The summary"),
                new SummaryCompleteEvent("The summary"),
            }));
            Assert.That(events.OfType<SummaryStartedEvent>().Count(), Is.EqualTo(2));
            Assert.That(_tool.Invocations, Is.Empty);
            Assert.That(_llm.Requests[1].Messages, Is.EqualTo(WithRequest(HistoryCut.ShortForm(before, Size))));
            Assert.That(_llm.Requests[1].Messages[1].Content, Does.StartWith(HistoryCut.MissingRoundsLine));
            Assert.That(_llm.Requests[1].Tools, Is.Empty);
            Assert.That(_llm.Requests[2].Messages, Is.EqualTo(HistoryCut.Replace(before, "The summary", Facts, "go")));
        });
    }

    [Test]
    public async Task CountAboveTheShareForShortening_UsesTheShortFormAtOnce()
    {
        // 1,000 tokens, as after a change to a server with a smaller context.
        AddPairs(5);
        var before = _session.Messages.ToList();
        _llm.EnqueueText("The summary").EnqueueText("ok");

        var events = await CollectAsync(_loop.ContinueTurnAsync());

        Assert.Multiple(() =>
        {
            Assert.That(events.OfType<SummaryStartedEvent>().Count(), Is.EqualTo(1));
            Assert.That(_llm.Requests[0].Messages, Is.EqualTo(WithRequest(HistoryCut.ShortForm(before, Size))));
            Assert.That(_llm.Requests[0].Tools, Is.Empty);
        });
    }

    // The ends.

    [Test]
    public async Task BothFormsFailing_FailsTheTurn_AndKeepsTheHistory()
    {
        AddPairs(4);
        _llm.EnqueueText("").EnqueueFailing(new ContextFullException("still full"));

        var turn = _loop.RunTurnAsync("go");
        var before = _session.Messages.ToList();

        var thrown = Assert.ThrowsAsync<SummaryFailedException>(async () => await CollectAsync(turn));
        Assert.Multiple(() =>
        {
            Assert.That(thrown!.Message, Is.EqualTo("The chat couldn't be summarized. still full"));
            Assert.That(thrown.InnerException, Is.InstanceOf<ContextFullException>());
            Assert.That(_llm.Requests, Has.Count.EqualTo(2));
            Assert.That(_session.Messages, Is.EqualTo(before));
        });

        // Try again repeats it.
        _llm.EnqueueText("The summary").EnqueueText("hello");
        await CollectAsync(_loop.ContinueTurnAsync());
        Assert.That(_llm.Requests[2].Messages, Is.EqualTo(_llm.Requests[0].Messages));
    }

    [Test]
    public void BothFormsFailing_SaysWhy()
    {
        AddPairs(4);
        _llm.EnqueueText("").EnqueueToolCall("c1", "read_file", "{}");

        Assert.That(async () => await CollectAsync(_loop.RunTurnAsync("go")),
            Throws.InstanceOf<SummaryFailedException>().With.Message.EqualTo(
                "The chat couldn't be summarized. The model called a tool instead of writing it."));
    }

    [TestCase(typeof(IOException))]
    [TestCase(typeof(HttpRequestException))]
    public async Task LostConnection_FailsAtOnce(Type failure)
    {
        AddPairs(4);
        _llm.EnqueueFailing((Exception)Activator.CreateInstance(failure, "lost")!, new LlmContentDelta("The sum"));

        var turn = _loop.RunTurnAsync("go");
        var before = _session.Messages.ToList();

        Assert.That(async () => await CollectAsync(turn),
            Throws.TypeOf(failure));
        Assert.That(_llm.Requests, Has.Count.EqualTo(1));
        Assert.That(_session.Messages, Is.EqualTo(before));
    }

    [Test]
    public async Task StopDuringTheSummary_KeepsTheHistory()
    {
        AddPairs(4);
        _llm.EnqueueHanging(new LlmContentDelta("The sum"));
        using var stop = new CancellationTokenSource();

        var turn = _loop.RunTurnAsync("go", cancellationToken: stop.Token);
        var before = _session.Messages.ToList();
        await using var events = turn.GetAsyncEnumerator();
        while (await events.MoveNextAsync() && events.Current is not SummaryTokenEvent) { }
        var next = events.MoveNextAsync().AsTask();
        await stop.CancelAsync();

        Assert.That(async () => await next, Throws.InstanceOf<OperationCanceledException>());
        Assert.That(_session.Messages, Is.EqualTo(before));
    }

    [Test]
    public async Task PauseDuringTheSummary_DropsIt_AndAsksAgainAfterwards()
    {
        AddPairs(4);
        _llm.EnqueueHanging(new LlmContentDelta("The sum")).EnqueueText("The summary").EnqueueText("hello");

        var turn = _loop.RunTurnAsync("go");
        var before = _session.Messages.ToList();
        await using var events = turn.GetAsyncEnumerator();
        while (await events.MoveNextAsync() && events.Current is not SummaryTokenEvent) { }
        var next = events.MoveNextAsync().AsTask();
        _pause.Pause();
        Assert.That(await next, Is.True);
        Assert.That(events.Current, Is.EqualTo(SummaryDroppedEvent.Instance));

        next = events.MoveNextAsync().AsTask();
        Assert.That(next.IsCompleted, Is.False);
        Assert.That(_session.Messages, Is.EqualTo(before));
        Assert.That(_llm.Requests, Has.Count.EqualTo(1));

        _pause.Resume();
        Assert.That(await next, Is.True);
        Assert.That(events.Current, Is.EqualTo(SummaryStartedEvent.Instance));
        while (await events.MoveNextAsync() && events.Current is not TurnCompleteEvent) { }

        Assert.That(events.Current, Is.EqualTo(new TurnCompleteEvent(TurnCompletionReason.AssistantReply)));
        Assert.That(_llm.Requests[1].Messages, Is.EqualTo(_llm.Requests[0].Messages));
        Assert.That(_session.Messages, Is.EqualTo(HistoryCut.Replace(before, "The summary", Facts, "go")
            .Append(Reply("hello"))));
    }

    // Summarizing now.

    [Test]
    public async Task SummarizeNow_ReplacesEverything_AlsoWithTheSwitchOff()
    {
        _isOn = false;
        AddPairs(3);
        var before = _session.Messages.ToList();
        _llm.EnqueueText("The summary");

        var events = await CollectAsync(_summarizer.SummarizeNowAsync(_session, _llm, _tools.Definitions));

        Assert.That(events, Is.EqualTo(new ChatStreamEvent[]
        {
            SummaryStartedEvent.Instance, new SummaryTokenEvent("The summary"), new SummaryCompleteEvent("The summary"),
        }));
        Assert.That(_llm.Requests.Single().Messages, Is.EqualTo(WithRequest(before)));
        Assert.That(_llm.Requests.Single().Tools, Is.EqualTo(_tools.Definitions));
        Assert.That(_session.Messages, Is.EqualTo(HistoryCut.Replace(before, "The summary", Facts, "go")));
    }

    [Test]
    public async Task SummarizeNow_AboveTheShareForShortening_UsesTheShortFormAtOnce()
    {
        AddPairs(5);
        var before = _session.Messages.ToList();
        _llm.EnqueueText("The summary");

        await CollectAsync(_summarizer.SummarizeNowAsync(_session, _llm, _tools.Definitions));

        Assert.That(_llm.Requests.Single().Messages, Is.EqualTo(WithRequest(HistoryCut.ShortForm(before, Size))));
        Assert.That(_llm.Requests.Single().Tools, Is.Empty);
    }

    [Test]
    public async Task SummarizeNow_WithoutASize_TriesTheFullFormFirst()
    {
        // Nothing says that the context is full, although the count stands in for the size.
        _size = null;
        AddPairs(5);
        var before = _session.Messages.ToList();
        _llm.EnqueueText("The summary");

        await CollectAsync(_summarizer.SummarizeNowAsync(_session, _llm, _tools.Definitions));

        Assert.That(_llm.Requests.Single().Messages, Is.EqualTo(WithRequest(before)));
        Assert.That(_llm.Requests.Single().Tools, Is.EqualTo(_tools.Definitions));
    }

    [Test]
    public async Task SummarizeNow_WithTooLittle_DoesNothing()
    {
        _session.AppendUser("a");

        var events = await CollectAsync(_summarizer.SummarizeNowAsync(_session, _llm, _tools.Definitions));

        Assert.That(events, Is.Empty);
        Assert.That(_llm.Requests, Is.Empty);
    }

    /// <summary>Starts again with another system prompt.</summary>
    private void UseSystemPrompt(string systemPrompt)
    {
        _session = new ChatSession(systemPrompt);
        _loop = new AgentLoop(_session, _llm, _tools, Context, () => _maxRoundTrips, _pause, _summarizer);
    }

    private void AddPairs(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _session.AppendUser(Hundred);
            _session.AppendAssistant(Hundred, []);
        }
    }

    private void AddToolRound(string callId, string result)
    {
        _session.AppendAssistant("", [new LlmToolCallRequest(callId, "read_file", "{}")]);
        _session.AppendToolResult(callId, result);
    }

    private static ScriptedReply CutOffReply(string text, int promptTokens, int completionTokens) =>
        new([new LlmContentDelta(text), new LlmUsageUpdate(promptTokens, completionTokens)], FinishReason: "length");

    private static List<ChatMessage> WithRequest(IEnumerable<ChatMessage> messages)
    {
        List<ChatMessage> request = [.. messages];
        if (request[^1].Role == ChatRole.Assistant)
            request.Add(new ChatMessage(ChatRole.User, ContextSummarizer.Request));
        else
            request[^1] = request[^1] with { Content = $"{request[^1].Content}\n\n{ContextSummarizer.Request}" };
        return request;
    }

    private static ChatMessage Reply(string text) => new(ChatRole.Assistant, text);

    private static async Task<List<ChatStreamEvent>> CollectAsync(
        IAsyncEnumerable<ChatStreamEvent> events, List<ChatStreamEvent>? into = null)
    {
        into ??= [];
        await foreach (var ev in events) into.Add(ev);
        return into;
    }
}
