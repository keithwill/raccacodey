using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Tests.Chat;

public class ChatSessionTests
{
    private static readonly ChatMessage[] SampleLog =
    [
        new(ChatRole.System, "you are a test"),
        new(ChatRole.User, "hello"),
        new(ChatRole.Assistant, "calling a tool",
            ToolCalls: [new ChatToolCall("call-1", "read_file", """{"path":"a.txt"}""")]),
        new(ChatRole.Tool, "file contents", ToolCallId: "call-1"),
        new(ChatRole.Assistant, "all done"),
    ];

    [Test]
    public void SystemPrompt_IsTheFirstMessage()
    {
        var session = new ChatSession("you are a test");

        Assert.That(session.Messages, Is.EqualTo(new[] { new ChatMessage(ChatRole.System, "you are a test") }));
    }

    [Test]
    public void AppendUser_AddsMessagesInOrder()
    {
        var session = new ChatSession("sys");

        session.AppendUser("hello");
        session.AppendUser("again");

        Assert.That(session.Messages.Skip(1), Is.EqualTo(new[]
        {
            new ChatMessage(ChatRole.User, "hello"),
            new ChatMessage(ChatRole.User, "again"),
        }));
    }

    [Test]
    public void AppendUser_KeepsImages()
    {
        var session = new ChatSession("sys");

        session.AppendUser("look at this", [new ChatImage("image/png", "QUJD")]);

        Assert.That(session.Messages[^1].Content, Is.EqualTo("look at this"));
        Assert.That(session.Messages[^1].Images, Is.EqualTo(new[] { new ChatImage("image/png", "QUJD") }));
    }

    [Test]
    public void AppendAssistant_WithoutToolCalls_LeavesThemNull()
    {
        var session = new ChatSession("sys");

        session.AppendAssistant("hi back", []);

        Assert.That(session.Messages[^1], Is.EqualTo(new ChatMessage(ChatRole.Assistant, "hi back")));
    }

    [TestCase("""{"path":"a"}""", """{"path":"a"}""")]
    [TestCase("""{"path":"a""", "{}")]
    [TestCase("", "{}")]
    [TestCase("""["a"]""", "{}")]
    public void AppendAssistant_KeepsOnlyArgumentsThatAreAnObject(string arguments, string kept)
    {
        var session = new ChatSession("sys");

        session.AppendAssistant("running tool", [new LlmToolCallRequest("call_1", "read_file", arguments)]);

        Assert.That(session.Messages[^1].Role, Is.EqualTo(ChatRole.Assistant));
        Assert.That(session.Messages[^1].ToolCalls, Is.EqualTo(new[] { new ChatToolCall("call_1", "read_file", kept) }));
    }

    [Test]
    public void AppendToolResult_KeepsTheCallId()
    {
        var session = new ChatSession("sys");

        session.AppendToolResult("call_1", "result");

        Assert.That(session.Messages[^1], Is.EqualTo(new ChatMessage(ChatRole.Tool, "result", ToolCallId: "call_1")));
    }

    [Test]
    public void Restore_KeepsMessagesAndAcceptsMore()
    {
        var session = ChatSession.Restore(SampleLog);

        Assert.That(session.Messages, Is.EqualTo(SampleLog));

        session.AppendUser("another question");

        Assert.That(session.Messages, Has.Count.EqualTo(SampleLog.Length + 1));
    }

    [Test]
    public void Restore_RejectsMessagesWithoutASystemMessageFirst()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => ChatSession.Restore([]), Throws.ArgumentException);
            Assert.That(() => ChatSession.Restore([new ChatMessage(ChatRole.User, "hi")]), Throws.ArgumentException);
        });
    }

    [Test]
    public void EstimatedInputTokens_IsTheSameForRestoredMessages()
    {
        var session = new ChatSession("12345678");
        Assert.That(session.EstimatedInputTokens, Is.EqualTo(2));

        session.AppendUser("1234", [new ChatImage("image/png", "QUJD")]);
        session.AppendAssistant("1234", [new LlmToolCallRequest("c1", "grep", """{"a":1}""")]);
        session.CloseOpenToolCalls();

        // 8 + 4 + 1000 for the image + 4 + 4 + 7 + the result, rounded up.
        var chars = 1027 + ChatSession.StoppedToolResult.Length;
        Assert.That(session.EstimatedInputTokens, Is.EqualTo((chars + 3) / 4));
        Assert.That(ChatSession.Restore(session.Messages).EstimatedInputTokens, Is.EqualTo(session.EstimatedInputTokens));
    }

    [Test]
    public void CloseOpenToolCalls_ChangesNothingWhenAllHaveResults()
    {
        var session = ChatSession.Restore(SampleLog);

        session.CloseOpenToolCalls();

        Assert.That(session.Messages, Is.EqualTo(SampleLog));
    }

    [Test]
    public void CloseOpenToolCalls_AddsTheMissingResultsAfterTheirCalls()
    {
        var session = new ChatSession("sys");
        session.AppendAssistant("", [Call("a"), Call("b"), Call("c")]);
        session.AppendToolResult("b", "result");
        session.AppendUser("next");
        session.AppendAssistant("", [Call("d")]);

        session.CloseOpenToolCalls();
        session.CloseOpenToolCalls();

        Assert.That(Results(session), Is.EqualTo(new[]
        {
            "System ", "Assistant ", "Tool b", "Tool a", "Tool c", "User ", "Assistant ", "Tool d",
        }));
        Assert.That(session.Messages[3].Content, Is.EqualTo("Stopped by the user before this finished."));
    }

    [Test]
    public void CloseOpenToolCalls_IsNotMisledByIdsThatAreUsedAgain()
    {
        var session = new ChatSession("sys");
        session.AppendAssistant("", [Call("a")]);
        session.AppendToolResult("a", "result");
        session.AppendAssistant("", [Call("a"), Call("a")]);
        session.AppendToolResult("a", "result");

        session.CloseOpenToolCalls();

        Assert.That(Results(session), Is.EqualTo(new[]
        {
            "System ", "Assistant ", "Tool a", "Assistant ", "Tool a", "Tool a",
        }));
        Assert.That(session.Messages[^1].Content, Is.EqualTo(ChatSession.StoppedToolResult));
    }

    private static LlmToolCallRequest Call(string id) => new(id, "read_file", "{}");

    private static List<string> Results(ChatSession session) =>
        session.Messages.Select(message => $"{message.Role} {message.ToolCallId}").ToList();
}
