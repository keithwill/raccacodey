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

    private static ChatImage Image(string mimeType, params byte[] bytes) => new(mimeType, Convert.ToBase64String(bytes));
}
