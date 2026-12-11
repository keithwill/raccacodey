using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Tests.Tools;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Tests.Chat;

public class AgentLoopTests
{
    private static readonly ToolContext Context = TestToolContext.Create(Path.GetTempPath());

    private ChatSession _session = null!;
    private FakeChatCompletionClient _llm = null!;
    private StubTool _tool = null!;
    private AgentLoop _loop = null!;
    private int _maxRoundTrips;

    [SetUp]
    public void SetUp()
    {
        _session = new ChatSession("sys");
        _llm = new FakeChatCompletionClient();
        _tool = new StubTool("read_file");
        _maxRoundTrips = 10;
        _loop = new AgentLoop(_session, _llm, new ToolSet([_tool]), Context, () => _maxRoundTrips);
    }

    [Test]
    public async Task PlainReply_EndsTheTurnAfterOneRequest()
    {
        _llm.EnqueueText("hello there");

        var events = await CollectAsync(_loop.RunTurnAsync("hi"));

        Assert.Multiple(() =>
        {
            Assert.That(events.OfType<AssistantTokenEvent>().Single().Delta, Is.EqualTo("hello there"));
            Assert.That(events.OfType<AssistantMessageEvent>().Single().Content, Is.EqualTo("hello there"));
            Assert.That(events[^1], Is.EqualTo(new TurnCompleteEvent(TurnCompletionReason.AssistantReply)));
            Assert.That(_llm.Requests, Has.Count.EqualTo(1));
            Assert.That(_llm.Requests[0].Tools.Single().Name, Is.EqualTo("read_file"));
            Assert.That(History(), Is.EqualTo(new[] { "System: sys", "User: hi", "Assistant: hello there" }));
        });
    }

    [Test]
    public async Task ToolCall_RunsTheToolAndSendsTheResult()
    {
        _llm.EnqueueToolCall("call_1", "read_file", """{"path":"x"}""");
        _llm.EnqueueText("done");

        var events = await CollectAsync(_loop.RunTurnAsync("read x"));

        Assert.Multiple(() =>
        {
            Assert.That(_tool.Invocations, Has.Count.EqualTo(1));
            Assert.That(_tool.Invocations[0].Arguments.GetProperty("path").GetString(), Is.EqualTo("x"));
            Assert.That(_tool.Invocations[0].Context, Is.SameAs(Context));
            Assert.That(ToolEvents(events), Is.EqualTo(new ChatStreamEvent[]
            {
                new ToolCallStartedEvent("call_1", "read_file", """{"path":"x"}"""),
                new ToolCallResultEvent("call_1", "read_file", IsError: false, "read_file ok"),
            }));
            Assert.That(events[^1], Is.EqualTo(new TurnCompleteEvent(TurnCompletionReason.AssistantReply)));
            Assert.That(History(), Is.EqualTo(new[]
            {
                "System: sys", "User: read x", "Assistant: ", "Tool call_1: read_file ok", "Assistant: done",
            }));
            Assert.That(_llm.Requests[1].Messages, Is.EqualTo(_session.Messages.SkipLast(1)));
        });
    }

    [Test]
    public async Task PassesOnReasoningAndUsageInOrder()
    {
        _llm.Enqueue(new ScriptedReply(
            [new LlmReasoningDelta("hmm"), LlmReasoningClose.Instance, new LlmContentDelta("yes"), new LlmUsageUpdate(10, 2, 5)]));

        var events = await CollectAsync(_loop.RunTurnAsync("hi"));

        Assert.That(events.Where(ev => ev is not AssistantMessageEvent), Is.EqualTo(new ChatStreamEvent[]
        {
            ModelRequestStartedEvent.Instance,
            new ReasoningTokenEvent("hmm"),
            ReasoningCompleteEvent.Instance,
            new AssistantTokenEvent("yes"),
            new UsageUpdateEvent(10, 2, 5),
            new TurnCompleteEvent(TurnCompletionReason.AssistantReply),
        }));
        Assert.That(History()[^1], Is.EqualTo("Assistant: yes"));
        // The 10 tokens were for the request, and the reply of 3 characters came after it.
        Assert.That(_session.CountInputTokens([]), Is.EqualTo(11));
    }

    [Test]
    public async Task MessageIsInTheHistoryBeforeAnyEventIsRead()
    {
        _llm.EnqueueText("hello");

        var turn = _loop.RunTurnAsync("hi");

        Assert.That(History(), Is.EqualTo(new[] { "System: sys", "User: hi" }));
        await CollectAsync(turn);
    }

    [Test]
    public async Task ResultIsInTheHistoryWhenItsEventIsRaised()
    {
        _llm.EnqueueToolCall("c1", "read_file", "{}");
        _llm.EnqueueText("done");

        await foreach (var ev in _loop.RunTurnAsync("go"))
        {
            if (ev is ToolCallResultEvent)
                Assert.That(History()[^1], Is.EqualTo("Tool c1: read_file ok"));
        }
    }

    [Test]
    public async Task RoundTripLimit_EndsTheTurn_AndContinuingResumesIt()
    {
        _maxRoundTrips = 3;
        EnqueueToolCalls(5);
        _llm.EnqueueText("all done");

        var events = await CollectAsync(_loop.RunTurnAsync("loop"));

        Assert.That(events[^1], Is.EqualTo(new TurnCompleteEvent(TurnCompletionReason.RoundTripLimitReached)));
        Assert.That(_llm.Requests, Has.Count.EqualTo(3));
        var before = History();

        // As many again, so this just gets to the end.
        var resumed = await CollectAsync(_loop.ContinueTurnAsync());

        Assert.That(resumed[^1], Is.EqualTo(new TurnCompleteEvent(TurnCompletionReason.AssistantReply)));
        Assert.That(_llm.Requests, Has.Count.EqualTo(6));
        Assert.That(History(), Is.EqualTo(before.Concat(
            ["Assistant: ", "Tool c3: read_file ok", "Assistant: ", "Tool c4: read_file ok", "Assistant: all done"])));
    }

    [TestCase(5, 5)]
    [TestCase(3, 3)]
    // Lower than what the turn has made already.
    [TestCase(1, 2)]
    public async Task RoundTripLimit_ThatChangesDuringATurn_CountsAtOnce(int changed, int expectedRequests)
    {
        _maxRoundTrips = 4;
        EnqueueToolCalls(8);

        var events = new List<ChatStreamEvent>();
        await foreach (var ev in _loop.RunTurnAsync("loop"))
        {
            events.Add(ev);
            if (ev is ToolCallResultEvent { CallId: "c1" }) _maxRoundTrips = changed;
        }

        Assert.That(events[^1], Is.EqualTo(new TurnCompleteEvent(TurnCompletionReason.RoundTripLimitReached)));
        Assert.That(_llm.Requests, Has.Count.EqualTo(expectedRequests));
    }

    [Test]
    public async Task UnknownTool_HasAFailedCardAndTheTurnGoesOn()
    {
        _llm.EnqueueToolCall("c1", "does_not_exist", "{}");
        _llm.EnqueueText("ok");

        var events = await CollectAsync(_loop.RunTurnAsync("call ghost"));

        Assert.That(ToolEvents(events), Is.EqualTo(new ChatStreamEvent[]
        {
            new ToolCallStartedEvent("c1", "does_not_exist", "{}"),
            new ToolCallResultEvent("c1", "does_not_exist", IsError: true, "Unknown tool 'does_not_exist'."),
        }));
        Assert.That(History(), Does.Contain("Tool c1: Unknown tool 'does_not_exist'."));
        Assert.That(events[^1], Is.EqualTo(new TurnCompleteEvent(TurnCompletionReason.AssistantReply)));
    }

    [Test]
    public async Task InvalidJson_HasAFailedCardAndIsNotSentBack()
    {
        _llm.EnqueueToolCall("c1", "read_file", "{not json");
        _llm.EnqueueText("ok");

        var events = await CollectAsync(_loop.RunTurnAsync("malformed"));

        var tool = ToolEvents(events);
        var result = (ToolCallResultEvent)tool[1];
        Assert.Multiple(() =>
        {
            Assert.That(tool[0], Is.EqualTo(new ToolCallStartedEvent("c1", "read_file", "{not json")));
            Assert.That(result.IsError, Is.True);
            Assert.That(result.Content, Does.StartWith("Invalid JSON arguments: "));
            Assert.That(_tool.Invocations, Is.Empty);

            var sent = _llm.Requests[1].Messages;
            Assert.That(sent[^2].ToolCalls!.Single(), Is.EqualTo(new ChatToolCall("c1", "read_file", "{}")));
            Assert.That(sent[^1].Content, Is.EqualTo(result.Content));
        });
    }

    [TestCase("")]
    [TestCase(" \n")]
    public async Task BlankArguments_AreAnEmptyObject(string arguments)
    {
        _llm.EnqueueToolCall("c1", "read_file", arguments);
        _llm.EnqueueText("ok");

        await CollectAsync(_loop.RunTurnAsync("go"));

        Assert.That(_tool.Invocations.Single().Arguments.GetRawText(), Is.EqualTo("{}"));
    }

    [Test]
    public async Task ToolThatThrows_GivesAnErrorResult()
    {
        _tool.Responder = _ => throw new InvalidOperationException("boom");
        _llm.EnqueueToolCall("c1", "read_file", "{}");
        _llm.EnqueueText("noted");

        var events = await CollectAsync(_loop.RunTurnAsync("crash"));

        var result = events.OfType<ToolCallResultEvent>().Single();
        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.Contain("boom"));
    }

    [Test]
    public async Task ToolThatTimesOutByItself_GivesAnErrorResult()
    {
        _tool.Responder = _ => throw new TaskCanceledException("too slow");
        _llm.EnqueueToolCall("c1", "read_file", "{}");
        _llm.EnqueueText("noted");

        var events = await CollectAsync(_loop.RunTurnAsync("slow"));

        Assert.That(events.OfType<ToolCallResultEvent>().Single().IsError, Is.True);
        Assert.That(events[^1], Is.InstanceOf<TurnCompleteEvent>());
    }

    [Test]
    public async Task StoppedDuringAReply_KeepsWhatWasSaid()
    {
        _llm.EnqueueHanging(new LlmReasoningDelta("hmm"), LlmReasoningClose.Instance,
            new LlmContentDelta("The answer"), new LlmContentDelta(" is"));
        _llm.EnqueueText("42");

        await StopAtAsync(token => _loop.RunTurnAsync("what is it?", cancellationToken: token),
            ev => ev is AssistantTokenEvent { Delta: " is" });

        string[] kept = ["System: sys", "User: what is it?", "Assistant: The answer is"];
        Assert.That(History(), Is.EqualTo(kept));

        await CollectAsync(_loop.RunTurnAsync("go on"));

        Assert.That(Describe(_llm.Requests[1].Messages), Is.EqualTo(kept.Append("User: go on")));
    }

    [Test]
    public async Task StoppedWhileTheServerIsSilent_KeepsWhatWasSaid()
    {
        _llm.EnqueueHanging(new LlmContentDelta("The answer"));
        using var stop = new CancellationTokenSource();

        await using var events = _loop.RunTurnAsync("hi", cancellationToken: stop.Token).GetAsyncEnumerator();
        while (await events.MoveNextAsync() && events.Current is not AssistantTokenEvent) { }
        var next = events.MoveNextAsync().AsTask();
        await stop.CancelAsync();

        Assert.That(async () => await next, Throws.InstanceOf<OperationCanceledException>());
        Assert.That(History()[^1], Is.EqualTo("Assistant: The answer"));
    }

    [Test]
    public async Task StoppedBeforeAnyText_AddsNothing()
    {
        _llm.EnqueueHanging(new LlmReasoningDelta("hmm"));

        await StopAtAsync(token => _loop.RunTurnAsync("hi", cancellationToken: token),
            ev => ev is ReasoningTokenEvent);

        Assert.That(History(), Is.EqualTo(new[] { "System: sys", "User: hi" }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task StoppedDuringAToolCall_EveryCallHasAResultInTheNextRequest(bool continues)
    {
        var finishes = true;
        _tool.Responder = async token =>
        {
            if (!finishes) await Task.Delay(Timeout.Infinite, token);
            finishes = false;
            return ToolResult.Ok("first");
        };
        _llm.EnqueueToolCalls(
            new LlmToolCallRequest("c1", "read_file", "{}"),
            new LlmToolCallRequest("c2", "read_file", "{}"),
            new LlmToolCallRequest("c3", "read_file", "{}"));
        _llm.EnqueueText("ok");
        using var stop = new CancellationTokenSource();

        await using (var events = _loop.RunTurnAsync("read three", cancellationToken: stop.Token).GetAsyncEnumerator())
        {
            while (await events.MoveNextAsync() && events.Current is not ToolCallStartedEvent { CallId: "c2" }) { }
            var next = events.MoveNextAsync().AsTask();
            await stop.CancelAsync();
            Assert.That(async () => await next, Throws.InstanceOf<OperationCanceledException>());
        }

        Assert.That(_tool.Invocations, Has.Count.EqualTo(2));

        var resumed = await CollectAsync(continues ? _loop.ContinueTurnAsync() : _loop.RunTurnAsync("again"));

        List<string> expected =
        [
            "System: sys", "User: read three", "Assistant: ", "Tool c1: first",
            "Tool c2: Stopped by the user before this finished.",
            "Tool c3: Stopped by the user before this finished.",
        ];
        if (!continues) expected.Add("User: again");
        Assert.That(Describe(_llm.Requests[1].Messages), Is.EqualTo(expected));
        Assert.That(resumed[^1], Is.EqualTo(new TurnCompleteEvent(TurnCompletionReason.AssistantReply)));
    }

    [Test]
    public async Task ServerFailurePartway_AddsNothing_SoTheRequestCanBeRepeated()
    {
        _llm.EnqueueToolCall("c1", "read_file", "{}");
        _llm.EnqueueFailing(new HttpRequestException("server went away"), new LlmContentDelta("The ans"));
        _llm.EnqueueText("The answer");
        var events = new List<ChatStreamEvent>();

        Assert.That(async () => await CollectAsync(_loop.RunTurnAsync("hi"), events),
            Throws.InstanceOf<HttpRequestException>().With.Message.EqualTo("server went away"));
        Assert.That(events[^1], Is.EqualTo(new AssistantTokenEvent("The ans")));
        Assert.That(History()[^1], Is.EqualTo("Tool c1: read_file ok"));

        await CollectAsync(_loop.ContinueTurnAsync());

        Assert.That(_llm.Requests[2].Messages, Is.EqualTo(_llm.Requests[1].Messages));
        Assert.That(History()[^1], Is.EqualTo("Assistant: The answer"));
    }

    // Pausing.

    [TestCase("nothing")]
    [TestCase("reasoning")]
    [TestCase("text")]
    public async Task PauseDuringARequest_DropsTheReplyAndSendsTheRequestAgain(string reply)
    {
        LlmStreamEvent[] streamed = reply switch
        {
            "nothing" => [],
            "reasoning" => [new LlmReasoningDelta("hm")],
            _ => [new LlmReasoningDelta("hm"), LlmReasoningClose.Instance, new LlmContentDelta("The ans")],
        };
        var pause = MakeLoopWithPause();
        // The request counts once.
        _maxRoundTrips = 1;
        _llm.EnqueueHanging(streamed).EnqueueText("The answer");

        await using var events = _loop.RunTurnAsync("hi").GetAsyncEnumerator();
        for (var i = 0; i <= streamed.Length; i++) Assert.That(await events.MoveNextAsync(), Is.True);
        var next = events.MoveNextAsync().AsTask();
        pause.Pause();
        Assert.That(await next, Is.True);
        Assert.That(events.Current, Is.EqualTo(ReplyDroppedEvent.Instance));

        next = events.MoveNextAsync().AsTask();
        Assert.That(next.IsCompleted, Is.False);
        Assert.That(History(), Is.EqualTo(new[] { "System: sys", "User: hi" }));
        Assert.That(_llm.Requests, Has.Count.EqualTo(1));

        pause.Resume();
        Assert.That(await next, Is.True);
        Assert.That(events.Current, Is.EqualTo(ModelRequestStartedEvent.Instance));
        while (await events.MoveNextAsync() && events.Current is not TurnCompleteEvent) { }

        Assert.That(events.Current, Is.EqualTo(new TurnCompleteEvent(TurnCompletionReason.AssistantReply)));
        Assert.That(_llm.Requests[1].Messages, Is.EqualTo(_llm.Requests[0].Messages));
        Assert.That(History(), Is.EqualTo(new[] { "System: sys", "User: hi", "Assistant: The answer" }));
    }

    [Test]
    public async Task PauseDuringATool_LetsItEndAndWaitsBeforeTheNext()
    {
        var pause = MakeLoopWithPause();
        var first = new TaskCompletionSource<ToolResult>();
        _tool.Responder = _ => _tool.Invocations.Count == 1 ? first.Task : Task.FromResult(ToolResult.Ok("second"));
        _llm.EnqueueToolCalls(
            new LlmToolCallRequest("c1", "read_file", "{}"), new LlmToolCallRequest("c2", "read_file", "{}"));
        _llm.EnqueueText("ok");

        await using var events = _loop.RunTurnAsync("hi").GetAsyncEnumerator();
        while (await events.MoveNextAsync() && events.Current is not ToolCallStartedEvent) { }
        var next = events.MoveNextAsync().AsTask();
        pause.Pause();
        first.SetResult(ToolResult.Ok("first"));
        Assert.That(await next, Is.True);
        Assert.That(events.Current, Is.EqualTo(new ToolCallResultEvent("c1", "read_file", false, "first")));

        next = events.MoveNextAsync().AsTask();
        Assert.That(next.IsCompleted, Is.False);
        pause.Resume();
        Assert.That(await next, Is.True);
        Assert.That(events.Current, Is.EqualTo(new ToolCallStartedEvent("c2", "read_file", "{}")));
        while (await events.MoveNextAsync()) { }

        Assert.That(History()[3..], Is.EqualTo(new[] { "Tool c1: first", "Tool c2: second", "Assistant: ok" }));
    }

    [Test]
    public async Task StopDuringAPause_EndsTheTurn()
    {
        var pause = MakeLoopWithPause();
        using var stop = new CancellationTokenSource();
        pause.Pause();

        await using var events = _loop.RunTurnAsync("hi", cancellationToken: stop.Token).GetAsyncEnumerator();
        var next = events.MoveNextAsync().AsTask();
        Assert.That(next.IsCompleted, Is.False);
        await stop.CancelAsync();

        Assert.That(async () => await next, Throws.InstanceOf<OperationCanceledException>());
        Assert.That(_llm.Requests, Is.Empty);
    }

    [Test]
    public async Task ToolThatEndsTheCallsOfItsReply_GivesTheLaterOnesAnError()
    {
        _tool.Responder = _ => Task.FromResult(ToolResult.Ok("first") with { ErrorForLaterCalls = "Not now." });
        _llm.EnqueueToolCalls(
            new LlmToolCallRequest("c1", "read_file", "{}"), new LlmToolCallRequest("c2", "read_file", "{}"),
            new LlmToolCallRequest("c3", "unknown", "{}"));
        _llm.EnqueueToolCall("c4", "read_file", "{}").EnqueueText("ok");

        var events = await CollectAsync(_loop.RunTurnAsync("hi"));

        Assert.That(events.OfType<ToolCallResultEvent>(), Is.EqualTo(new[]
        {
            new ToolCallResultEvent("c1", "read_file", false, "first"),
            new ToolCallResultEvent("c2", "read_file", true, "Not now."),
            new ToolCallResultEvent("c3", "unknown", true, "Not now."),
            new ToolCallResultEvent("c4", "read_file", false, "first"),
        }));
        Assert.That(_tool.Invocations, Has.Count.EqualTo(2));
        Assert.That(History()[3..6], Is.EqualTo(new[] { "Tool c1: first", "Tool c2: Not now.", "Tool c3: Not now." }));
    }

    private LoopPause MakeLoopWithPause()
    {
        var pause = new LoopPause();
        _loop = new AgentLoop(_session, _llm, new ToolSet([_tool]), Context, () => _maxRoundTrips, pause);
        return pause;
    }

    /// <summary>Reads the turn's events, stopping it at the first that matches.</summary>
    private static async Task StopAtAsync(
        Func<CancellationToken, IAsyncEnumerable<ChatStreamEvent>> run, Func<ChatStreamEvent, bool> stopAt)
    {
        using var stop = new CancellationTokenSource();
        try
        {
            await foreach (var ev in run(stop.Token))
                if (stopAt(ev)) await stop.CancelAsync();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        Assert.Fail("The turn wasn't stopped.");
    }

    private static async Task<List<ChatStreamEvent>> CollectAsync(
        IAsyncEnumerable<ChatStreamEvent> events, List<ChatStreamEvent>? into = null)
    {
        into ??= [];
        await foreach (var ev in events) into.Add(ev);
        return into;
    }

    private static List<ChatStreamEvent> ToolEvents(IEnumerable<ChatStreamEvent> events) =>
        events.Where(ev => ev is ToolCallStartedEvent or ToolCallResultEvent).ToList();

    private void EnqueueToolCalls(int count)
    {
        for (var i = 0; i < count; i++) _llm.EnqueueToolCall($"c{i}", "read_file", "{}");
    }

    private List<string> History() => Describe(_session.Messages);

    private static List<string> Describe(IEnumerable<ChatMessage> messages) =>
        messages.Select(message => message.ToolCallId is null
            ? $"{message.Role}: {message.Content}"
            : $"{message.Role} {message.ToolCallId}: {message.Content}").ToList();
}
