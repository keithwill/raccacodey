using System.Text.Json;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Chat;
using Raccacodey.Agent.Tests.Sessions;
using Raccacodey.Agent.IntegrationTests.Sessions;
using Raccacodey.Agent.IntegrationTests.Storage;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.IntegrationTests.Subagents;

/// <summary>For tests of a chat whose model runs a subagent with <see cref="Prompt"/>. Every tool is the real one,
/// apart from <see cref="TestChats.Tool"/>, and the folders are on disk. The tests that need neither are in the unit
/// project, on a base of the same name.</summary>
public abstract class SubagentTests
{
    private protected const string Prompt = "Find it.\nThen say where.";

    /// <summary>What the main model is told after <c>StopSubagent</c>.</summary>
    private protected const string StoppedResult =
        "The user stopped the subagent before it had finished. Don't start it again unless they ask for it.";

    private protected const string StoppedNote = "[Note: The subagent was stopped before it had finished.]\n";

    private protected TestChats Chats { get; private set; } = null!;
    private protected TemporaryFolder Work { get; private set; } = null!;
    private protected TemporaryFolder Outside { get; private set; } = null!;
    private protected LiveChat Chat { get; private set; } = null!;

    /// <summary>The replies of the main model.</summary>
    private protected FakeChatCompletionClient Main => Chats.Llm;

    /// <summary>The replies of the subagent.</summary>
    private protected FakeChatCompletionClient Sub => Chats.For(Prompt);

    /// <summary>The last call of <c>run_subagent</c>.</summary>
    private protected ToolCallItem Card =>
        Chat.Turns.SelectMany(turn => turn.Items).OfType<ToolCallItem>().Last(call => call.ToolName == "run_subagent");

    private protected ChatTurn SubTurn => Card.Subagent!;

    private protected IReadOnlyList<ToolCallItem> SubCalls => [.. SubTurn.Items.OfType<ToolCallItem>()];

    [SetUp]
    public void CreateChat()
    {
        Chats = DiskChats.Create();
        Chats.Tools =
        [
            Chats.Tool, new WriteFileTool(), new EditFileTool(), new RunCommandTool(),
            new StartProcessTool { WaitTime = TimeSpan.FromMilliseconds(50) }, new GetProcessOutputTool(),
            new StopProcessTool(), new RunSubagentTool(), new StopSubagentTool(),
        ];
        Chats.Reload();
        Work = new TemporaryFolder();
        Outside = new TemporaryFolder();
        Chat = Chats.Manager.Create();
        Chat.AddFolder(Work.Path);
    }

    [TearDown]
    public async Task DeleteChat()
    {
        await Chats.DisposeAsync();
        Work.Dispose();
        Outside.Dispose();
    }

    /// <summary>Makes the main model run the subagent, and then end the turn.</summary>
    private protected void ScriptRun()
    {
        Call(Main, "run_subagent", new { prompt = Prompt });
        Main.EnqueueText("ok");
    }

    private protected static void Call(FakeChatCompletionClient model, string tool, object arguments) =>
        model.EnqueueToolCall("c", tool, JsonSerializer.Serialize(arguments));

    private protected void CallResult(string result = "It is there.") => Call(Sub, "subagent_result", new { result });

    /// <summary>Has the main model run the subagent, which follows its script to the end.</summary>
    private protected async Task RunAsync()
    {
        ScriptRun();
        var sending = Chat.SendAsync("hi");
        await UntilAsync(() => sending.IsCompleted || Chat.Question is not null);
        Assert.That(Chat.Question, Is.Null);
        await sending;
        Assert.That(Chat.Turns[^1].Status, Is.EqualTo(TurnStatus.Completed), Chat.Turns[^1].Error);
    }

    private protected async Task<T> QuestionAsync<T>(UserQuestion? after = null) where T : UserQuestion
    {
        T? question = null;
        await UntilAsync(() => (question = Chat.Question as T) is not null && question != after, typeof(T).Name);
        return question!;
    }

    /// <summary>Sends a message that the main model only answers, and returns it as the model got it.</summary>
    private protected async Task<string> SendAsync(string message, LiveChat? chat = null)
    {
        Main.EnqueueText("ok");
        await (chat ?? Chat).SendAsync(message);
        return Main.Requests[^1].Messages[^1].Content;
    }

    /// <summary>Makes every call of <see cref="TestChats.Tool"/> go on until it is stopped.</summary>
    private protected void MakeToolHang() => Chats.Tool.Responder = async token =>
    {
        await Task.Delay(Timeout.Infinite, token);
        return ToolResult.Ok("never");
    };

    private protected void AllowCommands() =>
        Chats.Settings = Chats.Settings with { Permissions = new PermissionSettings(AllowAllCommands: true) };

    private protected static string Slashes(string path) => path.Replace(Path.DirectorySeparatorChar, '/');
}
