using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Chat;
using static Raccacodey.Agent.IntegrationTests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Subagents;

/// <summary>What the user is asked while a subagent works, and for whom the answers count.</summary>
public class SubagentPermissionTests : SubagentTests
{
    private static readonly string Wait = OperatingSystem.IsWindows() ? "findstr x" : "grep x";

    [Test]
    public async Task WriteQuestion_IsMarkedAndAnswered()
    {
        Write(Sub, Outside.Path, "a.txt");
        CallResult();
        ScriptRun();
        var sending = Chat.SendAsync("hi");

        var question = await QuestionAsync<WriteQuestion>();
        Assert.That(question.IsFromSubagent, Is.True);
        Assert.That(question.ToolName, Is.EqualTo("write_file"));
        Assert.That(SubTurn.Activity, Is.EqualTo(TurnActivity.WaitingForUser));
        await UntilAsync(() => Chats.Manager.Chats.Single() is { IsRunning: true, IsWaiting: true });
        question.Refuse();
        await sending;

        Assert.That(SubCalls[0].Result, Does.Contain("the user didn't allow it"));
        Assert.That(Card.Result, Is.EqualTo("It is there."));
        Assert.That(File.Exists(Path.Combine(Outside.Path, "a.txt")), Is.False);
    }

    [Test]
    public async Task EditQuestion_IsMarkedAndShowsTheChangeOfTheSubagent()
    {
        AskBeforeEdits();
        Work.WriteFile("a.txt", "old");
        Write(Sub, Work.Path, "a.txt");
        CallResult();
        ScriptRun();
        var sending = Chat.SendAsync("hi");

        var question = await QuestionAsync<EditQuestion>();
        Assert.That(question.IsFromSubagent, Is.True);
        Assert.That(question.Change, Is.EqualTo(new ProposedChange("old", "new", IsWholeFile: true, IsEveryMatch: false)));
        question.AllowOnce();
        await sending;

        Assert.That(File.ReadAllText(Path.Combine(Work.Path, "a.txt")), Is.EqualTo("new"));
        Assert.That(SubCalls[0].Change!.IsFinished, Is.True);
        Assert.That(Card.Change, Is.Null);
    }

    [Test]
    public async Task CommandQuestion_IsMarkedAndTheOutputIsOnTheCardOfTheCommand()
    {
        Call(Sub, "run_command", new { command = "mkdir a; echo made", prefixes = new[] { "mkdir" } });
        CallResult();
        ScriptRun();
        var sending = Chat.SendAsync("hi");

        var question = await QuestionAsync<CommandQuestion>();
        Assert.That(question.IsFromSubagent, Is.True);
        Assert.That(question.ToolName, Is.EqualTo("run_command"));
        Assert.That(question.WorkingDirectory, Is.EqualTo(Work.Path));
        Assert.That(Directory.Exists(Path.Combine(Work.Path, "a")), Is.False);
        question.RunOnce();
        await sending;

        Assert.That(SubCalls[0].Result, Does.StartWith("Exit code: 0\n").And.Contains("made"));
        Assert.That(Directory.Exists(Path.Combine(Work.Path, "a")), Is.True);
        Assert.That(SubCalls[0].LiveOutput, Does.Contain("made"));
        Assert.That(Card.LiveOutput, Is.Empty);
    }

    [Test]
    public async Task StartProcessQuestion_IsMarked()
    {
        Call(Sub, "start_process", new { name = "web", command = Wait, prefixes = Array.Empty<string>() });
        CallResult();
        ScriptRun();
        var sending = Chat.SendAsync("hi");

        var question = await QuestionAsync<CommandQuestion>();
        Assert.That(question.IsFromSubagent, Is.True);
        Assert.That(question.ToolName, Is.EqualTo("start_process"));
        question.RunOnce();
        await sending;

        Assert.That(Chats.Processes.Find("web")!.Status.State, Is.EqualTo(ProcessState.Running));
    }

    [Test]
    public async Task QuestionOfTheMainModel_IsNotMarked()
    {
        CallResult();
        Call(Main, "run_subagent", new { prompt = Prompt });
        Write(Main, Outside.Path, "a.txt");
        Main.EnqueueText("ok");
        var sending = Chat.SendAsync("hi");

        var question = await QuestionAsync<WriteQuestion>();

        Assert.That(question.IsFromSubagent, Is.False);
        question.Refuse();
        await sending;
    }

    [Test]
    public async Task AllowOnce_ForTheSubagent_CountsForTheMainModel([Values] bool isEdit)
    {
        if (isEdit) AskBeforeEdits();
        var folder = isEdit ? Work.Path : Outside.Path;
        Write(Sub, folder, "a.txt");
        Write(Sub, folder, "b.txt");
        CallResult();
        Call(Main, "run_subagent", new { prompt = Prompt });
        Write(Main, folder, "c.txt");
        Main.EnqueueText("ok");

        var sending = Chat.SendAsync("hi");
        await AllowOnceAsync();
        await EndWithoutQuestionAsync(sending);

        Assert.That(Directory.GetFiles(folder), Has.Length.EqualTo(3));
        Assert.That(Chat.AddedFolders, Is.Empty);
        await AssertAsksInTheNextTurnAsync(folder);
    }

    [Test]
    public async Task AllowOnce_ForTheMainModel_CountsForTheSubagent([Values] bool isEdit)
    {
        if (isEdit) AskBeforeEdits();
        var folder = isEdit ? Work.Path : Outside.Path;
        Write(Main, folder, "a.txt");
        Write(Sub, folder, "b.txt");
        CallResult();
        ScriptRun();

        var sending = Chat.SendAsync("hi");
        await AllowOnceAsync();
        await EndWithoutQuestionAsync(sending);

        Assert.That(Directory.GetFiles(folder), Has.Length.EqualTo(2));
        await AssertAsksInTheNextTurnAsync(folder);
    }

    [Test]
    public async Task FolderThatIsAddedForTheSubagent_IsInANoteForTheMainModelToo([Values] bool isStopped)
    {
        Write(Sub, Outside.Path, "a.txt");
        if (isStopped) Sub.EnqueueHanging();
        else CallResult();
        ScriptRun();
        var sending = Chat.SendAsync("hi");

        var question = await QuestionAsync<WriteQuestion>();
        question.AddFolder(question.SuggestedFolder);
        if (isStopped)
        {
            await UntilAsync(() => Sub.Requests.Count == 2);
            Chat.Stop();
        }
        await sending;

        var folder = RealPath.Resolve(Outside.Path).Path!;
        var note = $"The user added the folder {Slashes(folder)}. You can write there too.";
        Assert.That(Chat.AddedFolders, Is.EqualTo(new[] { folder }));
        Assert.That(SubCalls[0].Result, Does.EndWith("\n" + note));
        Assert.That(Card.Result, Does.Not.Contain(note));
        Assert.That(await SendAsync("next"), Does.StartWith($"[Note: {note}]\n").And.EndsWith("\n\nnext"));
        Assert.That(await SendAsync("more"), Is.EqualTo("more"));
    }

    private static void Write(FakeChatCompletionClient model, string folder, string name) =>
        Call(model, "write_file", new { path = Path.Combine(folder, name), content = "new" });

    private void AskBeforeEdits() =>
        Chats.Settings = Chats.Settings with { Permissions = new PermissionSettings(AskBeforeEdits: true) };

    private async Task AllowOnceAsync()
    {
        await UntilAsync(() => Chat.Question is not null);
        switch (Chat.Question)
        {
            case WriteQuestion question:
                question.AllowOnce(question.SuggestedFolder);
                break;
            case EditQuestion question:
                question.AllowOnce();
                break;
        }
        await UntilAsync(() => Chat.Question is null);
    }

    private async Task EndWithoutQuestionAsync(Task sending)
    {
        await UntilAsync(() => sending.IsCompleted || Chat.Question is not null);
        Assert.That(Chat.Question, Is.Null);
        Assert.That(Chat.Turns[^1].Status, Is.EqualTo(TurnStatus.Completed));
    }

    private async Task AssertAsksInTheNextTurnAsync(string folder)
    {
        Write(Sub, folder, "late.txt");
        ScriptRun();
        var sending = Chat.SendAsync("again");
        await UntilAsync(() => Chat.Question is not null);
        Chat.Stop();
        await sending;
        Assert.That(File.Exists(Path.Combine(folder, "late.txt")), Is.False);
    }
}
