using System.Text.Json.Serialization;
using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Processes;

namespace Raccacodey.Agent.Sessions;

/// <summary>What <c>session.json</c> holds.</summary>
/// <param name="Title">What the chat is called in the list: <paramref name="CustomTitle"/> if there
/// is one, otherwise made from the first message.</param>
/// <param name="Updated">When the last turn started or ended.</param>
/// <param name="CustomTitle">The name the user gave the chat.</param>
/// <param name="Folder">The working folder. Null means the scratch folder.</param>
/// <param name="AddedFolders">The chat's other folders. Null when there are none.</param>
/// <param name="Notes">What the model will be told with the next message. Null when there is
/// nothing.</param>
/// <param name="Shell">The shell that the model was last told about, also in
/// <paramref name="Notes"/>. Null in chats from before there were commands.</param>
/// <param name="Processes">The background processes that the model was given and believes to be running. Null when
/// there are none.</param>
/// <param name="ReasoningEffort">The level that was chosen for this chat. Null when it uses that of the
/// settings.</param>
internal sealed record SavedSession(
    int SchemaVersion,
    Guid Id,
    string Title,
    DateTimeOffset Created,
    DateTimeOffset Updated,
    string? CustomTitle = null,
    string? Folder = null,
    IReadOnlyList<string>? AddedFolders = null,
    IReadOnlyList<string>? Notes = null,
    ShellKind? Shell = null,
    IReadOnlyList<SavedProcess>? Processes = null,
    SavedReasoningEffort? ReasoningEffort = null);

/// <param name="Id">That of a <see cref="BackgroundProcess"/>, which can be from an earlier run of the
/// app.</param>
internal sealed record SavedProcess(Guid Id, string Name);

/// <summary>A reasoning effort that was chosen for one chat, with the server and model it was chosen for. It doesn't
/// count for others, which may not have the level.</summary>
/// <param name="Level">As in <see cref="ServerSettings.ReasoningEffort"/>, but never blank.</param>
internal sealed record SavedReasoningEffort(string Level, string Url, string? Model = null)
{
    /// <summary>Whether it was chosen for the model of this server.</summary>
    public bool IsFor(ServerSettings server) => Url == server.Url && Model == server.Model;
}

/// <summary>What <c>chat.json</c> holds. Both lists are needed, because neither can be made from the
/// other: the messages have no reasoning or errors, and the turns don't have the text exactly as the
/// model got it. Images are files beside it, which <see cref="ChatStore"/> reads and writes, and the file only names
/// them, as a <see cref="SavedImage"/>.</summary>
internal sealed record SavedChat(
    int SchemaVersion,
    IReadOnlyList<ChatMessage> Messages,
    IReadOnlyList<SavedTurn> Turns);

/// <summary>How <c>chat.json</c> names an image.</summary>
/// <param name="File">The name of its file in the chat's images folder.</param>
internal sealed record SavedImage(string MimeType, string File);

/// <param name="Images">Those the user sent with the message. Null when there are none.</param>
/// <param name="MissingImages">How many images of the message weren't there when the chat was read.</param>
internal sealed record SavedTurn(
    string UserMessage,
    TurnStatus Status,
    IReadOnlyList<SavedTurnItem> Items,
    string? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsUndone = false,
    IReadOnlyList<ChatImage>? Images = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int MissingImages = 0)
{
    /// <summary>The error of a turn that was still running when it was last saved.</summary>
    public const string InterruptedError = "Interrupted: the app closed before this finished.";

    /// <summary>Without text that the model is still writing, because the messages don't have it either, and without
    /// a summary that isn't complete, because the messages are still those it would replace.</summary>
    public static SavedTurn From(ChatTurn turn) => new(
        turn.UserMessage, turn.Status,
        [
            .. turn.Items
                .Where(item => item is not (AssistantTextItem { IsComplete: false } or SummaryItem { IsComplete: false }))
                .Select(SavedTurnItem.From),
        ],
        turn.Error, turn.IsUndone, turn.Images.Count > 0 ? turn.Images : null, turn.MissingImages);

    public ChatTurn ToTurn()
    {
        var turn = new ChatTurn(UserMessage, Images) { IsUndone = IsUndone, MissingImages = MissingImages };
        foreach (var item in Items) turn.AddItem(item.ToItem());
        turn.CompleteText();

        switch (Status)
        {
            case TurnStatus.Completed:
                turn.Complete(TurnCompletionReason.AssistantReply);
                break;
            case TurnStatus.RoundTripLimitReached:
                turn.Complete(TurnCompletionReason.RoundTripLimitReached);
                break;
            case TurnStatus.Stopped:
                turn.Stop();
                break;
            case TurnStatus.Failed:
                turn.Fail(Error ?? "Unknown error.");
                break;
            default:
                turn.Fail(InterruptedError);
                break;
        }
        return turn;
    }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(SavedText), "text")]
[JsonDerivedType(typeof(SavedReasoning), "reasoning")]
[JsonDerivedType(typeof(SavedToolCall), "tool")]
[JsonDerivedType(typeof(SavedUserMessage), "user")]
[JsonDerivedType(typeof(SavedSummary), "summary")]
internal abstract record SavedTurnItem
{
    public static SavedTurnItem From(ChatTurnItem item) => item switch
    {
        AssistantTextItem text => new SavedText(text.Text),
        ReasoningItem reasoning => new SavedReasoning(reasoning.Text),
        UserMessageItem message => new SavedUserMessage(message.Text),
        SummaryItem summary => new SavedSummary(summary.Text),
        ToolCallItem call => new SavedToolCall(
            call.CallId, call.ToolName, call.ArgumentsJson, call.State, call.Result, call.Change,
            call.Subagent is { } subagent ? SavedTurn.From(subagent) : null),
        _ => throw new ArgumentException($"There is no saved form of {item.GetType().Name}.", nameof(item)),
    };

    public abstract ChatTurnItem ToItem();
}

internal sealed record SavedText(string Text) : SavedTurnItem
{
    public override ChatTurnItem ToItem() => new AssistantTextItem(Text);
}

internal sealed record SavedReasoning(string Text) : SavedTurnItem
{
    public override ChatTurnItem ToItem() => new ReasoningItem(Text);
}

/// <summary>A summary that has replaced the older messages.</summary>
internal sealed record SavedSummary(string Text) : SavedTurnItem
{
    public override ChatTurnItem ToItem() => new SummaryItem(Text);
}

/// <summary>A message that the user sent while the turn was running.</summary>
internal sealed record SavedUserMessage(string Text) : SavedTurnItem
{
    public override ChatTurnItem ToItem() => new UserMessageItem(Text);
}

/// <param name="Subagent">The work of the subagent that the call started. Null if it started none, and in
/// chats from before there were subagents.</param>
internal sealed record SavedToolCall(
    string CallId,
    string ToolName,
    string ArgumentsJson,
    ToolCallState State,
    string? Result = null,
    FileChange? Change = null,
    SavedTurn? Subagent = null) : SavedTurnItem
{
    public override ChatTurnItem ToItem()
    {
        var call = new ToolCallItem(CallId, ToolName, ArgumentsJson)
        {
            Change = Change,
            Subagent = Subagent?.ToTurn(),
        };
        if (State != ToolCallState.Pending) call.Finish(State == ToolCallState.Failed, Result);
        return call;
    }
}
