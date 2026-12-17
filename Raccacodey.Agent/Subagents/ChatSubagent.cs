using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Subagents;

/// <summary>
/// The subagent of a chat, from its start until the main model has been told how it ended. There is one at a time,
/// and only the run of the chat starts and ends it.
/// </summary>
/// <remarks>
/// It has no lock of its own, but takes the chat's, because the chat checks it together with its own fields under
/// that: <see cref="LiveChat.Interrupt"/> checks it and takes the chat's question away in one go, and a question checks
/// its pause before it is shown. A second lock would need an order between them.
/// </remarks>
/// <param name="gate">The chat's lock, which guards the subagent too.</param>
internal sealed class ChatSubagent(ISubagentHost chat, Lock gate, ChatDependencies dependencies)
{
    // Guarded by the gate. Only the run sets it.
    private ActiveSubagent? _active;

    /// <summary>The run of the subagent, or null when there is none. Needs the gate.</summary>
    public SubagentRun? Run => _active?.Run;

    /// <summary>Like <see cref="Run"/>, and takes the gate itself.</summary>
    public SubagentRun? GetRun()
    {
        lock (gate) return _active?.Run;
    }

    /// <summary>Asks the subagent to stop, as the user did, if its turn is this one.</summary>
    public void StopByUser(ChatTurn turn)
    {
        lock (gate)
        {
            if (_active?.Run.Turn == turn) _active.Run.Stop(byUser: true);
        }
    }

    /// <summary>The main model has been told about a process with this name. Needs the gate.</summary>
    public void ForgetReplaced(string name) => _active?.Processes.ForgetReplaced(name);

    /// <summary>Whether a result belongs to the call that started the subagent, if that hasn't been taken yet. Servers
    /// can use an id again, but the card of a later call is found first.</summary>
    public bool IsOnCard(ChatTurn turn, ToolCallResultEvent result) =>
        Get() is { } subagent && turn.FindPendingToolCall(result.CallId) == subagent.Card;

    /// <summary>Runs a subagent on the card of the call that is running, and waits until it has ended or the user has
    /// interrupted it. Only called by the tool, while the run waits for it.</summary>
    /// <param name="cancellationToken">That of the run.</param>
    public async Task<ToolResult> RunAsync(TurnRun run, string prompt, CancellationToken cancellationToken)
    {
        if (Get() is not null)
        {
            return ToolResult.Error("There is already a subagent, which is paused. It goes on by itself once you have "
                + "finished your reply. Use stop_subagent first if the user wants another one instead.");
        }

        var turn = new ChatTurn(prompt);
        var processes = new SubagentProcesses(chat.Processes);
        var context = chat.CreateToolContext(
            run, turn,
            new ProcessAccess(
                dependencies.Processes,
                (process, isNew) =>
                {
                    lock (gate) processes.Follow(process, isNew);
                    // At once, as for the main model.
                    chat.Save(includingChat: false);
                },
                process =>
                {
                    lock (gate) processes.Unfollow(process);
                }));
        var systemPrompt = SystemPrompt.Build(
            dependencies.GetSettings().SystemPrompt, run.WorkingFolder, chat.AddedFolders, chat.ScratchFolder,
            run.Shell.Name, dependencies.ReadInstructions, isSubagent: true);
        // The call of run_subagent, which is running. Nothing is added to the turn meanwhile.
        var card = (ToolCallItem)run.Turn.LastItem!;
        var summarizer = new ContextSummarizer(
            () => chat.MaxContextTokens, () => dependencies.GetSettings().SummarizesLongChats, () => prompt,
            () => chat.GetFacts(run.Shell, turn, processes));
        var subagent = new ActiveSubagent(
            new SubagentRun(
                turn, systemPrompt, run.Client, dependencies.Tools, context,
                () => dependencies.GetSettings().GetMaxRoundTrips(), summarizer,
                async (question, token) =>
                    await chat.AskAsync(turn, question, token).ConfigureAwait(false) is (true, var goesOn) ? goesOn : null,
                ev =>
                {
                    if (ev is ToolCallResultEvent) chat.Save(includingChat: true);
                    chat.RaiseChanged();
                },
                cancellationToken),
            card, processes);

        card.Subagent = turn;
        // From here on, a message can interrupt it.
        lock (gate) _active = subagent;
        // So that the card is still there if the app ends before the first result.
        chat.Save(includingChat: true);
        chat.RaiseChanged();

        subagent.Ended = RunOnCardAsync(subagent);
        if (await WaitAsync(subagent).ConfigureAwait(false) is { } message)
        {
            lock (gate)
            {
                chat.AddProcessNotes();
                return ToolResult.Ok(
                    $"The subagent is paused, because the user sent this message:\n\n{chat.Notes.Take()}{message}\n\n"
                    + "Answer it. The subagent goes on by itself once you have finished your reply, and you get its result then.\n"
                    + "Use stop_subagent if the user wants it to stop.") with
                {
                    ErrorForLaterCalls =
                        "This wasn't run, because the user sent a message. Call it again if it is still needed.",
                };
            }
        }
        return await TakeEndAsync(subagent, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Lets the paused subagent go on after a reply of the main model, and returns the next message for it:
    /// the result, or another message of the user. Only for the run, while there is a subagent.</summary>
    public async Task<string> GoOnAsync(ChatTurn turn, CancellationToken cancellationToken)
    {
        var subagent = Get() ?? throw new InvalidOperationException("There is no subagent to go on with.");
        turn.Activity = TurnActivity.RunningTools;
        subagent.Run.Resume();
        chat.RaiseChanged();

        if (await WaitAsync(subagent).ConfigureAwait(false) is { } message)
        {
            lock (gate)
            {
                chat.AddProcessNotes();
                return chat.Notes.Take("The subagent is paused. It goes on by itself once you have finished your reply, "
                    + "and you get its result then. Use stop_subagent if the user wants it to stop.") + message;
            }
        }
        var result = await TakeEndAsync(subagent, cancellationToken).ConfigureAwait(false);
        return $"[Note: {SubagentEnd.FinishedNote}]\n\n{result.Content}";
    }

    /// <summary>Stops the paused subagent. Only called by the tool, while the run waits for it.</summary>
    public async Task<ToolResult> StopAsync()
    {
        if (Get() is not { } subagent) return ToolResult.Error("There is no subagent to stop.");

        subagent.Run.Stop(byUser: false);
        var end = await subagent.Ended.ConfigureAwait(false);
        lock (gate)
        {
            _active = null;
            var text = end.ToToolResult(DescribeWork(subagent)).Content;
            // The tool that was running during the pause can have been subagent_result.
            return ToolResult.Ok(end.Outcome == SubagentOutcome.Result ? $"{SubagentEnd.FinishedNote}\n\n{text}" : text);
        }
    }

    /// <summary>Stops a subagent that is left at the end of the turn, and waits until it has ended. The main model is
    /// told with the next message, because there is no result to say it in.</summary>
    public async Task EndAsync()
    {
        if (Get() is not { } subagent) return;

        subagent.Run.Stop(byUser: false);
        var end = await subagent.Ended.ConfigureAwait(false);
        lock (gate)
        {
            _active = null;
            foreach (var note in end.ToNotes(DescribeWork(subagent))) chat.AddNote(note);
        }
    }

    /// <summary>Has the model told about a subagent that was working when the app ended. This doesn't save the
    /// chat, so the next load can find the same again, and by then the notes may have been saved.</summary>
    // Only for the constructor of the chat.
    public void AddNotesAboutInterrupted(SavedTurn turn)
    {
        var interrupted = turn.Items.OfType<SavedToolCall>()
            .Select(call => call.Subagent)
            .FirstOrDefault(subagent => subagent is { Status: TurnStatus.Running });
        if (interrupted is null || chat.Notes.Contains(SubagentEnd.StoppedNote)) return;

        chat.AddNote(SubagentEnd.StoppedNote);
        // Its processes have ended with the app, and get notes of their own.
        foreach (var fact in SubagentEnd.DescribeFiles(interrupted.ToTurn(), chat.GetShownPath)) chat.AddNote(fact);
    }

    private ActiveSubagent? Get()
    {
        lock (gate) return _active;
    }

    /// <summary>Works until the subagent has ended, and then puts the result on its card, which can be before the main
    /// model gets it.</summary>
    private async Task<SubagentEnd> RunOnCardAsync(ActiveSubagent subagent)
    {
        var end = await subagent.Run.RunAsync().ConfigureAwait(false);
        ToolResult result;
        lock (gate) result = end.ToToolResult(DescribeWork(subagent));
        subagent.Card.Finish(result.IsError, result.Content);
        chat.RaiseChanged();
        return end;
    }

    /// <summary>Returns the message of the user that interrupts the subagent, or null once it has ended.</summary>
    private static async Task<string?> WaitAsync(ActiveSubagent subagent)
    {
        var interruption = subagent.Run.Interruption;
        await Task.WhenAny(subagent.Ended, interruption).ConfigureAwait(false);
        // If both have happened, the message came first, and the main model has to answer it.
        return interruption.IsCompleted ? await interruption.ConfigureAwait(false) : null;
    }

    /// <summary>What the main model is told about a subagent that has ended. Throws if it was stopped together with the
    /// turn, and then leaves it to <see cref="EndAsync"/>.</summary>
    private async Task<ToolResult> TakeEndAsync(ActiveSubagent subagent, CancellationToken cancellationToken)
    {
        var end = await subagent.Ended.ConfigureAwait(false);
        if (end.Outcome == SubagentOutcome.Stopped) throw new OperationCanceledException(cancellationToken);
        lock (gate)
        {
            _active = null;
            return end.ToToolResult(DescribeWork(subagent));
        }
    }

    /// <summary>The files that a subagent changed and the processes it left running, for
    /// <see cref="SubagentEnd"/>.</summary>
    // Needs the gate.
    private string[] DescribeWork(ActiveSubagent subagent) =>
    [
        .. SubagentEnd.DescribeFiles(subagent.Run.Turn, chat.GetShownPath),
        .. SubagentEnd.DescribeProcesses(subagent.Processes.GetRunning()),
    ];

    /// <param name="Card">The call that started it. It stays open until the subagent has ended.</param>
    private sealed record ActiveSubagent(SubagentRun Run, ToolCallItem Card, SubagentProcesses Processes)
    {
        /// <summary>Set before the run waits for it.</summary>
        public Task<SubagentEnd> Ended { get; set; } = null!;
    }
}
