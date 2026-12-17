using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Subagents;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Sessions;

/// <summary>
/// The question that a tool of a chat, or its subagent, asks the user and waits for. There is one at a time.
/// </summary>
/// <remarks>
/// It has no lock of its own, but takes the chat's, like <see cref="ChatSubagent"/>: a question checks the subagent's
/// pause and is shown in one go under that lock, and <see cref="LiveChat.Interrupt"/> pauses the subagent and takes the
/// question away in one go under it too, so that a pause and a new question can't cross. A second lock would need an
/// order between them.
/// </remarks>
/// <param name="gate">The chat's lock, which guards the question too.</param>
/// <param name="isYoloModeOn">Whether YOLO mode is on in the settings now.</param>
/// <param name="raiseListItemChanged">Raises the chat's events after the question has changed. Called without the
/// gate.</param>
internal sealed class ChatQuestions(
    Lock gate, ChatSubagent subagent, Func<bool> isYoloModeOn, Action raiseListItemChanged)
{
    // Guarded by the gate.
    private UserQuestion? _question;
    // Takes the open question away, so that the tool checks again whether it has to ask. Null when nothing asks.
    private CancellationTokenSource? _withdrawal;

    /// <summary>The open question, or null. Needs the gate.</summary>
    public UserQuestion? Current => _question;

    /// <summary>Forgets the open question, which its tool no longer waits for. Needs the gate.</summary>
    public void Clear() => _question = null;

    /// <summary>Takes away the open question if it asks for a permission and YOLO mode is on, so that the tool goes
    /// on without it. Returns at once, from any thread.</summary>
    public void WithdrawAllowed()
    {
        CancellationTokenSource? withdrawal;
        lock (gate)
            withdrawal = _question is CommandQuestion or WriteQuestion or EditQuestion && isYoloModeOn() ? _withdrawal : null;
        if (withdrawal is null) return;

        // On another thread, because the tool goes on inside Cancel.
        _ = Task.Run(() =>
        {
            try
            {
                withdrawal.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The question was answered meanwhile.
            }
        });
    }

    /// <summary>Shows a question and waits for the answer. A pause of the subagent takes its question away, and then
    /// this returns without an answer. The caller has to check again whether it still has to ask, because the main model
    /// and the user can have changed that. Asking during a pause waits until the subagent goes on, and also returns
    /// without an answer. Only called by a tool, or by the subagent between its loops.</summary>
    public async Task<(bool IsAnswered, TAnswer? Answer)> AskAsync<TAnswer>(
        ChatTurn turn, UserQuestion<TAnswer> question, CancellationToken cancellationToken)
    {
        var run = subagent.GetRun();
        if (run?.Turn != turn) run = null;
        var paused = run?.Pause.Token ?? CancellationToken.None;
        if (paused.IsCancellationRequested)
        {
            await run!.Pause.WaitAsync(cancellationToken).ConfigureAwait(false);
            return default;
        }

        using var withdrawal = new CancellationTokenSource();
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, paused, withdrawal.Token);
        lock (gate)
        {
            // Interrupt holds the lock too. From then on, the main model can have a question here.
            if (paused.IsCancellationRequested) return default;
            question.IsFromSubagent = run is not null;
            turn.Activity = TurnActivity.WaitingForUser;
            _question = question;
            _withdrawal = withdrawal;
        }
        raiseListItemChanged();
        // YOLO mode can have been turned on after the tool checked, but before the question was there.
        WithdrawAllowed();
        try
        {
            var answer = await question.WaitAsync(ending.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return (true, answer);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return default;
        }
        finally
        {
            turn.Activity = TurnActivity.RunningTools;
            lock (gate)
            {
                if (_question == question) _question = null;
                if (_withdrawal == withdrawal) _withdrawal = null;
            }
            raiseListItemChanged();
        }
    }
}
