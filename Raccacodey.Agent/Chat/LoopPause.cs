namespace Raccacodey.Agent.Chat;

/// <summary>Pauses an <see cref="AgentLoop"/> and lets it go on. Can be used from any thread.</summary>
public sealed class LoopPause
{
    private readonly Lock _gate = new();
    private CancellationTokenSource _paused = new();
    private TaskCompletionSource _resumed = NewSignal();

    /// <summary>Cancelled by the next pause. While paused, it is the one that has been cancelled.</summary>
    internal CancellationToken Token
    {
        get { lock (_gate) return _paused.Token; }
    }

    /// <summary>Takes effect at once, and returns without waiting for anything. Does nothing while
    /// paused.</summary>
    internal void Pause()
    {
        lock (_gate)
        {
            // Not Cancel, which would run what is waiting for the token on this thread. The token counts as
            // cancelled from here on all the same.
            if (!_paused.IsCancellationRequested) _ = _paused.CancelAsync();
        }
    }

    /// <summary>Does nothing unless paused.</summary>
    internal void Resume()
    {
        lock (_gate)
        {
            if (!_paused.IsCancellationRequested) return;
            _paused = new CancellationTokenSource();
            _resumed.SetResult();
            _resumed = NewSignal();
        }
    }

    /// <summary>Waits while paused, and returns the <see cref="Token"/> that the next pause cancels.</summary>
    internal async Task<CancellationToken> WaitAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task resumed;
            lock (_gate)
            {
                if (!_paused.IsCancellationRequested) return _paused.Token;
                resumed = _resumed.Task;
            }
            await resumed.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    // Otherwise the loop would go on inside Resume.
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
