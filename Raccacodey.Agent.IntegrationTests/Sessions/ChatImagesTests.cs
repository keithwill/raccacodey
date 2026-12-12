using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.IntegrationTests.Sessions;

/// <summary>Images the user sends, and their files beside <c>chat.json</c>.</summary>
public class ChatImagesTests
{
    private static readonly ChatImage Png = Image("image/png", 1, 2, 3);
    private static readonly ChatImage Jpeg = Image("image/jpeg", 4, 5, 6);

    private TestChats _chats = null!;
    private LiveChat _chat = null!;

    [SetUp]
    public void SetUp()
    {
        _chats = new TestChats();
        _chat = _chats.Manager.Create();
    }

    [TearDown]
    public async Task TearDown() => await _chats.DisposeAsync();

    private string ImagesFolder => _chats.Paths.ImagesFolder(_chat.Id);

    [Test]
    public async Task Images_GoToTheTurnAndTheModel()
    {
        _chats.Llm.EnqueueText("Seen.");

        await _chat.SendAsync("look", [Png, Jpeg]);

        var sent = _chats.Llm.Requests.Single().Messages[^1];
        Assert.Multiple(() =>
        {
            Assert.That(_chat.Turns.Single().Images, Is.EqualTo(new[] { Png, Jpeg }));
            Assert.That(_chat.Turns.Single().UserMessage, Is.EqualTo("look"));
            Assert.That(sent.Role, Is.EqualTo(ChatRole.User));
            Assert.That(sent.Images, Is.EqualTo(new[] { Png, Jpeg }));
        });
    }

    [Test]
    public async Task BlankTextWithImages_IsSent_AndTheChatIsCalledNewChat()
    {
        _chats.Llm.EnqueueText("Seen.");

        await _chat.SendAsync("  ", [Png]);

        Assert.Multiple(() =>
        {
            Assert.That(_chat.Turns.Single().Status, Is.EqualTo(TurnStatus.Completed));
            Assert.That(_chats.Llm.Requests.Single().Messages[^1].Images, Is.EqualTo(new[] { Png }));
            Assert.That(_chat.Title, Is.EqualTo("New chat"));
        });
    }

    [Test]
    public async Task BlankTextWithoutImages_IsNotSent()
    {
        await _chat.SendAsync("  ", []);

        Assert.That(_chat.Turns, Is.Empty);
        Assert.That(_chats.Llm.Requests, Is.Empty);
    }

    [Test]
    public async Task AnImage_IsWrittenOnce_AndNamedInChatJson_WhichHasNoBase64()
    {
        _chats.Tool.Responder = _ => Task.FromResult(ToolResult.Ok("read"));
        _chats.Llm.EnqueueToolCall("c1", "read_file", "{}").EnqueueText("Seen.");

        await _chat.SendAsync("look", [Png]);

        var path = Path.Combine(ImagesFolder, ChatStore.GetFileName(Png));
        var json = File.ReadAllText(_chats.Paths.ChatFile(_chat.Id));
        Assert.Multiple(() =>
        {
            Assert.That(Directory.GetFiles(ImagesFolder), Is.EqualTo(new[] { path }));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(json, Does.Contain(ChatStore.GetFileName(Png)));
            Assert.That(json, Does.Not.Contain(Png.Base64Data).And.Not.Contain("base64"));
        });

        // Not written again by the saves after each tool result and at the end.
        var written = File.GetLastWriteTimeUtc(path);
        File.SetLastWriteTimeUtc(path, written.AddDays(-1));
        _chats.Llm.EnqueueText("Again.");
        await _chat.SendAsync("more");
        Assert.That(File.GetLastWriteTimeUtc(path), Is.EqualTo(written.AddDays(-1)));
    }

    [Test]
    public async Task TheSameImageTwice_IsOneFile()
    {
        _chats.Llm.EnqueueText("Seen.").EnqueueText("Seen again.");

        await _chat.SendAsync("look", [Png, Image("image/png", 1, 2, 3)]);
        await _chat.SendAsync("again", [Image("image/png", 1, 2, 3)]);

        Assert.That(Directory.GetFiles(ImagesFolder).Select(Path.GetFileName),
            Is.EqualTo(new[] { ChatStore.GetFileName(Png) }));
    }

    [Test]
    public async Task AChatWithImages_ReadsBackEqual()
    {
        _chats.Llm.EnqueueText("Seen.");
        await _chat.SendAsync("look", [Png, Jpeg]);
        var before = _chats.Store.ReadChat(_chat.Id);

        _chats.Reload();
        var reopened = await _chats.OpenAsync(_chat.Id);
        var after = _chats.Store.ReadChat(_chat.Id);

        Assert.Multiple(() =>
        {
            Assert.That(reopened.Turns.Single().Images, Is.EqualTo(new[] { Png, Jpeg }));
            Assert.That(reopened.Turns.Single().MissingImages, Is.Zero);
            Assert.That(after.Messages.Select(message => message.Images), Is.EqualTo(before.Messages.Select(message => message.Images)));
            Assert.That(after.Messages[1].Images, Is.EqualTo(new[] { Png, Jpeg }));
            Assert.That(after.Turns.Single().Images, Is.EqualTo(new[] { Png, Jpeg }));
        });

        // The model gets them again when the chat goes on.
        _chats.Llm.EnqueueText("Still seen.");
        await reopened.SendAsync("and now?");
        Assert.That(_chats.Llm.Requests[^1].Messages[1].Images, Is.EqualTo(new[] { Png, Jpeg }));
    }

    [Test]
    public async Task AMissingFile_LoadsTheChatWithoutTheImage_AndCountsIt()
    {
        _chats.Llm.EnqueueText("Seen.");
        await _chat.SendAsync("look", [Png, Jpeg]);
        File.Delete(Path.Combine(ImagesFolder, ChatStore.GetFileName(Png)));

        _chats.Reload();
        var reopened = await _chats.OpenAsync(_chat.Id);

        _chats.Llm.EnqueueText("Still seen.");
        await reopened.SendAsync("and now?");
        Assert.Multiple(() =>
        {
            Assert.That(reopened.Turns[0].Images, Is.EqualTo(new[] { Jpeg }));
            Assert.That(reopened.Turns[0].MissingImages, Is.EqualTo(1));
            Assert.That(_chats.Llm.Requests[^1].Messages[1].Images, Is.EqualTo(new[] { Jpeg }));
            // Still counted after it was saved again.
            Assert.That(_chats.Store.ReadChat(_chat.Id).Turns[0].MissingImages, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task DeletingTheChat_DeletesItsImages()
    {
        _chats.Llm.EnqueueText("Seen.");
        await _chat.SendAsync("look", [Png]);
        Assert.That(Directory.Exists(ImagesFolder), Is.True);

        await _chats.Manager.DeleteAsync(_chat.Id);

        Assert.That(Directory.Exists(_chats.Paths.SessionFolder(_chat.Id)), Is.False);
    }

    [Test]
    public async Task ContinueWithoutImages_SendsTheTextAlone_AndSavesTheTurnWithoutThem()
    {
        var earlier = Image("image/png", 1, 2, 3);
        _chats.Llm.EnqueueText("Seen.")
            .EnqueueFailing(new HttpRequestException("image input is not supported"))
            .EnqueueText("Text only.");
        await _chat.SendAsync("first", [earlier]);
        await _chat.SendAsync("look", [Png, Jpeg]);
        var failed = _chat.Turns[^1];
        var images = failed.Images;
        Assert.That(failed.Status, Is.EqualTo(TurnStatus.Failed));
        Assert.That(_chat.CanContinueWithoutImages, Is.True);

        await _chat.ContinueWithoutImagesAsync();

        var sent = _chats.Llm.Requests[^1].Messages;
        Assert.Multiple(() =>
        {
            Assert.That(failed.Status, Is.EqualTo(TurnStatus.Completed));
            Assert.That(failed.Images, Is.Empty);
            // A new list, so that the page sees the change.
            Assert.That(images, Has.Count.EqualTo(2));
            Assert.That(sent[^1].Content, Is.EqualTo("look"));
            Assert.That(sent[^1].Images, Is.Null);
            Assert.That(sent[1].Images, Is.EqualTo(new[] { earlier }));
            Assert.That(_chat.CanContinueWithoutImages, Is.False);
        });

        _chats.Reload();
        var reopened = await _chats.OpenAsync(_chat.Id);
        var saved = _chats.Store.ReadChat(_chat.Id);
        Assert.Multiple(() =>
        {
            Assert.That(reopened.Turns[^1].Images, Is.Empty);
            Assert.That(reopened.Turns[^1].MissingImages, Is.Zero);
            Assert.That(reopened.Turns[0].Images, Is.EqualTo(new[] { earlier }));
            Assert.That(saved.Messages.Where(message => message.Images is not null).Select(message => message.Content),
                Is.EqualTo(new[] { "first" }));
        });
    }

    [Test]
    public async Task ContinueWithoutImages_DoesNothing_WhenTheMessageHasNone()
    {
        _chats.Llm.EnqueueFailing(new HttpRequestException("down"));
        await _chat.SendAsync("look");

        Assert.That(_chat.CanContinue, Is.True);
        Assert.That(_chat.CanContinueWithoutImages, Is.False);
        await _chat.ContinueWithoutImagesAsync();
        Assert.That(_chat.Turns.Single().Status, Is.EqualTo(TurnStatus.Failed));
        Assert.That(_chats.Llm.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task CheckImages_AsksOnceForEachServerAndModel_UntilTheServerSays()
    {
        List<ServerSettings> asked = [];
        bool? answer = null;
        _chats.Vision = server =>
        {
            lock (asked) asked.Add(server);
            return Task.FromResult(answer);
        };
        _chats.Reload();
        var chat = _chats.Manager.Create();
        var other = _chats.Manager.Create();

        Assert.That(await chat.CheckImagesAsync(), Is.Null);
        answer = false;
        Assert.That(await chat.CheckImagesAsync(), Is.False);
        answer = true;
        Assert.That(await other.CheckImagesAsync(), Is.False);
        _chats.Settings = _chats.Settings with { Server = _chats.Settings.Server! with { ContextSize = 9000 } };
        Assert.That(await chat.CheckImagesAsync(), Is.False);
        _chats.Settings = _chats.Settings with { Server = _chats.Settings.Server! with { Model = "vision" } };
        Assert.That(await chat.CheckImagesAsync(), Is.True);

        Assert.That(asked.Select(server => server.Model), Is.EqualTo(new string?[] { null, null, "vision" }));
    }

    [Test]
    public async Task CheckImages_IsNull_WithoutAServer()
    {
        _chats.Settings = _chats.Settings with { Server = null };
        Assert.That(await _chat.CheckImagesAsync(), Is.Null);
    }

    private static ChatImage Image(string mimeType, params byte[] bytes) => new(mimeType, Convert.ToBase64String(bytes));
}
