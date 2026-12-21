using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Sessions;

/// <summary>
/// The list of chats, and the chats that are open. A chat stays open, and keeps running, until it is
/// deleted or the app closes. Can be used from any thread. Only create it while holding the
/// <see cref="DataFolderLock"/>.
/// </summary>
public sealed class ChatManager
{
    private readonly ChatDependencies _dependencies;

    // Guards the fields below it. Never held while raising an event or using the disk. A chat's own
    // lock can be taken inside it, but not the other way around.
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, ChatListItem> _items;
    private readonly Dictionary<Guid, Task<LiveChat?>> _open = [];
    private readonly Dictionary<Guid, Task> _deletions = [];
    // What servers said about images, by server and model. Only answers, so that a server that didn't say, or wasn't
    // running, is asked again.
    private readonly Dictionary<ServerSettings, bool> _vision = [];
    // What servers last said about reasoning efforts, by server and model, with the number of the question. Also that a
    // server didn't say, because each is asked again anyway.
    private readonly Dictionary<ServerSettings, (int Question, ReasoningLevels? Levels)> _reasoningLevels = [];
    private int _reasoningQuestions;

    public ChatManager(
        ChatStore store, SettingsStore settings, ServerClientFactory clients, ServerProbe probe, ToolSet tools,
        ShellResolver shells, ProcessManager processes)
        : this(new ChatDependencies(
            store,
            tools,
            shells,
            processes,
            () => settings.Current,
            settings.Update,
            clients.CreateCompletionClient,
            server => probe.GetContextSizeAsync(server),
            server => probe.GetVisionAsync(server),
            server => probe.GetReasoningLevelsAsync(server),
            SystemPrompt.ReadInstructions))
    {
        // For as long as the app runs, like the manager.
        settings.Changed += OnSettingsChanged;
    }

    internal ChatManager(ChatDependencies dependencies)
    {
        var askVision = dependencies.GetVision;
        _dependencies = dependencies with { GetVision = server => GetVisionAsync(askVision, server) };
        _items = dependencies.Store.ReadSessions().ToDictionary(
            session => session.Id,
            session => new ChatListItem(
                session.Id, session.Title, session.Updated, session.Folder, IsRunning: false, IsWaiting: false));
    }

    /// <summary>Applies a change of the settings to the questions that are open. Returns at once.</summary>
    internal void OnSettingsChanged()
    {
        LiveChat[] chats;
        lock (_gate)
        {
            chats =
            [
                .. _open.Values
                    .Where(opened => opened.IsCompletedSuccessfully)
                    .Select(opened => opened.Result)
                    .OfType<LiveChat>(),
            ];
        }
        foreach (var chat in chats) chat.WithdrawAllowedQuestion();
    }

    /// <summary>How long <see cref="StopAllAsync"/> waits.</summary>
    internal TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>A snapshot of the list, newest first. A new chat is added with its first
    /// message.</summary>
    public IReadOnlyList<ChatListItem> Chats
    {
        get { lock (_gate) return [.. ChatFolderGroup.NewestFirst(_items.Values)]; }
    }

    /// <summary>A snapshot of the list, grouped as <see cref="ChatFolderGroup.Group"/> says. Same list as
    /// <see cref="Chats"/>, so it changes when that does.</summary>
    public IReadOnlyList<ChatFolderGroup> ChatsByFolder
    {
        get { lock (_gate) return ChatFolderGroup.Group(_items.Values); }
    }

    /// <summary>Raised on any thread after <see cref="Chats"/> has changed. Unlike
    /// <see cref="LiveChat.Changed"/> it isn't raised for every token. Handlers must return quickly
    /// and not throw.</summary>
    public event Action? Changed;

    /// <summary>Starts a new chat. Nothing is saved until its first message.</summary>
    public LiveChat Create() => Create(null);

    /// <summary>Starts a new chat whose working folder is <paramref name="folder"/>, which takes the
    /// place of the scratch folder until the chat has its first message. With no folder, it works in
    /// its scratch folder. Nothing is saved until the first message.</summary>
    public LiveChat Create(string? folder)
    {
        var chat = folder is null ? new LiveChat(_dependencies) : new LiveChat(_dependencies, folder);
        chat.ListItemChanged += OnListItemChanged;
        lock (_gate) _open[chat.Id] = Task.FromResult<LiveChat?>(chat);
        return chat;
    }

    /// <summary>Opens a chat from the list, reading it the first time. Returns null if it has been
    /// deleted, or if it can't be read. In that case it also leaves the list, but its files stay where
    /// they are.</summary>
    public Task<LiveChat?> OpenAsync(Guid id)
    {
        lock (_gate)
        {
            if (_open.TryGetValue(id, out var opened)) return opened;
            if (!_items.ContainsKey(id)) return Task.FromResult<LiveChat?>(null);
            return _open[id] = Task.Run(() => Load(id));
        }
    }

    /// <summary>Takes a chat off the list at once, stops it and the background processes in its scratch folder,
    /// and then removes its folder. If the folder can't be removed, the chat returns to the list and the task
    /// fails.</summary>
    public Task DeleteAsync(Guid id)
    {
        Task deletion;
        lock (_gate)
        {
            if (_deletions.TryGetValue(id, out var started)) return started;

            _items.Remove(id, out var item);
            _open.Remove(id, out var opened);
            _deletions[id] = deletion = Task.Run(() => DeleteAsync(id, item, opened));
        }
        Changed?.Invoke();
        return deletion;
    }

    /// <summary>Whether deleting a chat would delete files in its scratch folder. Doesn't open the
    /// chat.</summary>
    public bool HasScratchFiles(Guid id) => _dependencies.Store.HasScratchFiles(id);

    /// <summary>The names of the background processes that deleting a chat would stop, because they run in its
    /// scratch folder. Doesn't open the chat.</summary>
    public IReadOnlyList<string> GetScratchProcesses(Guid id) =>
        [.. FindScratchProcesses(id).Select(process => process.Name)];

    /// <summary>Stops every chat and waits for their last saves, and for chats that are being deleted,
    /// but for no more than 5 seconds. For when the app closes.</summary>
    public async Task StopAllAsync()
    {
        Task[] ending;
        lock (_gate)
        {
            ending =
            [
                .. _open.Values
                    .Where(opened => opened.IsCompletedSuccessfully)
                    .Select(opened => opened.Result)
                    .OfType<LiveChat>()
                    .Select(chat => chat.StopAsync()),
                .. _deletions.Values,
            ];
        }
        await Task.WhenAny(Task.WhenAll(ending), Task.Delay(StopTimeout)).ConfigureAwait(false);
    }

    /// <summary>Asks the server which reasoning efforts its model has, every time, because a local server can be
    /// restarted with another model at the same address. Null when it doesn't say. Never fails.</summary>
    public async Task<ReasoningLevels?> AskReasoningLevelsAsync(ServerSettings server)
    {
        ArgumentNullException.ThrowIfNull(server);
        var key = server.ToKey();
        int question;
        lock (_gate) question = ++_reasoningQuestions;

        var levels = await _dependencies.GetReasoningLevels(server).ConfigureAwait(false);
        lock (_gate)
        {
            // A later question can have been answered in the meantime.
            if (_reasoningLevels.TryGetValue(key, out var last) && last.Question > question) return last.Levels;
            _reasoningLevels[key] = (question, levels);
        }
        return levels;
    }

    /// <summary>What <see cref="AskReasoningLevelsAsync"/> last found for the server and model, to show while it asks
    /// again.</summary>
    /// <param name="levels">Null if the server didn't say.</param>
    /// <returns>False if there is no answer yet.</returns>
    public bool TryGetReasoningLevels(ServerSettings server, out ReasoningLevels? levels)
    {
        ArgumentNullException.ThrowIfNull(server);
        lock (_gate)
        {
            var isKnown = _reasoningLevels.TryGetValue(server.ToKey(), out var last);
            levels = last.Levels;
            return isKnown;
        }
    }

    /// <summary>Asks the server whether it takes images, once for each server and model.</summary>
    private async Task<bool?> GetVisionAsync(Func<ServerSettings, Task<bool?>> ask, ServerSettings server)
    {
        var key = server.ToKey();
        lock (_gate)
        {
            if (_vision.TryGetValue(key, out var known)) return known;
        }

        var vision = await ask(server).ConfigureAwait(false);
        if (vision is { } answer)
        {
            lock (_gate) _vision[key] = answer;
        }
        return vision;
    }

    private LiveChat? Load(Guid id)
    {
        try
        {
            var store = _dependencies.Store;
            var chat = new LiveChat(_dependencies, store.ReadSession(id), store.ReadChat(id));
            chat.ListItemChanged += OnListItemChanged;
            return chat;
        }
        catch (Exception)
        {
            // Whatever is wrong with the files, the chat can't be shown.
            lock (_gate)
            {
                _open.Remove(id);
                _items.Remove(id);
            }
            Changed?.Invoke();
            return null;
        }
    }

    private async Task DeleteAsync(Guid id, ChatListItem? item, Task<LiveChat?>? opened)
    {
        var chat = opened is null ? null : await opened.ConfigureAwait(false);
        try
        {
            if (chat is not null) await chat.CloseAsync().ConfigureAwait(false);
            // Now that the chat can't start any more. On Windows, the folder can't be removed while they run.
            await Task.WhenAll(FindScratchProcesses(id).Select(_dependencies.Processes.StopAsync)).ConfigureAwait(false);
            _dependencies.Store.Delete(id);
            lock (_gate) _deletions.Remove(id);
        }
        catch (Exception)
        {
            chat?.Reopen();
            lock (_gate)
            {
                _deletions.Remove(id);
                if (chat is not null) _open[id] = opened!;
                if (chat is { HasStarted: true }) _items[id] = chat.ListItem;
                else if (item is not null) _items[id] = item;
            }
            Changed?.Invoke();
            throw;
        }
    }

    /// <summary>Those that haven't ended, and whose directory is a chat's scratch folder or in it.</summary>
    private List<BackgroundProcess> FindScratchProcesses(Guid id)
    {
        var running = _dependencies.Processes.Processes.Where(process => process.Status.State != ProcessState.Ended)
            .ToList();
        // So that the disk isn't asked about the scratch folder when nothing runs.
        if (running.Count == 0) return [];

        var scratch = GetRealPath(_dependencies.Store.GetScratchFolder(id));
        return [.. running.Where(process => WriteRules.IsInside(GetRealPath(process.WorkingDirectory), scratch))];

        static string GetRealPath(string path) => RealPath.Resolve(path).Path ?? path;
    }

    private void OnListItemChanged(LiveChat chat)
    {
        lock (_gate)
        {
            // Not for a chat that has been deleted in the meantime.
            if (!chat.HasStarted || !_open.ContainsKey(chat.Id)) return;
            _items[chat.Id] = chat.ListItem;
        }
        Changed?.Invoke();
    }
}
