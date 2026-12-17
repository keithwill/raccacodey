using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Subagents;

/// <summary>How a subagent ends with files it changed, a stop during a question about a write, and a stop of one that
/// has ended, which waits to see that nothing happens. The unit tests of the same name have the rest.</summary>
public class SubagentEndTests : SubagentTests
{
    // Stop.

    [Test]
    public async Task StopOfTheSubagent_DuringAQuestionAboutAWrite_LetsTheMainModelGoOn()
    {
        var sending = await StartAsync(isQuestion: true);

        Chat.StopSubagent(SubTurn);
        await sending;

        Assert.That(Card.State, Is.EqualTo(ToolCallState.Failed));
        Assert.That(Card.Result, Is.EqualTo(StoppedResult));
        Assert.That(Main.Requests[1].Messages[^1].Content, Is.EqualTo(Card.Result));
        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.Completed));
        AssertStoppedDuringTheQuestion();
        Assert.That(await SendAsync("next"), Is.EqualTo("next"), "It knows already");
    }

    [Test]
    public async Task StopOfTheTurn_DuringAQuestionAboutAWrite_LeavesANoteForTheNextMessage()
    {
        var sending = await StartAsync(isQuestion: true);

        Chat.Stop();
        await sending;

        Assert.That(Chat.Turns[0].Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(Card.State, Is.EqualTo(ToolCallState.Failed));
        Assert.That(Main.Requests, Has.Count.EqualTo(1));
        AssertStoppedDuringTheQuestion();

        // Also after a restart.
        Chats.Reload();
        var loaded = await Chats.OpenAsync(Chat.Id);
        Assert.That(await SendAsync("next", loaded), Is.EqualTo($"{StoppedNote}\nnext"));
        Assert.That(await SendAsync("more", loaded), Is.EqualTo("more"));
    }

    [Test]
    public async Task StopOfASubagentThatHasEnded_DoesNothing()
    {
        CallResult("one");
        await RunAsync();
        var first = SubTurn;
        Sub.EnqueueHanging(new LlmContentDelta("Let me"));
        ScriptRun();
        var sending = Chat.SendAsync("again");
        await UntilAsync(() => Sub.Requests.Count == 2);

        Chat.StopSubagent(first);
        await Task.Delay(50);

        Assert.That(first.Status, Is.EqualTo(TurnStatus.Completed));
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Running));
        Chat.StopSubagent(SubTurn);
        await sending;
        Assert.That(Card.Result, Is.EqualTo(StoppedResult));
    }

    // The files.

    [Test]
    public async Task ChangedFiles_ComeAfterTheResult()
    {
        Chats.Settings = Chats.Settings with { Permissions = new PermissionSettings() };
        Write("src/a.txt", "one");
        Write("src/a.txt", "two");
        Write("b.txt", "new");
        Write(Path.Combine(Chat.ScratchFolder, "c.txt"), "scratch");
        CallResult();

        await RunAsync();

        Assert.That(Card.Result, Is.EqualTo("It is there.\n[The subagent changed these files: src/a.txt, b.txt]"));
        Assert.That(Card.State, Is.EqualTo(ToolCallState.Succeeded));
        Assert.That(Chat.Turns[0].ChangedFiles, Has.Count.EqualTo(2));
        Assert.That((await Chat.UndoAsync(Chat.Turns[0], [])).IsUndone, Is.True);
        Assert.That(File.Exists(Path.Combine(Work.Path, "b.txt")), Is.False);
    }

    [Test]
    public async Task ChangedFiles_ComeAfterAnErrorToo()
    {
        Write("a.txt", "one");
        Sub.EnqueueText("Done.").EnqueueText("Really.");

        await RunAsync();

        Assert.That(Card.Result, Does.EndWith("was:\nReally.\n[The subagent changed these files: a.txt]"));
    }

    [Test]
    public async Task ChangedFiles_AreInTheResultAfterAStopOfTheSubagent()
    {
        Write("a.txt", "one");
        var sending = await StartAsync();

        Chat.StopSubagent(SubTurn);
        await sending;

        Assert.That(Card.Result, Is.EqualTo($"{StoppedResult}\n[The subagent changed these files: a.txt]"));
    }

    [Test]
    public async Task ChangedFiles_AreInTheNoteAfterAStopOfTheTurn()
    {
        Write("a.txt", "one");
        var sending = await StartAsync();

        Chat.Stop();
        await sending;

        Assert.That(await SendAsync("next"),
            Is.EqualTo($"{StoppedNote}[Note: The subagent changed these files: a.txt]\n\nnext"));
        Assert.That(await SendAsync("more"), Is.EqualTo("more"));
    }

    // The app ends.

    [Test]
    public async Task SubagentThatWasWorkingWhenTheAppEnded_IsInANoteOnce()
    {
        Write("a.txt", "one");
        await StartAsync();

        Chats.Reload();
        var loaded = await Chats.OpenAsync(Chat.Id);
        var subagent = loaded.Turns[0].Items.OfType<ToolCallItem>().Single().Subagent!;
        Assert.That(subagent.Status, Is.EqualTo(TurnStatus.Failed));
        Assert.That(Describe(subagent)[0], Does.StartWith("write_file Succeeded"));
        // Saves the notes, but not the chat.
        loaded.Rename("other");
        Assert.That(Chats.Store.ReadSession(Chat.Id).Notes, Has.Count.EqualTo(2));
        Assert.That(Chats.Store.ReadChat(Chat.Id).Turns[0].Items.OfType<SavedToolCall>().Single().Subagent!.Status,
            Is.EqualTo(TurnStatus.Running));

        Chats.Reload();
        loaded = await Chats.OpenAsync(Chat.Id);
        Assert.That(await SendAsync("next", loaded),
            Is.EqualTo($"{StoppedNote}[Note: The subagent changed these files: a.txt]\n\nnext"));

        Chats.Reload();
        loaded = await Chats.OpenAsync(Chat.Id);
        Assert.That(await SendAsync("more", loaded), Is.EqualTo("more"));
        Assert.That(Chats.Store.ReadSession(Chat.Id).Notes, Is.Null);
    }

    private void Write(string path, string content) => Call(Sub, "write_file", new { path, content });

    /// <summary>Sends a message, and waits until the subagent is waiting for its tool, or for a question about a
    /// write outside its folders. What is already in its script comes first.</summary>
    private async Task<Task> StartAsync(bool isQuestion = false)
    {
        MakeToolHang();
        if (isQuestion) Write(Path.Combine(Outside.Path, "a.txt"), "new");
        else Sub.EnqueueToolCall("s", "read_file", "{}");
        ScriptRun();
        var sending = Chat.SendAsync("hi");
        await UntilAsync(() => isQuestion ? Chat.Question is not null : Chats.Tool.Invocations.Count == 1);
        Assert.That(sending.IsCompleted, Is.False);
        return sending;
    }

    private void AssertStoppedDuringTheQuestion()
    {
        Assert.That(SubTurn.Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(SubTurn.Activity, Is.EqualTo(TurnActivity.Idle));
        Assert.That(SubCalls.Select(call => call.State), Has.None.EqualTo(ToolCallState.Pending));
        Assert.That(Sub.Requests, Has.Count.EqualTo(1));
        Assert.That(Chat.Question, Is.Null);
        Assert.That(Chat.IsRunning, Is.False);
        Assert.That(File.Exists(Path.Combine(Outside.Path, "a.txt")), Is.False);
    }
}
