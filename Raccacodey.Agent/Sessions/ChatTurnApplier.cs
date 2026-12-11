using Raccacodey.Agent.Chat;

namespace Raccacodey.Agent.Sessions;

/// <summary>Builds a <see cref="ChatTurn"/> from the events of the agent loop. A turn that is stopped
/// or fails has no event for it, so the caller ends those itself.</summary>
internal static class ChatTurnApplier
{
    public static void Apply(ChatTurn turn, ChatStreamEvent ev)
    {
        switch (ev)
        {
            case ModelRequestStartedEvent:
                turn.StartReply();
                turn.Activity = TurnActivity.ProcessingPrompt;
                break;

            case ReplyDroppedEvent:
                turn.DropReply();
                turn.Activity = TurnActivity.ProcessingPrompt;
                break;

            // The activity stays as it is, because a summary can also be written to a turn that has ended.
            case SummaryStartedEvent:
                turn.AddItem(new SummaryItem());
                break;

            case SummaryTokenEvent token:
                if (turn.LastItem is SummaryItem { IsComplete: false } summary) summary.Append(token.Delta);
                break;

            case SummaryCompleteEvent:
                if (turn.LastItem is SummaryItem { IsComplete: false } written) written.IsComplete = true;
                break;

            case SummaryDroppedEvent:
                turn.DropUnfinishedSummary();
                break;

            case ToolCallGenerationStartedEvent:
                // Shown from here on, because writing the arguments often takes longer than the call.
                turn.Activity = TurnActivity.RunningTools;
                break;

            case AssistantTokenEvent token:
                turn.Activity = TurnActivity.Idle;
                if (turn.LastItem is not AssistantTextItem { IsComplete: false } text)
                    turn.AddItem(text = new AssistantTextItem());
                text.Append(token.Delta);
                break;

            case ReasoningTokenEvent token:
                turn.Activity = TurnActivity.Idle;
                if (turn.LastItem is not ReasoningItem { IsComplete: false } reasoning)
                    turn.AddItem(reasoning = new ReasoningItem());
                reasoning.Append(token.Delta);
                break;

            case ReasoningCompleteEvent:
                if (turn.Items.OfType<ReasoningItem>().LastOrDefault() is { } ended) ended.IsComplete = true;
                break;

            case AssistantMessageEvent message:
                if (message.ToolCalls.Count == 0) turn.Activity = TurnActivity.Idle;
                turn.CompleteText();
                break;

            case ToolCallStartedEvent started:
                turn.Activity = TurnActivity.RunningTools;
                turn.AddItem(new ToolCallItem(started.CallId, started.ToolName, started.ArgumentsJson));
                break;

            case ToolCallResultEvent result:
                turn.FindPendingToolCall(result.CallId)?.Finish(result.IsError, result.Content);
                break;

            case TurnCompleteEvent complete:
                turn.Complete(complete.Reason);
                break;
        }
    }
}
