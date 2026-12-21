using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Chat;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.Tests.Sessions;

/// <summary>The reasoning effort of a chat, and what the <see cref="ChatManager"/> keeps of the servers' answers about
/// theirs. SubagentSummaryTests has that of a subagent.</summary>
public class ChatReasoningEffortTests
{
    private static readonly ServerSettings Server = new("http://localhost/v1", Model: "one");

    private MemoryChatStore _store = null!;
    private TestChats _chats = null!;
    private LiveChat _chat = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new MemoryChatStore();
        _chats = new TestChats(_store);
        Use(Server);
        _chat = _chats.Manager.Create();
    }

    [TearDown]
    public async Task TearDown() => await _chats.DisposeAsync();

    [Test]
    public async Task TheChatsLevelWinsOverTheSettings()
    {
        await SendAsync();
        Use(Server with { ReasoningEffort = "high" });
        await SendAsync();
        _chat.SetReasoningEffort("low");
        await SendAsync();
        _chat.SetReasoningEffort(" ");
        await SendAsync();

        Assert.That(LevelsUsed(), Is.EqualTo(new[] { null, "high", "low", "high" }));
        Assert.That(_chat.ReasoningEffort, Is.Null);
    }

    [Test]
    public async Task ALevelIsOnlyForItsChat()
    {
        _chat.SetReasoningEffort("low");
        _chat = _chats.Manager.Create();
        await SendAsync();

        Assert.That(LevelsUsed(), Is.EqualTo(new string?[] { null }));
    }

    [TestCase("http://localhost/v1", "two")]
    [TestCase("http://localhost/v1", null)]
    [TestCase("http://other/v1", "one")]
    public async Task AnotherModelOrServer_PutsItAtDefault_AndTheOldOneBringsItBack(string url, string? model)
    {
        _chat.SetReasoningEffort("low");
        Use(new ServerSettings(url, Model: model, ReasoningEffort: "high"));
        Assert.That(_chat.ReasoningEffort, Is.Null);
        await SendAsync();
        // Default is what it already has here, so this takes nothing away.
        _chat.SetReasoningEffort(null);

        // Neither of these makes it another model.
        Use(Server with { ApiKey = "sk-new", ContextSize = 9000 });
        Assert.That(_chat.ReasoningEffort, Is.EqualTo("low"));
        await SendAsync();

        Assert.That(LevelsUsed(), Is.EqualTo(new[] { "high", "low" }));
    }

    [Test]
    public async Task ItSurvivesAReload()
    {
        // Chosen before the first message, which is when nothing is saved yet.
        _chat.SetReasoningEffort("low");
        Assert.That(_store.SessionJson(_chat.Id), Is.Null);
        await SendAsync();
        Assert.That(await ReloadAsync(), Is.EqualTo("low"));

        // Saved at once.
        _chat.SetReasoningEffort("max");
        Assert.That(await ReloadAsync(), Is.EqualTo("max"));
        await SendAsync();
        Assert.That(LevelsUsed(), Is.EqualTo(new[] { "low", "max" }));

        _chat.SetReasoningEffort(null);
        Assert.That(await ReloadAsync(), Is.Null);
        Assert.That(_store.SessionJson(_chat.Id), Does.Not.Contain("reasoningEffort"));

        async Task<string?> ReloadAsync()
        {
            _chats.Reload();
            _chat = await _chats.OpenAsync(_chat.Id);
            return _chat.ReasoningEffort;
        }
    }

    [Test]
    public async Task AChangeDuringARun_CountsFromTheNextOne()
    {
        var gate = new TaskCompletionSource();
        _chats.Llm.Enqueue(new ScriptedReply([new LlmContentDelta("a")], Gate: gate.Task));
        _chat.SetReasoningEffort("low");

        var sending = _chat.SendAsync("hi");
        // At once, so the run may not have got to the server yet.
        _chat.SetReasoningEffort("high");
        Assert.That(_chat.ReasoningEffort, Is.EqualTo("high"));
        gate.SetResult();
        await sending;
        await SendAsync();

        Assert.That(LevelsUsed(), Is.EqualTo(new[] { "low", "high" }));
    }

    [Test]
    public async Task TryAgain_UsesTheNewLevel()
    {
        _chats.Llm.EnqueueFailing(new HttpRequestException("Unsupported level")).EnqueueText("ok");
        _chat.SetReasoningEffort("max");
        await _chat.SendAsync("hi");
        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Failed));

        _chat.SetReasoningEffort("high");
        await _chat.ContinueAsync();

        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Completed));
        Assert.That(LevelsUsed(), Is.EqualTo(new[] { "max", "high" }));
    }

    [Test]
    public async Task ASummaryWithinATurn_UsesTheLevelOfTheRun()
    {
        // As in ChatSummaryTests, so that the second message starts a summary.
        Use(Server with { ContextSize = 4000 });
        _chats.Llm.EnqueueText(new string('x', 11_600)).EnqueueText("The summary").EnqueueText("ok");
        _chat.SetReasoningEffort("low");
        await _chat.SendAsync("one");
        _chat.SetReasoningEffort("high");
        await _chat.SendAsync("two");

        Assert.That(Describe(_chat.Turns[1]), Is.EqualTo(new[] { "summary: The summary", "text: ok" }));
        // One client for each run, also for its summary.
        Assert.That(LevelsUsed(), Is.EqualTo(new[] { "low", "high" }));
    }

    [Test]
    public async Task TheSummaryButton_UsesTheLevelOfTheChat()
    {
        await SendAsync();
        await SendAsync();
        _chats.Llm.EnqueueText("The summary");
        _chat.SetReasoningEffort("low");

        var summarizing = _chat.SummarizeAsync();
        _chat.SetReasoningEffort("high");

        Assert.That(await summarizing, Is.Null);
        Assert.That(LevelsUsed(), Is.EqualTo(new[] { null, null, "low" }));
    }

    [Test]
    public void WithoutAServer_ThereIsNoLevelToChoose()
    {
        _chats.Settings = new AppSettings();
        _chat.SetReasoningEffort("low");
        Assert.That(_chat.ReasoningEffort, Is.Null);

        Use(Server);
        Assert.That(_chat.ReasoningEffort, Is.Null);
    }

    [Test]
    public void AChangeIsRaised()
    {
        var raised = 0;
        _chat.Changed += () => raised++;
        _chat.SetReasoningEffort("low");
        Assert.That(raised, Is.EqualTo(1));
    }

    [Test]
    public async Task ServersAreAskedEveryTime_AndTheLastAnswerIsKeptForEachModel()
    {
        ReasoningLevels first = new(["low"]), second = new(["high"]);
        var answer = first;
        _chats.Levels = _ => Task.FromResult<ReasoningLevels?>(answer);
        var manager = _chats.Manager;
        Assert.That(manager.TryGetReasoningLevels(Server, out _), Is.False);

        Assert.That(await manager.AskReasoningLevelsAsync(Server), Is.SameAs(first));
        Assert.That(Kept(Server with { ReasoningEffort = "low", ContextSize = 9000 }), Is.SameAs(first));
        Assert.That(manager.TryGetReasoningLevels(Server with { Model = "two" }, out _), Is.False);

        answer = second;
        Assert.That(await manager.AskReasoningLevelsAsync(Server), Is.SameAs(second));
        Assert.That(Kept(Server), Is.SameAs(second));

        // That it doesn't say is an answer too.
        answer = null;
        Assert.That(await manager.AskReasoningLevelsAsync(Server), Is.Null);
        Assert.That(Kept(Server), Is.Null);
    }

    [Test]
    public async Task ALateAnswerAboutLevels_DoesNotReplaceANewerOne()
    {
        TaskCompletionSource<ReasoningLevels?> slow = new(), quick = new();
        var answers = new Queue<Task<ReasoningLevels?>>([slow.Task, quick.Task]);
        _chats.Levels = _ => answers.Dequeue();
        var late = _chats.Manager.AskReasoningLevelsAsync(Server);
        var newer = _chats.Manager.AskReasoningLevelsAsync(Server);
        ReasoningLevels old = new(["low"]), current = new(["high"]);

        quick.SetResult(current);
        await newer;
        slow.SetResult(old);

        Assert.That(await late, Is.SameAs(current));
        Assert.That(Kept(Server), Is.SameAs(current));
    }

    private void Use(ServerSettings server) => _chats.Settings = new AppSettings(server);

    private async Task SendAsync()
    {
        _chats.Llm.EnqueueText("ok");
        await _chat.SendAsync("hi");
    }

    /// <summary>The level of each run, in order.</summary>
    private string?[] LevelsUsed() => [.. _chats.ServersUsed.Select(server => server.ReasoningEffort)];

    private ReasoningLevels? Kept(ServerSettings server)
    {
        Assert.That(_chats.Manager.TryGetReasoningLevels(server, out var levels), Is.True);
        return levels;
    }
}
