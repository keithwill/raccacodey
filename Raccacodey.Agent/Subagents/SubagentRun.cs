using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Subagents;

/// <summary>One subagent of a chat, with messages of its own. It works until it calls <c>subagent_result</c>, forgets
/// that twice, or is stopped. A message of the user pauses it.</summary>
internal sealed class SubagentRun
{
    private const string Reminder =
        "You ended without calling subagent_result, so nothing was passed on. Call it now with your complete result.";

    private readonly ChatSession _session;
    private readonly SubagentResultTool _resultTool = new();
    private readonly AgentLoop _loop;
    private readonly ContextSummarizer _summarizer;
    private readonly Func<SubagentQuestion, CancellationToken, Task<bool?>> _ask;
    private readonly Action<ChatStreamEvent> _report;
    private readonly CancellationTokenSource _stop;

    // Guards the fields up to the empty line, and IsPaused of the turn. The chat's own lock can be held when this one
    // is taken, but not the other way around.
    private readonly Lock _gate = new();
    private bool _hasEnded;
    private bool _isStoppedByUser;
    private TaskCompletionSource<string> _interruption = NewInterruption();

    // The requests since the start, or since the user let it go on at the limit. The loop counts from zero each time
    // it is started, so it is told how many were made before that.
    private int _requests;
    private int _earlierRequests;
    private string? _lastMessage;
    // Of the last request, if that failed.
    private string? _error;

    /// <param name="turn">Where the work is shown. Its message is the prompt.</param>
    /// <param name="chatTools">The tools of the chat.</param>
    /// <param name="summarizer">Makes room in the subagent's context. Its message of the turn is the prompt.</param>
    /// <param name="ask">Shows the question and waits for the answer, which is whether to go on. Returns null if a
    /// pause took the question away.</param>
    /// <param name="report">Called after each event is on the turn.</param>
    /// <param name="cancellationToken">Stops the subagent together with the turn of the chat.</param>
    public SubagentRun(
        ChatTurn turn, string systemPrompt, IChatCompletionClient client, ToolSet chatTools, ToolContext toolContext,
        Func<int> getMaxRoundTrips, ContextSummarizer summarizer,
        Func<SubagentQuestion, CancellationToken, Task<bool?>> ask, Action<ChatStreamEvent> report,
        CancellationToken cancellationToken)
    {
        Turn = turn;
        _session = new ChatSession(systemPrompt);
        var tools = new ToolSet(
        [
            .. chatTools.Tools.Where(tool => tool.Name is not (RunSubagentTool.ToolName or StopSubagentTool.ToolName)),
            _resultTool,
        ]);
        _summarizer = summarizer;
        _loop = new AgentLoop(
            _session, client, tools, toolContext, () => getMaxRoundTrips() - _earlierRequests, Pause, summarizer);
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

    /// <summary>Only for waiting. <see cref="TryInterrupt"/> and <see cref="Resume"/> change it.</summary>
    public LoopPause Pause { get; } = new();

    /// <summary>Ends with the message of the user that pauses the subagent next. Once the subagent has ended, it
    /// stays as it is until <see cref="Resume"/>.</summary>
    public Task<string> Interruption
    {
        get { lock (_gate) return _interruption.Task; }
    }

    /// <summary>Whether <see cref="TryInterrupt"/> would do anything.</summary>
    public bool IsWorking
    {
        get { lock (_gate) return !_hasEnded && !Turn.IsPaused && !_stop.IsCancellationRequested; }
    }

    /// <summary>Pauses the subagent, and returns at once. Returns false if it isn't working. After true it can still
    /// end, if a tool is running that ends it.</summary>
    public bool TryInterrupt(string message)
    {
        lock (_gate)
        {
            if (!IsWorking) return false;
            Turn.IsPaused = true;
            Pause.Pause();
            _interruption.SetResult(message);
            return true;
        }
    }

    /// <summary>Lets the subagent go on, if it hasn't ended, and gets ready for another
    /// <see cref="Interruption"/>.</summary>
    public void Resume()
    {
        lock (_gate)
        {
            Turn.IsPaused = false;
            _interruption = NewInterruption();
            Pause.Resume();
        }
    }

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
            bool isStoppedByUser;
            lock (_gate) isStoppedByUser = _isStoppedByUser;
            return End(isStoppedByUser ? SubagentOutcome.StoppedByUser : SubagentOutcome.Stopped, _error);
        }
    });

    /// <summary>Asks the subagent to stop, also while it is paused, and returns at once. Does nothing if it has
    /// ended.</summary>
    /// <param name="byUser">Whether the user wants only the subagent to stop.</param>
    public void Stop(bool byUser)
    {
        lock (_gate)
        {
            if (_hasEnded || _stop.IsCancellationRequested) return;
            _isStoppedByUser = byUser;
            // Not Cancel, which would run what is waiting for the token on this thread.
            _ = _stop.CancelAsync();
        }
    }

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
                    return End(SubagentOutcome.Result, _resultTool.Result);

                case LoopEnd.Reply when wasReminded:
                    return End(SubagentOutcome.NoResult, _lastMessage);

                case LoopEnd.Reply:
                    wasReminded = true;
                    _session.AppendUser(Reminder);
                    break;

                default:
                    var error = end == LoopEnd.Error ? _error : null;
                    bool? goesOn;
                    do goesOn = await _ask(new SubagentQuestion(error), _stop.Token).ConfigureAwait(false);
                    while (goesOn is null);
                    if (goesOn is false) return End(SubagentOutcome.StoppedByUser, error);
                    if (end == LoopEnd.Limit) _requests = 0;
                    break;
            }
        }
    }

    /// <summary>Sends requests and runs tools until there is something to decide.</summary>
    private async Task<LoopEnd> RunLoopAsync()
    {
        _earlierRequests = _requests;
        // From the start of a request until its reply is in the history or dropped. A summary isn't one.
        var isRequesting = false;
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
                        isRequesting = true;
                        break;
                    case ReplyDroppedEvent:
                        _requests--;
                        isRequesting = false;
                        break;
                    case AssistantMessageEvent message:
                        isRequesting = false;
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
            if (isRequesting) _requests--;
            _error = LiveChat.Describe(ex, _summarizer.IsOn ? null : LiveChat.ContextFullError);
            Turn.DropUnfinishedText();
            return LoopEnd.Error;
        }
    }

    private SubagentEnd End(SubagentOutcome outcome, string? text)
    {
        // First, so that no message can interrupt it any more once the turn looks ended.
        lock (_gate)
        {
            _hasEnded = true;
            Turn.IsPaused = false;
        }
        if (outcome is SubagentOutcome.Result or SubagentOutcome.NoResult)
            Turn.Complete(TurnCompletionReason.AssistantReply);
        else
            Turn.Stop();
        return new SubagentEnd(outcome, text);
    }

    // Otherwise the run of the chat would go on inside TryInterrupt.
    private static TaskCompletionSource<string> NewInterruption() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
