namespace Raccacodey.Agent.Sessions;

/// <summary>
/// The one thing a chat can run at a time, which is a turn, a summary or an undo: whether one is running, how to stop
/// it, and whether the chat is closed, which lets nothing start.
/// </summary>
/// <remarks>
/// It has no lock of its own, but takes the chat's, like <see cref="ChatQuestions"/>, because the chat checks whether
/// it can start and sets up what it runs in the same hold of its lock.
/// </remarks>
/// <param name="gate">The chat's lock, which guards this too.</param>
internal sealed class ChatRunSlot(Lock gate)
{
    private CancellationTokenSource? _stop;
    private Task _run = Task.CompletedTask;

    /// <summary>Whether something runs, from <see cref="Start"/> until <see cref="End"/>. Needs the gate.</summary>
    public bool IsRunning { get; private set; }

    /// <summary>Whether the chat is closed. Needs the gate.</summary>
    public bool IsClosed { get; private set; }

    /// <summary>Whether <see cref="Start"/> may be called. Needs the gate.</summary>
    public bool CanStart => !IsRunning && !IsClosed;

    /// <summary>Whether the run has been asked to stop. Needs the gate.</summary>
    public bool IsStopRequested => _stop?.IsCancellationRequested ?? false;

    /// <summary>Runs something on the thread pool, with a token that <see cref="StopAsync"/> cancels. The chat counts
    /// as running until the run calls <see cref="End"/>. Needs the gate.</summary>
    /// <exception cref="InvalidOperationException">Unless <see cref="CanStart"/>.</exception>
    public Task Start(Func<CancellationToken, Task> run)
    {
        var token = Begin();
        // A search may never yield, which would freeze the window on the UI's thread.
        return _run = Task.Run(() => run(token), CancellationToken.None);
    }

    /// <summary>As above, with a result.</summary>
    public Task<T> Start<T>(Func<CancellationToken, Task<T>> run)
    {
        var token = Begin();
        var task = Task.Run(() => run(token), CancellationToken.None);
        _run = task;
        return task;
    }

    /// <summary>Ends what <see cref="Start"/> started. Only for the run, at its end. Needs the gate.</summary>
    public void End() => IsRunning = false;

    /// <summary>Asks the run to stop, and returns at once. The task ends with the run.</summary>
    public Task StopAsync()
    {
        lock (gate)
        {
            // Not Cancel, which would run what is waiting for the token on this thread.
            if (IsRunning) _ = _stop!.CancelAsync();
            return _run;
        }
    }

    /// <summary>Lets nothing start any more. Doesn't stop the run.</summary>
    public void Close()
    {
        lock (gate) IsClosed = true;
    }

    /// <summary>Undoes <see cref="Close"/>.</summary>
    public void Reopen()
    {
        lock (gate) IsClosed = false;
    }

    private CancellationToken Begin()
    {
        if (!CanStart) throw new InvalidOperationException("The chat is running or closed.");

        IsRunning = true;
        _stop = new CancellationTokenSource();
        return _stop.Token;
    }
}
