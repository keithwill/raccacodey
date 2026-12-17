using System.Text.Json;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Tests.Sessions;
using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Sessions;

/// <summary>A chat that asks whether it can write outside its folders.</summary>
public class ChatQuestionTests
{
    private TestChats _chats = null!;
    private TemporaryFolder _work = null!;
    private TemporaryFolder _outside = null!;
    private LiveChat _chat = null!;

    [SetUp]
    public void SetUp()
    {
        _chats = DiskChats.Create();
        _work = new TemporaryFolder();
        _outside = new TemporaryFolder();
        _chat = _chats.Manager.Create();
        _chat.AddFolder(_work.Path);
        _chats.Tool.Responder = token =>
        {
            var (arguments, context) = _chats.Tool.Invocations[^1];
            return new WriteFileTool().ExecuteAsync(arguments, context, token);
        };
    }

    [TearDown]
    public async Task TearDown()
    {
        await _chats.DisposeAsync();
        _work.Dispose();
        _outside.Dispose();
    }

    [Test]
    public async Task WhileAQuestionIsOpen_TheChatWaits()
    {
        var path = Path.Combine(_outside.Path, "a.txt");
        Script(path);

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();

        Assert.That(question.ToolName, Is.EqualTo("read_file"));
        Assert.That(question.Path, Is.EqualTo(RealPath.Resolve(path).Path));
        Assert.That(_chat.IsRunning, Is.True);
        Assert.That(_chat.Turns[0].Activity, Is.EqualTo(TurnActivity.WaitingForUser));
        await UntilAsync(() => _chats.Manager.Chats.Single() is { IsRunning: true, IsWaiting: true });
        Assert.That(File.Exists(path), Is.False);

        question.AllowOnce(question.SuggestedFolder);
        await sending;

        Assert.That(_chat.Question, Is.Null);
        Assert.That(_chats.Manager.Chats.Single(), Has.Property("IsWaiting").False.And.Property("IsRunning").False);
    }

    [Test]
    public async Task AddFolder_AllowsLaterFilesInItTooAndTheResultSaysSo()
    {
        Script(Path.Combine(_outside.Path, "a.txt"), Path.Combine(_outside.Path, "b.txt"));

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();
        question.AddFolder(question.SuggestedFolder);
        await sending;

        var folder = RealPath.Resolve(_outside.Path).Path!;
        Assert.That(_chat.AddedFolders, Is.EqualTo(new[] { folder }));
        Assert.That(Calls().Select(call => call.State), Is.All.EqualTo(ToolCallState.Succeeded));
        var note = $"The user added the folder {folder.Replace(Path.DirectorySeparatorChar, '/')}. You can write there too.";
        Assert.That(Calls()[0].Result, Does.StartWith("Created ").And.EndsWith("\n" + note));
        Assert.That(_chats.Llm.Requests[1].Messages[^2].Content, Is.EqualTo(Calls()[0].Result));
        Assert.That(Calls()[1].Result, Does.Not.Contain("The user"));
        var saved = _chats.Store.ReadSession(_chat.Id);
        Assert.That(saved.AddedFolders, Is.EqualTo(new[] { folder }));
        Assert.That(saved.Notes, Is.Null);
    }

    [Test]
    public async Task AllowOnce_CoversTheFolderUntilTheTurnEnds()
    {
        var path = _outside.WriteFile("a.txt", "old");
        Script(path, path, Path.Combine(_outside.Path, "b.txt"), Path.Combine(_outside.Path, "sub", "c.txt"));

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();
        Assert.That(question.Change, Is.Null);
        question.AllowOnce(question.SuggestedFolder);
        await sending;

        Assert.That(Calls().Select(call => call.State), Is.All.EqualTo(ToolCallState.Succeeded));
        Assert.That(Calls().Select(call => call.Result), Has.None.Contains("The user"));
        Assert.That(File.ReadAllText(path), Is.EqualTo("new 1"));
        Assert.That(_chat.AddedFolders, Is.Empty);
        Assert.That(_chats.Store.ReadSession(_chat.Id).AddedFolders, Is.Null);
        var copy = Path.Combine(_chats.Paths.BackupsFolder(_chat.Id), Calls()[0].Change!.Copy!);
        Assert.That(File.ReadAllText(copy), Is.EqualTo("old"));

        Script(path);
        sending = _chat.SendAsync("again");
        (await QuestionAsync(after: question)).Refuse();
        await sending;
        Assert.That(File.ReadAllText(path), Is.EqualTo("new 1"));
        Assert.That(_chats.Llm.Requests[^1].Messages, Has.None.Matches<ChatMessage>(message => message.Content.Contains("[Note:")));

        var result = await _chat.UndoAsync(_chat.Turns[0], []);
        Assert.That(result.IsUndone, Is.True);
        Assert.That(File.ReadAllText(path), Is.EqualTo("old"));
        Assert.That(Directory.GetFiles(_outside.Path, "*", SearchOption.AllDirectories), Is.EqualTo(new[] { path }));
    }

    [Test]
    public async Task AllowOnce_DoesNotCoverAnotherFolder()
    {
        Script(Path.Combine(_outside.Path, "sub", "a.txt"), Path.Combine(_outside.Path, "b.txt"));

        var sending = _chat.SendAsync("hi");
        var first = await QuestionAsync();
        first.AllowOnce(first.Folders[0]);
        var second = await QuestionAsync(after: first);
        Assert.That(Path.GetFileName(second.Path), Is.EqualTo("b.txt"));
        second.Refuse();
        await sending;

        Assert.That(Calls().Select(call => call.State), Is.EqualTo(new[] { ToolCallState.Succeeded, ToolCallState.Failed }));
    }

    [Test]
    public async Task AllowOnce_StillCountsAfterContinue_ButNotAfterARestart()
    {
        var path = Path.Combine(_outside.Path, "a.txt");
        FailAfterWriting(path);
        FailAfterWriting(path);
        FailAfterWriting(path);

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();
        question.AllowOnce(question.SuggestedFolder);
        await sending;
        Assert.That(_chat.CanContinue, Is.True);
        await _chat.ContinueAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.That(Calls().Select(call => call.State), Is.EqualTo(new[] { ToolCallState.Succeeded, ToolCallState.Succeeded }));

        _chats.Reload();
        _chat = await _chats.OpenAsync(_chat.Id);
        sending = _chat.ContinueAsync();
        (await QuestionAsync()).Refuse();
        await sending;
        Assert.That(Calls()[^1].State, Is.EqualTo(ToolCallState.Failed));

        void FailAfterWriting(string file) => _chats.Llm
            .EnqueueToolCall("c", "read_file", JsonSerializer.Serialize(new { path = file, content = $"{Guid.NewGuid()}" }))
            .EnqueueFailing(new HttpRequestException("server went away"));
    }

    [Test]
    public async Task Refuse_TellsTheModelNotToTryAgain()
    {
        var path = Path.Combine(_outside.Path, "a.txt");
        Script(path);

        var sending = _chat.SendAsync("hi");
        (await QuestionAsync()).Refuse();
        await sending;

        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Completed));
        Assert.That(Calls().Single().Result, Does.Contain("the user didn't allow it. Don't try again unless they ask"));
        Assert.That(Calls().Single().Change, Is.Null);
        Assert.That(File.Exists(path), Is.False);
    }

    [Test]
    public async Task FolderRemovedWhileATurnRuns_IsAskedAbout()
    {
        _chat.AddFolder(_outside.Path);
        var write = _chats.Tool.Responder;
        _chats.Tool.Responder = token =>
        {
            if (_chats.Tool.Invocations.Count == 2) _chat.RemoveFolder(_outside.Path);
            return write(token);
        };
        Script(Path.Combine(_outside.Path, "a.txt"), Path.Combine(_outside.Path, "b.txt"));

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();
        Assert.That(Path.GetFileName(question.Path), Is.EqualTo("b.txt"));
        question.Refuse();
        await sending;

        Assert.That(Directory.GetFiles(_outside.Path).Select(Path.GetFileName), Is.EqualTo(new[] { "a.txt" }));
    }

    [Test]
    [Repeat(10)]
    public async Task Stop_EndsTheQuestion()
    {
        var path = Path.Combine(_outside.Path, "a.txt");
        Script(path);
        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();

        _chat.Stop();
        await sending;
        // Too late.
        question.AddFolder(question.SuggestedFolder);

        Assert.That(_chat.Question, Is.Null);
        Assert.That(_chat.Turns[0].Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(_chat.Turns[0].Activity, Is.EqualTo(TurnActivity.Idle));
        Assert.That(_chat.AddedFolders, Is.Empty);
        Assert.That(File.Exists(path), Is.False);
        Assert.That(_chats.Manager.Chats.Single().IsWaiting, Is.False);

        _chats.Llm.EnqueueText("ok");
        await _chat.SendAsync("again");
        Assert.That(_chat.Turns[^1].Status, Is.EqualTo(TurnStatus.Completed));
    }

    [Test]
    public async Task StopAfterAFolderWasAdded_LeavesANoteForTheNextMessage()
    {
        _chats.Tool.Responder = async token =>
        {
            var files = _chats.Tool.Invocations[^1].Context.Files;
            using var target = (await files.OpenAsync(Path.Combine(_outside.Path, "a.txt"), token)).Target;
            _chat.Stop();
            await Task.Delay(Timeout.Infinite, token);
            return ToolResult.Ok("never");
        };
        Script("a.txt");

        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();
        question.AddFolder(question.SuggestedFolder);
        await sending;

        Assert.That(_chat.AddedFolders, Has.Count.EqualTo(1));
        Assert.That(Calls().Single().Result, Does.Not.Contain("The user added the folder"));
        Assert.That(_chats.Store.ReadSession(_chat.Id).Notes, Has.Count.EqualTo(1));
        await _chat.SendAsync("next");
        Assert.That(_chats.Llm.Requests[^1].Messages[^1].Content,
            Does.StartWith("[Note: The user added the folder ").And.EndsWith("\n\nnext"));
    }

    [Test]
    [Repeat(10)]
    public async Task DeletingTheChat_EndsTheQuestion()
    {
        var path = Path.Combine(_outside.Path, "a.txt");
        Script(path);
        var sending = _chat.SendAsync("hi");
        var question = await QuestionAsync();

        await _chats.Manager.DeleteAsync(_chat.Id);

        Assert.That(sending.IsCompleted, Is.True);
        Assert.That(_chat.Question, Is.Null);
        question.AllowOnce(question.SuggestedFolder);
        Assert.That(File.Exists(path), Is.False);
        Assert.That(Directory.Exists(_chats.Paths.SessionFolder(_chat.Id)), Is.False);
        Assert.That(_chats.Manager.Chats, Is.Empty);
    }

    [Test]
    [Repeat(10)]
    public async Task StopAll_EndsTheQuestionAndSavesTheTurn()
    {
        var path = Path.Combine(_outside.Path, "a.txt");
        Script(path);
        var sending = _chat.SendAsync("hi");
        await QuestionAsync();

        await _chats.Manager.StopAllAsync();

        Assert.That(sending.IsCompleted, Is.True);
        Assert.That(_chat.Question, Is.Null);
        Assert.That(File.Exists(path), Is.False);
        _chats.Reload();
        var loaded = await _chats.OpenAsync(_chat.Id);
        Assert.That(loaded.Turns[0].Status, Is.EqualTo(TurnStatus.Stopped));
        Assert.That(loaded.Question, Is.Null);
    }

    /// <summary>Makes the model write each of these files, in one reply. The content has the number of the
    /// call, from 0.</summary>
    private void Script(params string[] paths) => _chats.Llm
        .EnqueueToolCalls([.. paths.Select((path, i) => new LlmToolCallRequest(
            $"c{i}", "read_file", JsonSerializer.Serialize(new { path, content = $"new {i}" })))])
        .EnqueueText("ok");

    private async Task<WriteQuestion> QuestionAsync(WriteQuestion? after = null)
    {
        WriteQuestion? question = null;
        await UntilAsync(() => (question = _chat.Question as WriteQuestion) is not null && question != after);
        return question!;
    }

    private List<ToolCallItem> Calls() => [.. _chat.Turns[0].Items.OfType<ToolCallItem>()];
}
