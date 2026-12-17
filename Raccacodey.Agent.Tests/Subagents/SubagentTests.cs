using System.Text.Json;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Chat;
using Raccacodey.Agent.Tests.Sessions;
using Raccacodey.Agent.Tools;
using static Raccacodey.Agent.Tests.Sessions.TestChats;

namespace Raccacodey.Agent.Tests.Subagents;

/// <summary>For tests of a chat whose model runs a subagent with <see cref="Prompt"/>, kept in a
/// <see cref="MemoryChatStore"/>. Its tools are <see cref="TestChats.Tool"/>, <c>run_subagent</c> and
/// <c>stop_subagent</c>, and its folders are paths that are never created. The integration project has a base of the
/// same name with every real tool and folders on disk, for the tests about files, commands and processes.</summary>
public abstract class SubagentTests
{
    private protected const string Prompt = "Find it.\nThen say where.";

    /// <summary>What the main model is told after <c>StopSubagent</c>.</summary>
    private protected const string StoppedResult =
        "The user stopped the subagent before it had finished. Don't start it again unless they ask for it.";

    private protected const string StoppedNote = "[Note: The subagent was stopped before it had finished.]\n";

    /// <summary>The folder of the chat, which is never created.</summary>
    private protected static readonly string Work = Path.Combine(Path.GetTempPath(), "raccacodey-test", "work");

    /// <summary>Another folder, which is never created.</summary>
    private protected static readonly string Outside = Path.Combine(Path.GetTempPath(), "raccacodey-test", "outside");

    private protected MemoryChatStore Store { get; private set; } = null!;
    private protected TestChats Chats { get; private set; } = null!;
    private protected LiveChat Chat { get; private set; } = null!;

    /// <summary>The instructions that a chat finds in its working folder, by the folder. Only change it before the
    /// chat runs.</summary>
    private protected Dictionary<string, string> Instructions { get; } = [];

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
        Instructions.Clear();
        Store = new MemoryChatStore();
        Chats = new TestChats(Store, folder => Instructions.GetValueOrDefault(folder, ""));
        Chats.Tools = [Chats.Tool, new RunSubagentTool(), new StopSubagentTool()];
        Chats.Reload();
        Chat = Chats.Manager.Create();
        Chat.AddFolder(Work);
    }

    [TearDown]
    public async Task DeleteChat() => await Chats.DisposeAsync();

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

    private protected static string Slashes(string path) => path.Replace(Path.DirectorySeparatorChar, '/');
}
