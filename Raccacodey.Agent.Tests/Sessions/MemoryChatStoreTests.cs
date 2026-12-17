using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Tests.Sessions;

public class MemoryChatStoreTests
{
    // A PNG of one pixel.
    private const string Pixel =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";

    [Test]
    public async Task ChatWithAnImage_IsTheSameAfterARestart()
    {
        var store = new MemoryChatStore();
        await using var chats = new TestChats(store);
        var chat = chats.Manager.Create();
        chats.Llm.EnqueueText("hello");

        await chat.SendAsync("hi", [new ChatImage("image/png", Pixel)]);
        chats.Reload();
        var reopened = await chats.OpenAsync(chat.Id);

        Assert.That(reopened.Turns.Select(TestChats.Describe), Is.EqualTo(chat.Turns.Select(TestChats.Describe)));
        Assert.That(reopened.Turns[0].Images.Single().Base64Data, Is.EqualTo(Pixel));
        Assert.That(store.ImagesOf(chat.Id), Has.Count.EqualTo(1));
        Assert.That(store.ScratchFoldersCreated, Does.Contain(chat.Id));
    }

    [Test]
    public async Task DeletedChat_IsGoneAndRecorded()
    {
        var store = new MemoryChatStore();
        await using var chats = new TestChats(store);
        var chat = chats.Manager.Create();
        chats.Llm.EnqueueText("hello");
        await chat.SendAsync("hi");

        await chats.Manager.DeleteAsync(chat.Id);

        Assert.That(store.ChatJson(chat.Id), Is.Null);
        Assert.That(store.Deleted, Is.EqualTo(new[] { chat.Id }));
        Assert.That(chats.Reload().Chats, Is.Empty);
    }
}
