using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Subagents;

/// <summary>One subagent of a chat, with messages of its own. It works until it calls <c>subagent_result</c>, forgets
/// that twice, or is stopped.</summary>
internal sealed class SubagentRun
{
    private const string Reminder =
        "You ended without calling subagent_result, so nothing was passed on. Call it now with your complete result.";

    private readonly ChatSession _session;
    private readonly SubagentResultTool _resultTool = new();
    private readonly AgentLoop _loop;
    private readonly Func<SubagentQuestion, CancellationToken, Task<bool>> _ask;
    private readonly Action<ChatStreamEvent> _report;
    private readonly CancellationTokenSource _stop;

    // The requests since the start, or since the user let it go on at the limit. The loop counts from zero each time
    // it is started, so it is told how many were made before that.
    private int _requests;
    private int _earlierRequests;
    private string? _lastMessage;
    // Of the last request, if that failed.
    private string? _error;

    /// <param name="turn">Where the work is shown. Its message is the prompt.</param>
    /// <param name="chatTools">The tools of the chat.</param>
    /// <param name="ask">Shows the question and waits for the answer, which is whether to go on.</param>
    /// <param name="report">Called after each event is on the turn.</param>
    /// <param name="cancellationToken">Stops the subagent together with the turn of the chat.</param>
    public SubagentRun(
        ChatTurn turn, string systemPrompt, IChatCompletionClient client, ToolSet chatTools, ToolContext toolContext,
        Func<int> getMaxRoundTrips, Func<SubagentQuestion, CancellationToken, Task<bool>> ask,
        Action<ChatStreamEvent> report, CancellationToken cancellationToken)
    {
        Turn = turn;
        _session = new ChatSession(systemPrompt);
        var tools = new ToolSet([.. chatTools.Tools.Where(tool => tool.Name != RunSubagentTool.ToolName), _resultTool]);
        _loop = new AgentLoop(_session, client, tools, toolContext, () => getMaxRoundTrips() - _earlierRequests);
        _ask = ask;
        _report = report;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    }

    private enum LoopEnd
    {
        Result,
        Reply,
        Limit,
        Error,
    }

    public ChatTurn Turn { get; }

    /// <summary>Works in a task of its own, which ends once <see cref="Turn"/> has ended. Only call it
    /// once.</summary>
    public Task<SubagentEnd> RunAsync() => Task.Run(async () =>
    {
        try
        {
            return await WorkAsync().ConfigureAwait(false);
        }
        catch (Exception) when (_stop.IsCancellationRequested)
        {
            return EndStopped(_error);
        }
    });

    /// <summary>Asks the subagent to stop, and returns at once. Does nothing if it has ended.</summary>
    // Not Cancel, which would run what is waiting for the token on this thread.
    public void Stop() => _ = _stop.CancelAsync();

    private async Task<SubagentEnd> WorkAsync()
    {
        _session.AppendUser(Turn.UserMessage);
        var wasReminded = false;
        while (true)
        {
            var end = await RunLoopAsync().ConfigureAwait(false);
            switch (end)
            {
                case LoopEnd.Result:
                    Turn.Complete(TurnCompletionReason.AssistantReply);
                    return new SubagentEnd(SubagentOutcome.Result, _resultTool.Result);

                case LoopEnd.Reply when wasReminded:
                    Turn.Complete(TurnCompletionReason.AssistantReply);
                    return new SubagentEnd(SubagentOutcome.NoResult, _lastMessage);

                case LoopEnd.Reply:
                    wasReminded = true;
                    _session.AppendUser(Reminder);
                    break;

                default:
                    var error = end == LoopEnd.Error ? _error : null;
                    if (!await _ask(new SubagentQuestion(error), _stop.Token).ConfigureAwait(false))
                        return EndStopped(error);
                    if (end == LoopEnd.Limit) _requests = 0;
                    break;
            }
        }
    }

    /// <summary>Sends requests and runs tools until there is something to decide.</summary>
    private async Task<LoopEnd> RunLoopAsync()
    {
        _earlierRequests = _requests;
        try
        {
            // Leaving this early ends the loop, so later calls in the same reply aren't run.
            await foreach (var ev in _loop.ContinueTurnAsync(_stop.Token).ConfigureAwait(false))
            {
                switch (ev)
                {
                    // Not for the turn, which only ends with the subagent.
                    case TurnCompleteEvent complete:
                        return complete.Reason == TurnCompletionReason.RoundTripLimitReached ? LoopEnd.Limit : LoopEnd.Reply;
                    case ModelRequestStartedEvent:
                        _requests++;
                        break;
                    case AssistantMessageEvent message:
                        _error = null;
                        if (!string.IsNullOrWhiteSpace(message.Content)) _lastMessage = message.Content.Trim();
                        break;
                }

                ChatTurnApplier.Apply(Turn, ev);
                _report(ev);
                if (_resultTool.Result is not null) return LoopEnd.Result;
            }
            throw new InvalidOperationException("The loop ended without saying why.");
        }
        catch (Exception ex) when (!_stop.IsCancellationRequested)
        {
            // If the user wants to try again, the request counts once.
            _requests--;
            _error = LiveChat.Describe(ex);
            Turn.DropUnfinishedText();
            return LoopEnd.Error;
        }
    }

    private SubagentEnd EndStopped(string? error)
    {
        Turn.Stop();
        return new SubagentEnd(SubagentOutcome.Stopped, error);
    }
}
