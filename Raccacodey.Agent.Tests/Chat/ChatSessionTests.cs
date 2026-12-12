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
    public void AppendUser_AfterOnlyASummary_JoinsTheMessageToIt()
    {
        var session = new ChatSession("sys");
        session.AppendUser("hello");
        session.AppendAssistant("hi", []);
        session.ReplaceMessages(HistoryCut.Replace(session.Messages, "S", [], null));
        var image = new ChatImage("image/png", "QUJD");

        session.AppendUser("again", [image]);
        session.AppendAssistant("ok", []);
        session.AppendUser("more");

        Assert.That(session.Messages.Skip(1).Select(message => (message.Role, message.Content)), Is.EqualTo(new[]
        {
            (ChatRole.User, $"{HistoryCut.SummaryHeading}\n\nS\n\nagain"),
            (ChatRole.Assistant, "ok"),
            (ChatRole.User, "more"),
        }));
        Assert.That(session.Messages[1].Images, Is.EqualTo(new[] { image }));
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
    public void CountInputTokens_WithoutTheServersNumber_EstimatesTheMessagesAndTheTools()
    {
        var session = new ChatSession("12345678");
        session.AppendUser("1234");

        // 12 characters of messages, and 4 + 8 + 9 of the definition.
        Assert.That(session.CountInputTokens([Tool]), Is.EqualTo(9));
        Assert.That(session.CountInputTokens([]), Is.EqualTo(3));
        Assert.That(session.EstimatedInputTokens, Is.EqualTo(3));
    }

    [Test]
    public void CountInputTokens_IsTheServersNumberAndAnEstimateOfWhatWasAddedSince()
    {
        var session = new ChatSession("sys");
        session.AppendUser("hello");
        session.ReportInputTokens(500);

        Assert.That(session.CountInputTokens([Tool]), Is.EqualTo(500));

        session.AppendAssistant("1234", [new LlmToolCallRequest("c1", "grep", "{}")]);
        // A large result, which the server hasn't counted yet.
        session.AppendToolResult("c1", new string('x', 40_000));

        // 4 + 4 + 2 + 40,000 characters, rounded up.
        Assert.That(session.CountInputTokens([Tool]), Is.EqualTo(500 + 10_003));
    }

    [Test]
    public void CountInputTokens_IsNeverLessThanTheEstimateOfTheMessages()
    {
        var session = new ChatSession("sys");
        session.AppendUser(new string('x', 4000));

        // As a server might that only counts what wasn't in its cache.
        session.ReportInputTokens(10);

        Assert.That(session.CountInputTokens([Tool]), Is.EqualTo(session.EstimatedInputTokens).And.EqualTo(1001));
    }

    [Test]
    public void CountInputTokens_AfterReplacingMessages_IsAnEstimateAgain()
    {
        var session = ChatSession.Restore(SampleLog);
        session.ReportInputTokens(5000);

        session.ReplaceMessages([SampleLog[0], new ChatMessage(ChatRole.User, "1234")]);

        Assert.That(session.Messages, Is.EqualTo(new[] { SampleLog[0], new ChatMessage(ChatRole.User, "1234") }));
        // "you are a test" and "1234" are 18 characters, and the definition 21.
        Assert.That(session.CountInputTokens([Tool]), Is.EqualTo(10));
        Assert.That(session.EstimatedInputTokens, Is.EqualTo(5));

        session.ReportInputTokens(40);
        Assert.That(session.CountInputTokens([Tool]), Is.EqualTo(40));
    }

    [Test]
    public void ReplaceMessages_KeepsTheSystemMessage()
    {
        var session = ChatSession.Restore(SampleLog);

        Assert.Multiple(() =>
        {
            Assert.That(() => session.ReplaceMessages([]), Throws.ArgumentException);
            Assert.That(() => session.ReplaceMessages([new ChatMessage(ChatRole.System, "another")]), Throws.ArgumentException);
            Assert.That(session.Messages, Is.EqualTo(SampleLog));
        });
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

    [Test]
    public void RemoveImages_TakesThemOutOfTheLastUserMessage_AndLeavesTheText()
    {
        var earlier = new ChatImage("image/png", "QUJD");
        var image = new ChatImage("image/png", "QUJD");
        var other = new ChatImage("image/jpeg", "REVG");
        var session = new ChatSession("sys");
        session.AppendUser("first", [earlier]);
        session.AppendAssistant("seen", []);
        session.AppendUser("look", [image, other]);
        session.AppendAssistant("", [Call("a")]);
        session.AppendToolResult("a", "result");
        var tokens = session.EstimatedInputTokens;

        Assert.That(session.RemoveImages([image, other]), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(session.Messages[3].Content, Is.EqualTo("look"));
            Assert.That(session.Messages[3].Images, Is.Null);
            // An equal image in an earlier message worked, and stays.
            Assert.That(session.Messages[1].Images, Is.EqualTo(new[] { earlier }));
            Assert.That(session.Messages, Has.Count.EqualTo(6));
            Assert.That(session.EstimatedInputTokens, Is.EqualTo(tokens - 500));
        });
    }

    [Test]
    public void RemoveImages_KeepsThoseOfTheMessageThatWerentNamed()
    {
        var image = new ChatImage("image/png", "QUJD");
        var other = new ChatImage("image/jpeg", "REVG");
        var session = new ChatSession("sys");
        session.AppendUser("look", [image, other]);

        Assert.That(session.RemoveImages([image]), Is.True);

        Assert.That(session.Messages[1].Images, Is.EqualTo(new[] { other }));
    }

    [Test]
    public void RemoveImages_ChangesNothing_WhenNoMessageHasThem()
    {
        var image = new ChatImage("image/png", "QUJD");
        var session = new ChatSession("sys");
        session.AppendUser("look", [image]);
        session.AppendUser("again");

        Assert.Multiple(() =>
        {
            Assert.That(session.RemoveImages([new ChatImage("image/png", "QUJD")]), Is.False);
            Assert.That(session.RemoveImages([]), Is.False);
            Assert.That(session.Messages[1].Images, Is.EqualTo(new[] { image }));
        });
    }

    private static readonly ChatTool Tool = new("grep", "Searches", """{"a":"b"}""");

    private static LlmToolCallRequest Call(string id) => new(id, "read_file", "{}");

    private static List<string> Results(ChatSession session) =>
        session.Messages.Select(message => $"{message.Role} {message.ToolCallId}").ToList();
}
