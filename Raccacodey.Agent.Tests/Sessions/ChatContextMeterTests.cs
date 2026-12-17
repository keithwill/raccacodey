using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;

namespace Raccacodey.Agent.Tests.Sessions;

/// <summary>The meter on its own. <see cref="ContextSizeAnswersTests"/> has the rules for the answers, and
/// <see cref="LiveChatTests"/> how a chat asks in its runs.</summary>
public class ChatContextMeterTests
{
    private static readonly ServerSettings First = new("http://first/v1");
    private static readonly ServerSettings Second = new("http://second/v1");

    private readonly Lock _gate = new();
    private Dictionary<ServerSettings, TaskCompletionSource<int?>> _answers = [];
    private ServerSettings? _server;
    private int _changes;

    [SetUp]
    public void SetUp()
    {
        _answers = [];
        _server = First;
        _changes = 0;
    }

    [Test]
    public void ItCountsTheMessages()
    {
        var meter = CreateMeter();
        var session = new ChatSession("You help.");
        session.AppendUser("Hello there.");

        meter.Count(session);
        var tokens = meter.Tokens;
        meter.Count(null);

        Assert.Multiple(() =>
        {
            Assert.That(tokens, Is.EqualTo(session.CountInputTokens([])).And.GreaterThan(0));
            Assert.That(meter.Tokens, Is.Zero);
        });
    }

    [Test]
    public void ItAsksWithoutWaiting()
    {
        var meter = CreateMeter();

        meter.StartRun(First);

        Assert.Multiple(() =>
        {
            Assert.That(_answers.Keys, Is.EquivalentTo(new[] { First }));
            Assert.That(meter.MaxTokens, Is.Null);
            Assert.That(_changes, Is.Zero);
        });
    }

    [Test]
    public void AKeptAnswerCountsAndRaisesChanged()
    {
        var meter = CreateMeter();
        meter.StartRun(First);

        _answers[First].SetResult(32768);

        Assert.Multiple(() =>
        {
            Assert.That(meter.MaxTokens, Is.EqualTo(32768));
            Assert.That(_changes, Is.EqualTo(1));
        });
    }

    [Test]
    public void TheRunsServerCountsUntilTheRunEnds()
    {
        var meter = CreateMeter();
        meter.StartRun(First);
        _answers[First].SetResult(32768);

        _server = Second with { ContextSize = 8000 };
        var duringRun = meter.MaxTokens;
        meter.EndRun();

        Assert.Multiple(() =>
        {
            Assert.That(duringRun, Is.EqualTo(32768));
            Assert.That(meter.MaxTokens, Is.EqualTo(8000));
        });
    }

    [Test]
    public void AnAnswerOfAServerNoLongerAskedIsDropped()
    {
        var meter = CreateMeter();
        meter.StartRun(First);
        meter.EndRun();
        _server = Second;
        meter.StartRun(Second);

        _answers[First].SetResult(32768);

        Assert.Multiple(() =>
        {
            Assert.That(meter.MaxTokens, Is.Null);
            Assert.That(_changes, Is.Zero);
        });
    }

    private ChatContextMeter CreateMeter() => new(
        _gate, [], () => _server,
        // Without asynchronous continuations, so that an answer is kept before SetResult returns.
        server => (_answers[server] = new TaskCompletionSource<int?>()).Task,
        () => _changes++);
}
