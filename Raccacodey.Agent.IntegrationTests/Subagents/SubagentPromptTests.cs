using System.Text.Json;
using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Commands;

namespace Raccacodey.Agent.IntegrationTests.Subagents;

/// <summary>What a subagent is told, and which tools it has.</summary>
public class SubagentPromptTests : SubagentTests
{
    private const string Paragraph =
        "You are working as a subagent on the task in the first message. Nobody can answer questions, so make "
        + "reasonable assumptions. When you have finished, call subagent_result with what the task asks for, what you "
        + "changed, and anything that is left to do. Keep it short and leave out the steps. Nothing else you write is "
        + "passed on.";

    private const string ParagraphOfTheChat =
        "When a task has several parts, or needs a lot of reading, give each part to a subagent with run_subagent, "
        + "one after the other. Let the subagent read the files it needs, instead of reading them here first. Keep "
        + "this chat for planning and for putting the results together. Do small tasks yourself.";

    [TestCase(null)]
    [TestCase("\nYou write games.\n\nBe brief.\n")]
    public async Task Paragraph_ComesAfterTheBuiltInTextOrTheUsersOwn(string? text)
    {
        Chats.Settings = Chats.Settings with { SystemPrompt = text };
        Work.WriteFile("AGENTS.md", "Use tabs.");
        Chat.AddFolder(Outside.Path);
        CallResult();

        await RunAsync();

        var shell = new ShellResolver().Resolve(null).Name;
        var expected = SystemPrompt.Build(text, Work.Path, [Outside.Path], Chat.ScratchFolder, shell);
        var start = text?.Trim() ?? SystemPrompt.BuiltInText;
        Assert.That(expected, Does.StartWith($"{start}\n\n{ParagraphOfTheChat}\n\nWorking folder: ").And.EndsWith("\n\nUse tabs."));
        foreach (var request in Main.Requests) Assert.That(request.Messages[0].Content, Is.EqualTo(expected));
        Assert.That(Sub.Requests[0].Messages[0].Content,
            Is.EqualTo($"{start}\n\n{Paragraph}{expected[$"{start}\n\n{ParagraphOfTheChat}".Length..]}"));
    }

    [Test]
    public async Task FolderThatWasAddedSince_IsInThePromptOfTheSubagent()
    {
        await SendAsync("one");
        Chat.AddFolder(Outside.Path);
        CallResult();

        await RunAsync();

        Assert.That(Sub.Requests[0].Messages[0].Content, Does.Contain($"You can also write in:\n- {Slashes(Outside.Path)}\n"));
        Assert.That(Main.Requests[^1].Messages[0].Content, Does.Not.Contain("You can also write in"));
    }

    [Test]
    public async Task Tools_AreThoseOfTheChatWithAnotherOneAtTheEnd()
    {
        CallResult();

        await RunAsync();

        var ofMain = Main.Requests[0].Tools.Select(tool => tool.Name).ToList();
        Assert.That(ofMain, Does.Contain("run_subagent").And.Not.Contain("subagent_result"));
        Assert.That(Sub.Requests[0].Tools.Select(tool => tool.Name),
            Is.EqualTo(ofMain.Where(name => name is not ("run_subagent" or "stop_subagent")).Append("subagent_result")));
        foreach (var tool in Main.Requests[0].Tools.Concat(Sub.Requests[0].Tools))
        {
            using var schema = JsonDocument.Parse(tool.ParametersJsonSchema);
            Assert.That(schema.RootElement.GetProperty("type").GetString(), Is.EqualTo("object"), tool.Name);
        }
    }

    [Test]
    public async Task RunSubagent_IsAnUnknownToolForASubagent()
    {
        Call(Sub, "run_subagent", new { prompt = "Do it for me." });
        CallResult();

        await RunAsync();

        Assert.That(SubCalls[0].Result, Is.EqualTo("Unknown tool 'run_subagent'."));
        Assert.That(SubCalls[0].Subagent, Is.Null);
        Assert.That(Card.Result, Is.EqualTo("It is there."));
    }

    [TestCase("{}", "Missing required argument 'prompt'.")]
    [TestCase("""{ "prompt": " \n" }""", "The prompt is empty.")]
    public async Task MissingPrompt_IsAnErrorWithoutASubagent(string arguments, string error)
    {
        Main.EnqueueToolCall("c", "run_subagent", arguments).EnqueueText("ok");

        await Chat.SendAsync("hi");

        Assert.That(Card.Result, Is.EqualTo(error));
        Assert.That(Card.Subagent, Is.Null);
    }
}
