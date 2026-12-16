namespace Raccacodey.Agent.Sessions;

/// <summary>
/// What the model hasn't been told yet, oldest first, and how far each of them has got: taken for a message, in the
/// messages of the last snapshot, and saved in <c>chat.json</c>. A note is only kept until <c>chat.json</c> has the
/// message that it went with. Not thread-safe: the chat's lock guards it.
/// </summary>
internal sealed class ChatNotes
{
    // The first _taken have been taken for a message, and the first _inSnapshot of those are in the snapshot.
    private readonly List<string> _notes = [];
    private int _taken;
    private int _inSnapshot;

    /// <param name="saved">The notes from <c>session.json</c>, none of which have been taken.</param>
    public ChatNotes(IEnumerable<string>? saved = null) => _notes.AddRange(saved ?? []);

    public bool Contains(string note) => _notes.Contains(note);

    public void Add(string note) => _notes.Add(note);

    /// <summary>The notes that haven't been taken, as the start of a message, and marks them as taken. Empty when there
    /// are none.</summary>
    /// <param name="last">Another one to put after them. It isn't kept, so it is lost if the message can't be
    /// saved.</param>
    public string Take(string? last = null)
    {
        string[] notes = [.. _notes.Skip(_taken), .. last is null ? Array.Empty<string>() : [last]];
        _taken = _notes.Count;
        return notes.Length > 0 ? string.Concat(notes.Select(note => $"[Note: {note}]\n")) + "\n" : "";
    }

    /// <summary>Records that the messages have just been copied for saving, so those taken so far are in that
    /// copy.</summary>
    public void MarkSnapshot() => _inSnapshot = _taken;

    /// <summary>The notes to write to <c>session.json</c>, and how many before them are left out, because
    /// <c>chat.json</c> is written as well and has their messages. Pass that number to <see cref="Forget"/> once it
    /// is.</summary>
    public (int LeftOut, string[] Notes) GetToSave(bool withChat)
    {
        var leftOut = withChat ? _inSnapshot : 0;
        return (leftOut, [.. _notes.Skip(leftOut)]);
    }

    /// <summary>Drops the first notes, once <c>chat.json</c> has the messages that they went with.</summary>
    public void Forget(int count)
    {
        _notes.RemoveRange(0, count);
        _taken -= count;
        _inSnapshot -= count;
    }
}
