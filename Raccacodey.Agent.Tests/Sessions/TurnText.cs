using Raccacodey.Agent.Sessions;

namespace Raccacodey.Agent.Tests.Sessions;

/// <summary>Writes out a turn, so that tests can compare all of it at once.</summary>
internal static class TurnText
{
    public static string[] Describe(ChatTurn turn) => turn.Items.Select(item => item switch
    {
        AssistantTextItem text => $"text{(text.IsComplete ? "" : " (open)")}: {text.Text}",
        ReasoningItem reasoning => $"reasoning{(reasoning.IsComplete ? "" : " (open)")}: {reasoning.Text}",
        SummaryItem summary => $"summary{(summary.IsComplete ? "" : " (open)")}: {summary.Text}",
        ToolCallItem call => $"{call.ToolName} {call.State}: {call.Result}",
        UserMessageItem message => $"user: {message.Text}",
        _ => item.ToString()!,
    }).ToArray();
}
