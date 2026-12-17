using System.Text.Json;
using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Tests.Sessions;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Sessions;

/// <summary>Turns with the work of a subagent in them.</summary>
public class ChatSubagentTests
{
    private TestChats _chats = null!;

    [SetUp]
    public void SetUp() => _chats = DiskChats.Create();

    [TearDown]
    public async Task TearDown() => await _chats.DisposeAsync();

    [Test]
    public async Task Subagent_SurvivesASaveAndLoad()
    {
        var change = new FileChange(Path.Combine(_chats.Paths.Root, "a.txt"), null, "abc", IsFinished: true);
        ChatTurn completed = MakeSubagent(change), stopped = MakeSubagent(), failed = MakeSubagent();
        completed.Complete(TurnCompletionReason.AssistantReply);
        stopped.Stop();
        failed.Fail("gone");
        ChatTurn?[] subagents = [completed, stopped, failed, null];
        var chat = _chats.Manager.Create();
        // Saved with the result of each call.
        _chats.Tool.Responder = _ =>
        {
            ((ToolCallItem)chat.Turns[0].Items[^1]).Subagent = subagents[_chats.Tool.Invocations.Count - 1];
            return Task.FromResult(ToolResult.Ok("result"));
        };
        _chats.Llm
            .EnqueueToolCalls([.. subagents.Select((_, i) => new LlmToolCallRequest($"c{i}", "read_file", "{}"))])
            .EnqueueText("ok");
        await chat.SendAsync("hi");

        _chats.Reload();
        var loaded = (await _chats.OpenAsync(chat.Id)).Turns.Single();

        Assert.That(Describe(loaded), Is.EqualTo(Describe(chat.Turns[0])));
        var calls = loaded.Items.OfType<ToolCallItem>().ToList();
        Assert.That(calls.Select(call => call.Subagent?.Status),
            Is.EqualTo(new TurnStatus?[] { TurnStatus.Completed, TurnStatus.Stopped, TurnStatus.Failed, null }));
        Assert.That(calls[2].Subagent!.Error, Is.EqualTo("gone"));
        for (var i = 0; i < 3; i++)
        {
            Assert.That(calls[i].Subagent!.UserMessage, Is.EqualTo("Find it.\nThen say where."));
            Assert.That(Describe(calls[i].Subagent!), Is.EqualTo(Describe(subagents[i]!)));
        }
        Assert.That(calls[0].Subagent!.Items.OfType<ToolCallItem>().First().Change, Is.EqualTo(change));
        Assert.That(loaded.ChangedFiles, Is.EqualTo(new[] { change.Path }));

        using var file = JsonDocument.Parse(File.ReadAllText(_chats.Paths.ChatFile(chat.Id)));
        var items = file.RootElement.GetProperty("turns")[0].GetProperty("items");
        Assert.That(items[0].GetProperty("subagent").GetProperty("status").GetString(), Is.EqualTo("completed"));
        Assert.That(items[3].TryGetProperty("subagent", out _), Is.False);
    }

    [Test]
    public async Task SubagentThatWasRunningWhenTheAppEnded_IsInterrupted()
    {
        _chats.Tool.Responder = async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return ToolResult.Ok("never");
        };
        _chats.Llm.EnqueueToolCall("c1", "read_file", "{}");
        var chat = _chats.Manager.Create();
        _ = chat.SendAsync("hi");
        await UntilAsync(() => _chats.Tool.Invocations.Count == 1);
        var call = (ToolCallItem)chat.Turns[0].Items.Single();
        call.Subagent = MakeSubagent();
        // The chat doesn't know this subagent, so it doesn't save the chat for it.
        _chats.Store.WriteChat(chat.Id, _chats.Store.ReadChat(chat.Id) with { Turns = [SavedTurn.From(chat.Turns[0])] });

        _chats.Reload();
        var loaded = (await _chats.OpenAsync(chat.Id)).Turns.Single();

        Assert.Multiple(() =>
        {
            Assert.That(call.Subagent.Status, Is.EqualTo(TurnStatus.Running));
            Assert.That(loaded.Status, Is.EqualTo(TurnStatus.Failed));
            var loadedCall = (ToolCallItem)loaded.Items.Single();
            Assert.That(loadedCall.State, Is.EqualTo(ToolCallState.Failed));
            var subagent = loadedCall.Subagent!;
            Assert.That(subagent.Status, Is.EqualTo(TurnStatus.Failed));
            Assert.That(subagent.Error, Is.EqualTo(SavedTurn.InterruptedError));
            Assert.That(subagent.Activity, Is.EqualTo(TurnActivity.Idle));
            Assert.That(Describe(subagent), Is.EqualTo(new[]
            {
                "reasoning: hm", "text: Let me look.", "grep Succeeded: found",
                $"run_command Failed: {SavedTurn.InterruptedError}",
            }));
        });
    }

    [Test]
    public async Task ChatFromBeforeSubagents_LoadsAsBefore()
    {
        _chats.Llm.EnqueueText("ok");
        var chat = _chats.Manager.Create();
        await chat.SendAsync("hi");
        var path = Path.Combine(_chats.Paths.Root, "a.txt");
        File.WriteAllText(_chats.Paths.ChatFile(chat.Id), $$"""
            {
              "schemaVersion": 1,
              "messages": [{ "role": "system", "content": "" }, { "role": "user", "content": "hi" }],
              "turns": [{
                "userMessage": "hi",
                "status": "completed",
                "items": [
                  { "kind": "reasoning", "text": "hm" },
                  {
                    "kind": "tool", "callId": "c1", "toolName": "write_file", "argumentsJson": "{}",
                    "state": "succeeded", "result": "Wrote it.",
                    "change": { "path": {{JsonSerializer.Serialize(path)}}, "copy": null, "after": "abc", "isFinished": true }
                  },
                  { "kind": "tool", "callId": "c2", "toolName": "grep", "argumentsJson": "{}", "state": "failed", "result": "No." },
                  { "kind": "text", "text": "Done." }
                ]
              }]
            }
            """);

        _chats.Reload();
        var turn = (await _chats.OpenAsync(chat.Id)).Turns.Single();

        Assert.That(turn.Status, Is.EqualTo(TurnStatus.Completed));
        Assert.That(Describe(turn),
            Is.EqualTo(new[] { "reasoning: hm", "write_file Succeeded: Wrote it.", "grep Failed: No.", "text: Done." }));
        Assert.That(turn.Items.OfType<ToolCallItem>().Select(call => call.Subagent), Is.All.Null);
        Assert.That(turn.ChangedFiles, Is.EqualTo(new[] { path }));
        Assert.That(turn.CanUndo, Is.True);
    }

    /// <summary>The turn of a subagent that is running a command.</summary>
    private static ChatTurn MakeSubagent(FileChange? change = null)
    {
        var turn = new ChatTurn("Find it.\nThen say where.");
        ChatStreamEvent[] events =
        [
            new ReasoningTokenEvent("hm"), ReasoningCompleteEvent.Instance, new AssistantTokenEvent("Let me look."),
            new AssistantMessageEvent("Let me look.", [new("s1", "grep", "{}"), new("s2", "run_command", "{}")]),
            new ToolCallStartedEvent("s1", "grep", "{}"), new ToolCallResultEvent("s1", "grep", IsError: false, "found"),
            new ToolCallStartedEvent("s2", "run_command", "{}"),
        ];
        foreach (var ev in events) ChatTurnApplier.Apply(turn, ev);
        turn.Items.OfType<ToolCallItem>().First().Change = change;
        return turn;
    }
}
