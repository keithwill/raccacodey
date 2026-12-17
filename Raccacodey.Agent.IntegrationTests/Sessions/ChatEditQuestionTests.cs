using System.Text.Json;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Sessions;
using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Sessions;

/// <summary>A chat whose user wants to be asked before edits.</summary>
public class ChatEditQuestionTests
{
    private TestChats _chats = null!;
    private TemporaryFolder _work = null!;
    private TemporaryFolder _outside = null!;
    private LiveChat _chat = null!;

    [SetUp]
    public void SetUp()
    {
        _chats = DiskChats.Create();
        _chats.Tools = [new WriteFileTool(), new EditFileTool(), new DeleteFileTool()];
        _chats.Reload();
        AskBeforeEdits(true);
        _work = new TemporaryFolder();
        _outside = new TemporaryFolder();
        _chat = _chats.Manager.Create();
        _chat.AddFolder(_work.Path);
    }

    [TearDown]
    public async Task TearDown()
    {
        await _chats.DisposeAsync();
        _work.Dispose();
        _outside.Dispose();
    }

    [Test]
    public async Task AllowOnce_CoversEveryEditUntilTheTurnEnds()
    {
        var path = _work.WriteFile("a.txt", "old");
        Write("a.txt", "one");
        Edit("a.txt", "one", "two");
        Write("sub/b.txt", "new");
        Delete("sub/b.txt");
        _chats.Llm.EnqueueText("ok");

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync<EditQuestion>();
        Assert.That(question.ToolName, Is.EqualTo("write_file"));
        Assert.That(question.Path, Is.EqualTo(RealPath.Resolve(path).Path));
        Assert.That(question.Change, Is.EqualTo(new ProposedChange("old", "one", IsWholeFile: true, IsEveryMatch: false)));
        Assert.That(_chat.Turns[0].Activity, Is.EqualTo(TurnActivity.WaitingForUser));
        Assert.That(File.ReadAllText(path), Is.EqualTo("old"));
        question.AllowOnce();
        await sending;

        Assert.That(Calls().Select(call => call.State), Is.All.EqualTo(ToolCallState.Succeeded));
        Assert.That(File.ReadAllText(path), Is.EqualTo("two"));
        Assert.That(_chat.Question, Is.Null);

        Write("a.txt", "three");
        _chats.Llm.EnqueueText("ok");
        sending = _chat.SendAsync("again");
        (await QuestionAsync<EditQuestion>()).Refuse();
        await sending;
        Assert.That(File.ReadAllText(path), Is.EqualTo("two"));
    }

    [Test]
    public async Task Refuse_TellsTheModelAndAsksAboutTheNextEdit()
    {
        var path = _work.WriteFile("a.txt", "old");
        Write("a.txt", "one");
        Delete("a.txt");
        _chats.Llm.EnqueueText("ok");

        var sending = _chat.SendAsync("hi");
        var first = await QuestionAsync<EditQuestion>();
        first.Refuse();
        var second = await QuestionAsync<EditQuestion>(after: first);
        Assert.That(second.ToolName, Is.EqualTo("delete_file"));
        Assert.That(second.Change, Is.Null);
        second.Refuse();
        await sending;

        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Completed));
        Assert.That(Calls().Select(call => call.Result), Is.All.EndsWith(
            "wasn't changed, because the user didn't allow it. Don't try again unless they ask for it."));
        Assert.That(Calls().Select(call => call.Change), Is.All.Null);
        Assert.That(File.ReadAllText(path), Is.EqualTo("old"));
    }

    [Test]
    public async Task Question_ShowsWhatWouldChange()
    {
        _work.WriteFile("a.txt", "foo foo");
        File.WriteAllBytes(Path.Combine(_work.Path, "b.bin"), [1, 0, 2]);
        Edit("a.txt", "foo", "bar", replaceAll: true);
        Write("new.txt", "new");
        Write("b.bin", "text");
        _chats.Llm.EnqueueText("ok");

        var sending = _chat.SendAsync("hi");
        var edit = await QuestionAsync<EditQuestion>();
        Assert.That(edit.Change, Is.EqualTo(new ProposedChange("foo", "bar", IsWholeFile: false, IsEveryMatch: true)));
        edit.Refuse();
        var create = await QuestionAsync<EditQuestion>(after: edit);
        Assert.That(create.Change, Is.EqualTo(new ProposedChange("", "new", IsWholeFile: true, IsEveryMatch: false)));
        create.Refuse();
        var binary = await QuestionAsync<EditQuestion>(after: create);
        Assert.That(binary.Change, Is.EqualTo(new ProposedChange(null, "text", IsWholeFile: true, IsEveryMatch: false)));
        binary.Refuse();
        await sending;
    }

    [Test]
    public async Task AllowOnce_StillCountsAfterContinue_ButNotAfterARestart()
    {
        for (var i = 0; i < 3; i++)
        {
            Write("a.txt", $"new {i}");
            _chats.Llm.EnqueueFailing(new HttpRequestException("server went away"));
        }

        var sending = _chat.SendAsync("hi");
        (await QuestionAsync<EditQuestion>()).AllowOnce();
        await sending;
        await _chat.ContinueAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.That(File.ReadAllText(Path.Combine(_work.Path, "a.txt")), Is.EqualTo("new 1"));

        _chats.Reload();
        _chat = await _chats.OpenAsync(_chat.Id);
        sending = _chat.ContinueAsync();
        (await QuestionAsync<EditQuestion>()).Refuse();
        await sending;
        Assert.That(File.ReadAllText(Path.Combine(_work.Path, "a.txt")), Is.EqualTo("new 1"));
    }

    [Test]
    public async Task ScratchFolder_IsNotAskedAbout()
    {
        var path = Path.Combine(_chat.ScratchFolder, "a.txt");
        Write(path, "new");
        _chats.Llm.EnqueueText("ok");

        await _chat.SendAsync("hi").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.That(File.ReadAllText(path), Is.EqualTo("new"));
    }

    [Test]
    public async Task FileOutsideTheFolders_OnlyGetsTheQuestionAboutAFolder([Values] bool add)
    {
        var path = _outside.WriteFile("a.txt", "old");
        Write(path, "one");
        Write(path, "two");
        _chats.Llm.EnqueueText("ok");

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync<WriteQuestion>();
        Assert.That(question.Change, Is.EqualTo(new ProposedChange("old", "one", IsWholeFile: true, IsEveryMatch: false)));
        if (add)
        {
            question.AddFolder(question.SuggestedFolder);
            // Adding a folder only answers for the first change.
            var edit = await QuestionAsync<EditQuestion>();
            Assert.That(File.ReadAllText(path), Is.EqualTo("one"));
            edit.AllowOnce();
        }
        else
        {
            question.AllowOnce(question.SuggestedFolder);
        }
        await sending.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.That(File.ReadAllText(path), Is.EqualTo("two"));
        Assert.That(_chat.AddedFolders, Has.Count.EqualTo(add ? 1 : 0));
    }

    [Test]
    public async Task AllowOnceForEdits_DoesNotCoverFilesOutsideTheFolders()
    {
        Write("a.txt", "new");
        Write(Path.Combine(_outside.Path, "a.txt"), "new");
        _chats.Llm.EnqueueText("ok");

        var sending = _chat.SendAsync("hi");
        (await QuestionAsync<EditQuestion>()).AllowOnce();
        (await QuestionAsync<WriteQuestion>()).Refuse();
        await sending;

        Assert.That(Directory.GetFiles(_outside.Path), Is.Empty);
    }

    [Test]
    public async Task Setting_CountsAtOnce()
    {
        AskBeforeEdits(false);
        Write("a.txt", "0");
        Write("a.txt", "1");
        Write("a.txt", "2");
        _chats.Llm.EnqueueText("ok");
        // Turned on once the first file is written.
        _chat.Changed += () =>
        {
            if (Calls() is [{ State: ToolCallState.Succeeded }]) AskBeforeEdits(true);
        };

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync<EditQuestion>();
        Assert.That(File.ReadAllText(Path.Combine(_work.Path, "a.txt")), Is.EqualTo("0"));
        AskBeforeEdits(false);
        await Task.Delay(20);
        Assert.That(_chat.Question, Is.SameAs(question));
        // Without allowing the rest, so that only the setting can.
        question.Refuse();
        await sending.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.That(Calls().Select(call => call.State),
            Is.EqualTo(new[] { ToolCallState.Succeeded, ToolCallState.Failed, ToolCallState.Succeeded }));
        Assert.That(File.ReadAllText(Path.Combine(_work.Path, "a.txt")), Is.EqualTo("2"));
    }

    [Test]
    public async Task YoloMode_AllowsTheOpenQuestionAndChangesFilesOutsideTheFolders()
    {
        Write("a.txt", "new");
        Write(Path.Combine(_outside.Path, "b.txt"), "new");
        _chats.Llm.EnqueueText("ok");

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync<EditQuestion>();
        _chats.Settings = _chats.Settings with { Permissions = new PermissionSettings(AskBeforeEdits: true, YoloMode: true) };
        await sending.WaitAsync(TimeSpan.FromSeconds(30));
        // Too late.
        question.Refuse();

        Assert.That(Calls().Select(call => call.State), Is.All.EqualTo(ToolCallState.Succeeded));
        Assert.That(File.ReadAllText(Path.Combine(_work.Path, "a.txt")), Is.EqualTo("new"));
        Assert.That(File.ReadAllText(Path.Combine(_outside.Path, "b.txt")), Is.EqualTo("new"));
        Assert.That(_chat.AddedFolders, Is.Empty);
        Assert.That(_chat.Question, Is.Null);
    }

    [Test]
    public async Task FileThatChangesDuringTheQuestion_IsReadAgain()
    {
        var path = _work.WriteFile("a.txt", "one two");
        Edit("a.txt", "one", "1");
        Edit("a.txt", "two", "2");
        _chats.Llm.EnqueueText("ok");

        var sending = _chat.SendAsync("hi");
        var first = await QuestionAsync<EditQuestion>();
        File.WriteAllText(path, "three two");
        first.AllowOnce();
        await sending;

        // The first text is gone. The second edit keeps what was changed meanwhile, and so does its copy.
        Assert.That(Calls()[0].Result, Does.Contain("old_string was not found"));
        Assert.That(File.ReadAllText(path), Is.EqualTo("three 2"));
        Assert.That(await _chat.ReadOldTextAsync(Calls()[1].Change!), Is.EqualTo("three two"));
    }

    [Test]
    public async Task FileThatChangesDuringTheQuestionAboutAWrite_IsCopiedAsItIsThen()
    {
        var path = _work.WriteFile("a.txt", "old");
        Write("a.txt", "new");
        _chats.Llm.EnqueueText("ok");

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync<EditQuestion>();
        File.WriteAllText(path, "changed");
        question.AllowOnce();
        await sending;

        Assert.That(File.ReadAllText(path), Is.EqualTo("new"));
        Assert.That(await _chat.ReadOldTextAsync(Calls()[0].Change!), Is.EqualTo("changed"));
    }

    [Test]
    public async Task Stop_EndsTheQuestionAndAllowsNothing()
    {
        Write("a.txt", "new");
        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync<EditQuestion>();

        _chat.Stop();
        await sending;
        // Too late.
        question.AllowOnce();

        Assert.That(_chat.Question, Is.Null);
        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(Directory.GetFiles(_work.Path), Is.Empty);
    }

    private void AskBeforeEdits(bool ask) =>
        _chats.Settings = _chats.Settings with { Permissions = new PermissionSettings(AskBeforeEdits: ask) };

    private void Write(string path, string content) => Call("write_file", new { path, content });

    private void Edit(string path, string oldString, string newString, bool replaceAll = false) =>
        Call("edit_file", new { path, old_string = oldString, new_string = newString, replace_all = replaceAll });

    private void Delete(string path) => Call("delete_file", new { path });

    private void Call(string tool, object arguments) =>
        _chats.Llm.EnqueueToolCall("c", tool, JsonSerializer.Serialize(arguments));

    private async Task<TQuestion> QuestionAsync<TQuestion>(TQuestion? after = null) where TQuestion : UserQuestion
    {
        TQuestion? question = null;
        await UntilAsync(() => (question = _chat.Question as TQuestion) is not null && question != after);
        return question!;
    }

    private List<ToolCallItem> Calls() => [.. _chat.Turns[0].Items.OfType<ToolCallItem>()];
}
