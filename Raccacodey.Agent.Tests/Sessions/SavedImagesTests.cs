using System.Text.Json;
using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;

namespace Raccacodey.Agent.Tests.Sessions;

/// <summary>Images on turns, and how <c>chat.json</c> names them.</summary>
public class SavedImagesTests
{
    private static readonly ChatImage Png = Image("image/png", 1, 2, 3);
    private static readonly ChatImage Jpeg = Image("image/jpeg", 4, 5, 6);

    [Test]
    public void TurnHasItsImages_OrNone()
    {
        Assert.Multiple(() =>
        {
            Assert.That(new ChatTurn("look", [Png, Jpeg]).Images, Is.EqualTo(new[] { Png, Jpeg }));
            Assert.That(new ChatTurn("hi").Images, Is.Empty);
            Assert.That(new ChatTurn("hi").MissingImages, Is.Zero);
        });
    }

    [Test]
    public void SavedTurn_KeepsTheImagesAndTheMissingCount()
    {
        var turn = new ChatTurn("look", [Png]) { MissingImages = 2 };
        turn.Complete(TurnCompletionReason.AssistantReply);

        var saved = SavedTurn.From(turn);
        var restored = saved.ToTurn();

        Assert.Multiple(() =>
        {
            Assert.That(saved.Images, Is.EqualTo(new[] { Png }));
            Assert.That(restored.Images, Is.EqualTo(new[] { Png }));
            Assert.That(restored.MissingImages, Is.EqualTo(2));
            Assert.That(SavedTurn.From(new ChatTurn("hi")).Images, Is.Null);
        });
    }

    [Test]
    public void FileName_IsTheHashOfTheBytesWithTheTypesExtension()
    {
        Assert.Multiple(() =>
        {
            // The SHA-256 of the bytes 1, 2, 3.
            Assert.That(ChatStore.GetFileName(Png),
                Is.EqualTo("039058c6f2c0cb492c533b0a4d14ef77cc0f78abccced5287d84a1a2011cfb81.png"));
            Assert.That(ChatStore.GetFileName(Jpeg), Does.EndWith(".jpg"));
            Assert.That(ChatStore.GetFileName(Image("image/gif", 1)), Does.EndWith(".gif"));
            Assert.That(ChatStore.GetFileName(Image("image/webp", 1)), Does.EndWith(".webp"));
            Assert.That(ChatStore.GetFileName(Image("image/png", 1, 2, 3)), Is.EqualTo(ChatStore.GetFileName(Png)));
        });
    }

    [Test]
    public void SavedForm_NamesTheImagesOfMessagesAndTurns_WithoutTheirData()
    {
        var json = ChatStore.SerializeChat(Chat());

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var expected = $$"""[{"mimeType":"image/png","file":"{{ChatStore.GetFileName(Png)}}"},""" +
            $$"""{"mimeType":"image/jpeg","file":"{{ChatStore.GetFileName(Jpeg)}}"}]""";
        Assert.Multiple(() =>
        {
            Assert.That(root.GetProperty("messages")[1].GetProperty("images").GetRawText(), Is.EqualTo(expected).IgnoreWhiteSpace);
            Assert.That(root.GetProperty("turns")[0].GetProperty("images").GetRawText(), Is.EqualTo(expected).IgnoreWhiteSpace);
            Assert.That(root.GetProperty("messages")[0].TryGetProperty("images", out _), Is.False);
            Assert.That(root.GetProperty("turns")[0].TryGetProperty("missingImages", out _), Is.False);
            Assert.That(json, Does.Not.Contain(Png.Base64Data).And.Not.Contain("base64"));
        });
    }

    [Test]
    public void SavedForm_ReadsBack_WithTheTurnAndItsMessageSharingEachImage()
    {
        var files = new Dictionary<string, byte[]>
        {
            [ChatStore.GetFileName(Png)] = [1, 2, 3],
            [ChatStore.GetFileName(Jpeg)] = [4, 5, 6],
        };
        var read = new List<string>();

        var chat = ChatStore.DeserializeChat(ChatStore.SerializeChat(Chat()), name =>
        {
            read.Add(name);
            return files.GetValueOrDefault(name);
        });

        Assert.Multiple(() =>
        {
            Assert.That(chat.Messages[0].Images, Is.Null);
            Assert.That(chat.Messages[1].Images, Is.EqualTo(new[] { Png, Jpeg }));
            Assert.That(chat.Turns[0].Images, Is.EqualTo(new[] { Png, Jpeg }));
            Assert.That(chat.Turns[0].MissingImages, Is.Zero);
            Assert.That(chat.Turns[0].Images![0], Is.SameAs(chat.Messages[1].Images![0]));
            Assert.That(read, Is.EquivalentTo(files.Keys));
        });
    }

    [Test]
    public void SavedForm_WithAMissingFile_ReadsWithoutTheImage_AndTheTurnCountsIt()
    {
        var chat = ChatStore.DeserializeChat(ChatStore.SerializeChat(Chat()),
            name => name == ChatStore.GetFileName(Jpeg) ? [4, 5, 6] : null);

        Assert.Multiple(() =>
        {
            Assert.That(chat.Messages[1].Images, Is.EqualTo(new[] { Jpeg }));
            Assert.That(chat.Turns[0].Images, Is.EqualTo(new[] { Jpeg }));
            Assert.That(chat.Turns[0].MissingImages, Is.EqualTo(1));
        });
    }

    [Test]
    public void SavedForm_WithAllFilesMissing_HasNoImages_AndKeepsTheCountWhenWrittenAgain()
    {
        var chat = ChatStore.DeserializeChat(ChatStore.SerializeChat(Chat()), _ => null);
        var again = ChatStore.DeserializeChat(ChatStore.SerializeChat(chat), _ => null);

        Assert.Multiple(() =>
        {
            Assert.That(chat.Messages[1].Images, Is.Null);
            Assert.That(chat.Turns[0].Images, Is.Null);
            Assert.That(chat.Turns[0].MissingImages, Is.EqualTo(2));
            Assert.That(again.Turns[0].MissingImages, Is.EqualTo(2));
        });
    }

    [TestCase("../secret.png")]
    [TestCase("..\\secret.png")]
    [TestCase("sub/a.png")]
    [TestCase("..")]
    [TestCase("")]
    public void SavedForm_DoesNotReadAFileOutsideTheImagesFolder(string name)
    {
        var json = $$"""
            {
              "schemaVersion": 1,
              "messages": [{ "role": "user", "content": "look", "images": [{ "mimeType": "image/png", "file": {{JsonSerializer.Serialize(name)}} }] }],
              "turns": []
            }
            """;
        var read = new List<string>();

        var chat = ChatStore.DeserializeChat(json, file =>
        {
            read.Add(file);
            return [1];
        });

        Assert.That(read, Is.Empty);
        Assert.That(chat.Messages[0].Images, Is.Null);
    }

    private static SavedChat Chat()
    {
        var turn = new ChatTurn("look", [Png, Jpeg]);
        turn.Complete(TurnCompletionReason.AssistantReply);
        return new SavedChat(
            ChatStore.SchemaVersion,
            [
                new ChatMessage(ChatRole.System, "system"),
                new ChatMessage(ChatRole.User, "look", Images: [Png, Jpeg]),
                new ChatMessage(ChatRole.Assistant, "seen"),
            ],
            [SavedTurn.From(turn)]);
    }

    private static ChatImage Image(string mimeType, params byte[] bytes) => new(mimeType, Convert.ToBase64String(bytes));
}
