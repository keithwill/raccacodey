using System.Collections.Concurrent;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;

namespace Raccacodey.Agent.Tests.Sessions;

/// <summary>Keeps chats in memory, as the text that <see cref="ChatStore"/> would write, so that a chat read back
/// goes through the same JSON as on disk. Its data folder is a path that nothing creates.</summary>
internal sealed class MemoryChatStore : IChatStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, string> _sessions = [];
    private readonly Dictionary<Guid, string> _chats = [];
    private readonly Dictionary<Guid, Dictionary<string, byte[]>> _images = [];

    public AppPaths Paths { get; } =
        new(Path.Combine(Path.GetTempPath(), "raccacodey-memory-store", Guid.NewGuid().ToString()));

    public string DataFolder => Paths.Root;

    /// <summary>What <see cref="WriteChat"/> throws, if anything, before it keeps anything.</summary>
    public Exception? WriteChatFailure { get; set; }

    /// <summary>The chats whose scratch folders were asked for, once for each time.</summary>
    public ConcurrentQueue<Guid> ScratchFoldersCreated { get; } = [];

    /// <summary>The chats that were deleted, once for each time.</summary>
    public ConcurrentQueue<Guid> Deleted { get; } = [];

    public string GetScratchFolder(Guid id) => Paths.ScratchFolder(id);

    public string GetBackupsFolder(Guid id) => Paths.BackupsFolder(id);

    public void CreateScratchFolder(Guid id) => ScratchFoldersCreated.Enqueue(id);

    /// <summary>Those with both a session and a chat, as <see cref="ChatStore"/> lists only folders with
    /// <c>chat.json</c>.</summary>
    public IReadOnlyList<SavedSession> ReadSessions()
    {
        lock (_gate)
        {
            return [.. _sessions.Where(pair => _chats.ContainsKey(pair.Key))
                .Select(pair => ChatStore.DeserializeSession(pair.Value))];
        }
    }

    public SavedSession ReadSession(Guid id)
    {
        lock (_gate)
        {
            return ChatStore.DeserializeSession(_sessions.TryGetValue(id, out var json) ? json : throw Missing(id));
        }
    }

    public SavedChat ReadChat(Guid id)
    {
        string json;
        Dictionary<string, byte[]> images;
        lock (_gate)
        {
            json = _chats.TryGetValue(id, out var saved) ? saved : throw Missing(id);
            images = new(_images.GetValueOrDefault(id) ?? []);
        }
        return ChatStore.DeserializeChat(json, name => images.GetValueOrDefault(name));
    }

    public void WriteSession(SavedSession session)
    {
        var json = ChatStore.SerializeSession(session);
        lock (_gate) _sessions[session.Id] = json;
    }

    public void WriteChat(Guid id, SavedChat chat)
    {
        if (WriteChatFailure is { } failure) throw failure;

        var json = ChatStore.SerializeChat(chat);
        var images = ChatStore.ImagesOf(chat)
            .Select(image => (Name: ChatStore.GetFileName(image), Bytes: Convert.FromBase64String(image.Base64Data)))
            .ToList();
        lock (_gate)
        {
            if (!_images.TryGetValue(id, out var kept)) _images[id] = kept = [];
            foreach (var (name, bytes) in images) kept[name] = bytes;
            _chats[id] = json;
        }
    }

    /// <summary>There are none, because nothing is written to the disk.</summary>
    public bool HasScratchFiles(Guid id) => false;

    public void Delete(Guid id)
    {
        lock (_gate)
        {
            _sessions.Remove(id);
            _chats.Remove(id);
            _images.Remove(id);
        }
        Deleted.Enqueue(id);
    }

    /// <summary>The image files of a chat, by name.</summary>
    public IReadOnlyDictionary<string, byte[]> ImagesOf(Guid id)
    {
        lock (_gate) return new Dictionary<string, byte[]>(_images.GetValueOrDefault(id) ?? []);
    }

    /// <summary>What <c>chat.json</c> would hold, or null if there is none.</summary>
    public string? ChatJson(Guid id)
    {
        lock (_gate) return _chats.GetValueOrDefault(id);
    }

    /// <summary>What <c>session.json</c> would hold, or null if there is none.</summary>
    public string? SessionJson(Guid id)
    {
        lock (_gate) return _sessions.GetValueOrDefault(id);
    }

    // As File.ReadAllText would throw for a file that isn't there.
    private static FileNotFoundException Missing(Guid id) => new($"There is no saved chat {id}.");
}
