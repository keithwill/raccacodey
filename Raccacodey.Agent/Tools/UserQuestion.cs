namespace Raccacodey.Agent.Tools;

/// <summary>Something a tool asks the user, and waits for. The first answer counts, and any later one does
/// nothing, also one that comes after the turn was stopped.</summary>
public abstract class UserQuestion
{
    private protected UserQuestion(string toolName) => ToolName = toolName;

    /// <summary>The tool that is waiting.</summary>
    public string ToolName { get; }

    /// <summary>Whether a subagent is waiting, and not the main model.</summary>
    public bool IsFromSubagent { get; internal set; }
}

/// <summary>A <see cref="UserQuestion"/> with its kind of answer.</summary>
public abstract class UserQuestion<TAnswer> : UserQuestion
{
    // Otherwise the tool would go on inside the click that answers.
    private readonly TaskCompletionSource<TAnswer> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly Lock _gate = new();
    private bool _isClosed;

    private protected UserQuestion(string toolName) : base(toolName)
    {
    }

    /// <param name="before">Only run if the answer counts. If it throws, the question stays open.</param>
    private protected void Answer(TAnswer answer, Action? before = null)
    {
        lock (_gate)
        {
            if (_isClosed) return;
            before?.Invoke();
            _isClosed = true;
        }
        _answer.SetResult(answer);
    }

    /// <summary>Throws if it is cancelled before there is an answer. No answer counts after that.</summary>
    internal async Task<TAnswer> WaitAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                if (!_isClosed)
                {
                    _isClosed = true;
                    throw;
                }
            }
            // The answer came first, and only this wait was too slow to see it.
            return await _answer.Task.ConfigureAwait(false);
        }
    }
}
