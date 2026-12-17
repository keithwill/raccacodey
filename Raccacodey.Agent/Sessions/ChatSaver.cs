using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Sessions;

/// <summary>
/// Saves a chat to its store: the messages of the last snapshot, the notes that go with them, and what the chat
/// gives it of the rest. Can be used from any thread.
/// </summary>
/// <remarks>
/// It has its own lock, the save lock, because writes to the same file must not overlap, and it is taken before the
/// chat's. The chat's lock guards the snapshot, the notes and the error, as it does the chat's own fields, and this
/// class takes it for those, like <see cref="Subagents.ChatSubagent"/> does. What it saves of the chat it takes in one
/// go under that lock, with <c>getState</c>, so it never holds the chat's lock while it writes.
/// </remarks>
/// <param name="gate">The chat's lock.</param>
/// <param name="notes">The chat's notes, which the chat's lock guards.</param>
/// <param name="messages">The messages that are saved until the next <see cref="TakeSnapshot"/>. Null before the first
/// message.</param>
/// <param name="getState">What the chat saves, apart from its messages and notes. Called with the chat's lock held,
/// and returns null once the chat is closed, which saves nothing.</param>
internal sealed class ChatSaver(
    Guid id, IChatStore store, Lock gate, ChatNotes notes, IReadOnlyList<ChatMessage>? messages,
    Func<bool, ChatSaver.State?> getState)
{
    /// <summary>What a chat saves apart from its messages and notes, taken in one go under its lock.</summary>
    /// <param name="Session">Its <c>session.json</c>, without the notes.</param>
    /// <param name="Turns">Its turns, when <c>chat.json</c> is written too, or else null.</param>
    internal sealed record State(SavedSession Session, IReadOnlyList<ChatTurn>? Turns);

    // Held while saving, because writes to the same file must not overlap. Taken before the gate.
    private readonly Lock _saveGate = new();
    // Guarded by the gate. A copy of the messages, so that any thread can save them. Only the run replaces it.
    private IReadOnlyList<ChatMessage>? _messages = messages;
    // Guarded by the gate.
    private string? _error;
    // Only used under the save lock.
    private bool _isChatFileOld;

    /// <summary>Why the chat couldn't be saved the last time. Null when it is saved. Needs the gate.</summary>
    public string? Error => _error;

    /// <summary>Runs an action while no save is writing, and none can start before it has ended.</summary>
    public void BetweenSaves(Action action)
    {
        lock (_saveGate) action();
    }

    /// <summary>Makes the messages as they are now the ones that are saved. Only for the run.</summary>
    public void TakeSnapshot(ChatSession? session)
    {
        if (session is null) return;
        ChatMessage[] snapshot = [.. session.Messages];
        lock (gate)
        {
            _messages = snapshot;
            notes.MarkSnapshot();
        }
    }

    /// <summary>Saves the chat with the messages as they are now. Only for the run.</summary>
    public void SaveMessages(ChatSession? session)
    {
        TakeSnapshot(session);
        Save(includingChat: true);
    }

    /// <summary>Saves the chat, or only its <c>session.json</c>, with the messages of the last
    /// <see cref="TakeSnapshot"/>. A failure is kept in <see cref="Error"/>.</summary>
    public void Save(bool includingChat)
    {
        lock (_saveGate)
        {
            SavedSession session;
            IReadOnlyList<ChatMessage>? messages;
            IReadOnlyList<ChatTurn>? turns;
            int savedNotes;
            lock (gate)
            {
                if (getState(includingChat) is not { } state) return;
                messages = _messages;
                turns = state.Turns;
                // Notes are only left out together with the messages that have them.
                (savedNotes, var toSave) = notes.GetToSave(withChat: includingChat);
                session = state.Session with { Notes = toSave.Length > 0 ? toSave : null };
            }

            string? error = null;
            try
            {
                // In this order, so that a chat in the list always has its messages.
                if (includingChat)
                {
                    if (messages is null) throw new InvalidOperationException("It has no messages yet.");
                    _isChatFileOld = true;
                    store.WriteChat(id, new SavedChat(
                        ChatStore.SchemaVersion, messages, [.. turns!.Select(SavedTurn.From)]));
                    _isChatFileOld = false;
                    lock (gate) notes.Forget(savedNotes);
                }
                store.WriteSession(session);
            }
            catch (Exception ex)
            {
                // Whatever it is, the chat goes on, and the next save may work.
                error = $"This chat couldn't be saved: {ex.Message}";
            }

            lock (gate)
            {
                if (error is not null || !_isChatFileOld) _error = error;
            }
        }
    }
}
