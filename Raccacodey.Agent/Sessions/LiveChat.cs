using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Subagents;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Sessions;

/// <summary>
/// One open chat. It runs its turns on the thread pool and saves itself as it goes. Everything here
/// can be used from any thread, and nothing waits for a turn.
/// </summary>
public sealed class LiveChat
{
    private const int MaxTitleLength = 60;

    /// <summary>What the error of a full context begins with while summarizing is off. For a subagent, it is only
    /// this.</summary>
    internal const string ContextFullError = "The chat is too long for the model's context.";

    /// <summary>What the error of a full context begins with in the chat while summarizing is off.</summary>
    internal const string ContextFullAdvice =
        ContextFullError + " Summarize it with the button below the message box, or start a new one.";

    private const string NoServerError = "There is no server to send this to. Add one in the server settings.";

    private const string PausedSubagentFact =
        "A subagent is paused. It goes on by itself once you have finished your reply. Use stop_subagent if the user "
        + "wants it to stop.";

    /// <summary>How many of the changed files the facts of a summary name, the last ones that were changed.</summary>
    private const int MaxChangedFilesInFacts = 30;

    private readonly ChatDependencies _dependencies;
    private readonly DateTimeOffset _created;
    // One for the chat, because it remembers the size of the last request that worked.
    private readonly ContextSummarizer _summarizer;

    // Held only for a moment, and never while raising an event or using the disk. Guards every field
    // below it, apart from those of the run.
    private readonly Lock _gate = new();
    private readonly List<ChatTurn> _turns = [];
    private string? _customTitle;
    private string? _folder;
    private readonly List<string> _addedFolders = [];
    // What the model hasn't been told yet, oldest first. The first _sentNotes of them have been taken for a
    // message, and the first _notesInSnapshot are in _messages. Those only stay until chat.json has them.
    private readonly List<string> _notes = [];
    private int _sentNotes;
    private int _notesInSnapshot;
    // A copy of the messages, so that any thread can save them. Only the run replaces it. Null before the first
    // message.
    private IReadOnlyList<ChatMessage>? _messages;
    // What the model was last told, in the system prompt or a note.
    private ShellKind? _shell;
    // The background processes that the model was given and believes to be running, one for each name.
    private readonly List<SavedProcess> _processes = [];
    private DateTimeOffset _updated;
    private bool _isRunning;
    private bool _isClosed;
    private CancellationTokenSource? _stop;
    private Task _run = Task.CompletedTask;
    private UserQuestion? _question;
    // Takes the open question away, so that the tool checks again whether it has to ask. Null when nothing asks.
    private CancellationTokenSource? _withdrawal;
    // From its start until the main model has been told how it ended. Only the run sets it.
    private ActiveSubagent? _subagent;
    private int _contextTokens;
    // The server and the shell that the run uses. Null between runs.
    private ServerSettings? _runServer;
    private Shell? _runShell;
    // What the server last said about its context size. Null until then, and if it doesn't say.
    private int? _reportedContextSize;
    private ServerSettings? _contextSizeServer;
    // The questions about it are numbered, so that a late answer can't replace a newer one.
    private int _contextSizeQuestions;
    private int _answeredContextSizeQuestion;
    private string? _saveError;

    // Held while saving, because writes to the same file must not overlap. Taken before _gate.
    private readonly Lock _saveGate = new();
    private bool _isChatFileOld;

    // Only used by the run, of which there is one at a time.
    private ChatSession? _session;

    /// <summary>A new chat, which isn't on disk until its first message.</summary>
    internal LiveChat(ChatDependencies dependencies)
    {
        _dependencies = dependencies;
        Id = Guid.NewGuid();
        _created = _updated = DateTimeOffset.UtcNow;
        _summarizer = CreateSummarizer();
    }

    /// <summary>As above, but the chat starts in the given folder instead of its scratch folder.</summary>
    internal LiveChat(ChatDependencies dependencies, string folder)
        : this(dependencies) => _folder = NormalizeFolder(folder);

    /// <summary>A saved chat. Throws if the messages can't be used.</summary>
    internal LiveChat(ChatDependencies dependencies, SavedSession session, SavedChat chat)
    {
        _dependencies = dependencies;
        _summarizer = CreateSummarizer();
        Id = session.Id;
        _created = session.Created;
        _updated = session.Updated;
        _customTitle = session.CustomTitle;
        _folder = session.Folder;
        _addedFolders.AddRange(session.AddedFolders ?? []);
        _notes.AddRange(session.Notes ?? []);
        _shell = session.Shell;
        _processes.AddRange(session.Processes ?? []);
        _turns.AddRange(chat.Turns.Select(turn => turn.ToTurn()));
        if (chat.Turns.Count > 0) AddNotesAboutInterruptedSubagent(chat.Turns[^1]);
        _session = ChatSession.Restore(chat.Messages);
        _messages = chat.Messages;
        _contextTokens = _session.CountInputTokens(dependencies.Tools.Definitions);
    }

    public Guid Id { get; }

    /// <summary>The name the user gave the chat, or else the first line of its first message, or else
    /// "New chat".</summary>
    public string Title
    {
        get { lock (_gate) return GetTitle(); }
    }

    /// <summary>The working folder. Null means the chat works in its <see cref="ScratchFolder"/>.</summary>
    public string? Folder
    {
        get { lock (_gate) return _folder; }
    }

    /// <summary>A snapshot of the chat's other folders, in the order they were added.</summary>
    public IReadOnlyList<string> AddedFolders
    {
        get { lock (_gate) return [.. _addedFolders]; }
    }

    /// <summary>The chat's own folder for temporary files. It doesn't exist before the first
    /// message.</summary>
    public string ScratchFolder => _dependencies.Store.GetScratchFolder(Id);

    /// <summary>Whether a message has been sent. From then on <see cref="Folder"/> can't
    /// change.</summary>
    public bool HasStarted
    {
        get { lock (_gate) return _turns.Count > 0; }
    }

    /// <summary>Whether a turn is running, or being undone.</summary>
    public bool IsRunning
    {
        get { lock (_gate) return _isRunning; }
    }

    /// <summary>What a tool is asking the user, which it waits for. Null when there is no
    /// question.</summary>
    public UserQuestion? Question
    {
        get { lock (_gate) return _question; }
    }

    /// <summary>Whether <see cref="Interrupt"/> would take a message, which is while a subagent works.</summary>
    public bool CanInterrupt
    {
        get { lock (_gate) return GetSubagentToInterrupt() is not null; }
    }

    /// <summary>Whether <see cref="ContinueAsync"/> would do anything.</summary>
    public bool CanContinue
    {
        get { lock (_gate) return GetTurnToContinue() is not null; }
    }

    /// <summary>Whether <see cref="ContinueWithoutImagesAsync"/> would do anything: the last turn has failed, and its
    /// message has images.</summary>
    public bool CanContinueWithoutImages
    {
        get { lock (_gate) return GetTurnToContinueWithoutImages() is not null; }
    }

    /// <summary>Whether <see cref="SummarizeAsync"/> would do anything: the chat isn't running, and there is
    /// something to replace.</summary>
    public bool CanSummarize
    {
        get { lock (_gate) return CanSummarizeNow(); }
    }

    /// <summary>A snapshot of the list. The last turn changes while it runs.</summary>
    public IReadOnlyList<ChatTurn> Turns
    {
        get { lock (_gate) return [.. _turns]; }
    }

    /// <summary>How much of the model's context the next request takes up: what the server reported for
    /// the last one and an estimate of what was added since, or else an estimate of all of it. 0 before
    /// the first message.</summary>
    public int ContextTokens
    {
        get { lock (_gate) return _contextTokens; }
    }

    /// <summary>The size of the model's context: what the server last reported, or else what the user
    /// entered. The server is asked in every run. Null when neither is known.</summary>
    public int? MaxContextTokens
    {
        get { lock (_gate) return GetContextSize(); }
    }

    /// <summary>Why the chat couldn't be saved the last time. Null when it is saved.</summary>
    public string? SaveError
    {
        get { lock (_gate) return _saveError; }
    }

    /// <summary>Raised on any thread after anything here has changed, which is once for every token
    /// while a reply arrives. Handlers must return quickly and not throw, because the turn waits for
    /// them.</summary>
    public event Action? Changed;

    /// <summary>Raised like <see cref="Changed"/>, but only when <see cref="ListItem"/> may have
    /// changed.</summary>
    internal event Action<LiveChat>? ListItemChanged;

    internal ChatListItem ListItem
    {
        get
        {
            lock (_gate)
            {
                return new ChatListItem(Id, GetTitle(), _updated, _folder, _isRunning, _question is not null);
            }
        }
    }

    /// <summary>Sends a message, with any images. Does nothing if the text is blank and there are no images, or while
    /// the chat is running. The task ends with the turn and never fails: <see cref="ChatTurn.Status"/> says how it
    /// went.</summary>
    public Task SendAsync(string text, IReadOnlyList<ChatImage>? images = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ChatImage[]? sent = images is { Count: > 0 } ? [.. images] : null;
        return string.IsNullOrWhiteSpace(text) && sent is null ? Task.CompletedTask : Start(text, sent);
    }

    /// <summary>Carries on with the last turn without a new message, after the round trip limit or an
    /// error. Does nothing unless <see cref="CanContinue"/>. The task is like that of
    /// <see cref="SendAsync"/>.</summary>
    public Task ContinueAsync() => Start(message: null, images: null);

    /// <summary>Takes the images out of the message of the last turn, in the history and on the turn, saves, and
    /// carries on with the turn, for a model that can't take images. Images of earlier messages stay. Does nothing
    /// unless <see cref="CanContinueWithoutImages"/>. The task is like that of <see cref="SendAsync"/>.</summary>
    public Task ContinueWithoutImagesAsync() => Start(message: null, images: null, withoutImages: true);

    /// <summary>Whether the model of the server in the settings takes images, as far as the server says. Null when it
    /// doesn't say, or there is no server. Each server and model is asked once. Never fails.</summary>
    public Task<bool?> CheckImagesAsync() =>
        _dependencies.GetSettings().Server is { } server ? _dependencies.GetVision(server) : Task.FromResult<bool?>(null);

    /// <summary>Sends a message while a subagent works, which pauses it. The main model answers in the same turn, and
    /// then the subagent goes on. Returns false, and does nothing, if the text is blank or no subagent is working, which
    /// can be because it has ended just now.</summary>
    public bool Interrupt(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(text)) return false;

        lock (_gate)
        {
            if (GetSubagentToInterrupt() is not { } subagent || !subagent.TryInterrupt(text)) return false;

            // The run can't go on before this, because it needs the lock to read the notes for the message.
            _turns[^1].AddItem(new UserMessageItem(text));
            // It was the subagent's, because the main model was waiting.
            _question = null;
        }
        RaiseListItemChanged();
        return true;
    }

    /// <summary>
    /// Puts the files of a turn back as they were before it. A file that may have been changed by
    /// anything else must be in <paramref name="replace"/>. If one isn't, nothing is touched, and the
    /// result names it. The chat counts as running meanwhile, and the task never fails. Does nothing
    /// while the chat is running, or unless <see cref="ChatTurn.CanUndo"/>.
    /// </summary>
    /// <param name="turn">Any turn of this chat, not only the last.</param>
    /// <param name="replace">Paths from <see cref="UndoResult.ChangedSince"/> that the user agreed to
    /// replace.</param>
    public Task<UndoResult> UndoAsync(ChatTurn turn, IReadOnlyCollection<string> replace)
    {
        ArgumentNullException.ThrowIfNull(turn);
        ArgumentNullException.ThrowIfNull(replace);

        string[] replaceable = [.. replace];
        Task<UndoResult> run;
        lock (_gate)
        {
            if (_isRunning || _isClosed || !turn.CanUndo || !_turns.Contains(turn))
                return Task.FromResult(UndoResult.NotTried);

            _isRunning = true;
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _run = run = Task.Run(() => RunUndoAsync(turn, replaceable, token), CancellationToken.None);
        }
        RaiseListItemChanged();
        return run;
    }

    /// <summary>
    /// Has the model summarize the chat now, as the user asked, in the same way as in a turn. Also works while
    /// summarizing is off. The summary goes at the end of the last turn, whose status doesn't change. The chat counts
    /// as running meanwhile, and <see cref="Stop"/> ends it, with the messages as they were. Does nothing unless
    /// <see cref="CanSummarize"/>.
    /// </summary>
    /// <returns>What went wrong, for the user, or null if it has worked or was stopped. The task never
    /// fails.</returns>
    public Task<string?> SummarizeAsync()
    {
        Task<string?> run;
        lock (_gate)
        {
            if (!CanSummarizeNow()) return Task.FromResult<string?>(null);

            _isRunning = true;
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            var turn = _turns[^1];
            _run = run = Task.Run(() => RunSummaryAsync(turn, token), CancellationToken.None);
        }
        RaiseListItemChanged();
        return run;
    }

    /// <summary>Asks the running turn to stop, with its subagent, and returns at once.</summary>
    public void Stop() => StopAsync();

    /// <summary>Asks a subagent to stop, and returns at once. The main model is told, and goes on. Does
    /// nothing if the subagent has ended.</summary>
    /// <param name="subagent">From <see cref="ToolCallItem.Subagent"/>.</param>
    public void StopSubagent(ChatTurn subagent)
    {
        ArgumentNullException.ThrowIfNull(subagent);
        lock (_gate)
        {
            if (_subagent?.Run.Turn == subagent) _subagent.Run.Stop(byUser: true);
        }
    }

    /// <summary>Adds a folder the chat can write in. The first one added before the first message is
    /// the working folder. Does nothing if the chat already has the folder.</summary>
    public void AddFolder(string path) => AddFolder(path, withNote: true);

    private void AddFolder(string path, bool withNote)
    {
        var folder = NormalizeFolder(path);
        lock (_gate)
        {
            if (IsSameFolder(folder, _folder) || IsSameFolder(folder, ScratchFolder) || FindAddedFolder(folder) >= 0)
                return;

            if (_folder is null && _turns.Count == 0) _folder = folder;
            else _addedFolders.Add(folder);
            if (withNote) AddNote(FileChanger.DescribeAddedFolder(folder));
        }
        OnFoldersChanged();
    }

    /// <summary>Takes a folder away from the chat. If it is the working folder, the next one takes its
    /// place. Does nothing if the chat doesn't have the folder.</summary>
    /// <exception cref="InvalidOperationException">It is the working folder, and the chat has
    /// started.</exception>
    public void RemoveFolder(string path)
    {
        var folder = NormalizeFolder(path);
        lock (_gate)
        {
            if (IsSameFolder(folder, _folder))
            {
                if (_turns.Count > 0)
                    throw new InvalidOperationException("The working folder can't change after the first message.");
                _folder = _addedFolders.FirstOrDefault();
                if (_folder is not null) _addedFolders.RemoveAt(0);
            }
            else
            {
                var index = FindAddedFolder(folder);
                if (index < 0) return;
                _addedFolders.RemoveAt(index);
            }
            AddNote($"The user removed the folder {ToolPaths.ToForwardSlashes(folder)}. "
                + "Writing there now needs the user's permission.");
        }
        OnFoldersChanged();
    }

    /// <summary>The text of a file as it was before a tool changed it. Empty if there was no file, and
    /// null if it wasn't UTF-8 text. Throws if the copy can't be read.</summary>
    public async Task<string?> ReadOldTextAsync(FileChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Copy is null) return "";

        var copy = Path.Combine(_dependencies.Store.GetBackupsFolder(Id), change.Copy);
        return TextContent.TryDecode(await File.ReadAllBytesAsync(copy).ConfigureAwait(false))?.Text;
    }

    /// <summary>Whether a path that a tool was given leads to this chat's <see cref="ScratchFolder"/>,
    /// where changes aren't recorded.</summary>
    public bool IsInScratchFolder(string path)
    {
        var file = RealPath.Resolve(ToolPaths.Resolve(Folder ?? ScratchFolder, path));
        var scratch = RealPath.Resolve(ScratchFolder);
        return file.Success && scratch.Success && WriteRules.IsInside(file.Path, scratch.Path);
    }

    /// <summary>The path of a file as the tools show it: relative to the working folder when it is inside
    /// it, and absolute otherwise.</summary>
    public string GetShownPath(string path) => ToolPaths.Display(Folder ?? ScratchFolder, path);

    /// <summary>Gives the chat a name, or takes it away for null or blank text.</summary>
    public void Rename(string? title)
    {
        lock (_gate) _customTitle = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        if (HasStarted) Save(includingChat: false);
        RaiseListItemChanged();
    }

    /// <summary>Like <see cref="Stop"/>. The task ends once the turn has been saved for the last
    /// time.</summary>
    internal Task StopAsync()
    {
        lock (_gate)
        {
            // Not Cancel, which would run what is waiting for the token on this thread.
            if (_isRunning) _ = _stop!.CancelAsync();
            return _run;
        }
    }

    /// <summary>Stops the chat for good. Once the task has ended, the chat doesn't touch its files
    /// again.</summary>
    internal Task CloseAsync()
    {
        // With the save gate, so that no save is still writing.
        lock (_saveGate)
        {
            lock (_gate) _isClosed = true;
        }
        return StopAsync();
    }

    /// <summary>Undoes <see cref="CloseAsync"/>.</summary>
    internal void Reopen()
    {
        lock (_gate) _isClosed = false;
    }

    private Task Start(string? message, IReadOnlyList<ChatImage>? images, bool withoutImages = false)
    {
        // The whole run uses this one, also if the setting changes.
        var shell = _dependencies.Shells.Resolve(_dependencies.GetSettings().Shell);
        Task run;
        lock (_gate)
        {
            if (_isRunning || _isClosed) return Task.CompletedTask;

            ChatTurn turn;
            IReadOnlyList<ChatImage>? removedImages = null;
            if (message is not null)
            {
                // Before the turn is added, because the first message needs no note.
                if (_shell != shell.Kind) AddNote($"Commands now run in {shell.Name}.");
                _shell = shell.Kind;
                AddProcessNotes();
                turn = new ChatTurn(message, images);
                _turns.Add(turn);
                message = TakeNotes() + message;
            }
            else
            {
                if ((withoutImages ? GetTurnToContinueWithoutImages() : GetTurnToContinue()) is not { } last)
                    return Task.CompletedTask;
                turn = last;
                if (withoutImages)
                {
                    removedImages = turn.Images;
                    turn.RemoveImages();
                }
                turn.Resume();
            }

            _isRunning = true;
            _updated = DateTimeOffset.UtcNow;
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            // Taken here, because a folder added from now on gets a note, and mustn't be in the system
            // prompt as well.
            string[] addedFolders = [.. _addedFolders];
            // A search may never yield, which would freeze the window on the UI's thread.
            run = _run = Task.Run(
                () => RunAsync(turn, message, images, removedImages, addedFolders, shell, token), CancellationToken.None);
        }
        RaiseListItemChanged();
        return run;
    }

    private async Task RunAsync(
        ChatTurn turn, string? message, IReadOnlyList<ChatImage>? images, IReadOnlyList<ChatImage>? removedImages,
        IReadOnlyList<string> addedFolders, Shell shell, CancellationToken cancellationToken)
    {
        ToolContext? context = null;
        TurnCompletionReason? completion = null;
        string? error = null;
        try
        {
            var workingFolder = Folder ?? ScratchFolder;
            _session ??= new ChatSession(SystemPrompt.Build(
                _dependencies.GetSettings().SystemPrompt, workingFolder, addedFolders, ScratchFolder, shell.Name));

            // Added here and not by the loop, so that the message is in the history, and can be
            // continued, also when the rest of this can't get as far as having a loop.
            if (message is not null) _session.AppendUser(message, images);
            // A summary may have taken the message's images out already.
            if (removedImages is not null) _session.RemoveImages(removedImages);
            UpdateContextTokens();
            SaveMessages();
            Changed?.Invoke();

            Directory.CreateDirectory(ScratchFolder);
            var server = _dependencies.GetSettings().Server ?? throw new InvalidOperationException(NoServerError);
            var run = new TurnRun(turn, workingFolder, shell, _dependencies.CreateClient(server));
            context = CreateToolContext(
                run, turn,
                new ProcessAccess(_dependencies.Processes, (process, _) => FollowProcess(process), UnfollowProcess),
                new SubagentAccess((prompt, token) => RunSubagentAsync(run, prompt, token), StopSubagentAsync));
            lock (_gate) (_runServer, _runShell) = (server, shell);
            _ = FindContextSizeAsync(server);

            completion = await RunLoopAsync(_session, run, context, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // Stopped, which is what is left if there is neither a completion nor an error.
        }
        catch (Exception ex)
        {
            error = Describe(ex, IsSummarizingOn() ? null : ContextFullAdvice);
        }

        // Before the turn ends, because the subagent is part of it.
        await EndSubagentAsync().ConfigureAwait(false);
        if (completion is { } reason) turn.Complete(reason);
        else if (error is not null) turn.Fail(error);
        else turn.Stop();

        UpdateContextTokens();
        lock (_gate)
        {
            _updated = DateTimeOffset.UtcNow;
            // Left when the turn was stopped before the tool had a result to say it in.
            if (context?.Files.TakeNote() is { } note) AddNote(note);
        }
        SaveMessages();

        // Only now, because the next run changes the turn that was being saved.
        lock (_gate)
        {
            _isRunning = false;
            (_runServer, _runShell) = (null, null);
        }
        RaiseListItemChanged();
    }

    /// <summary>Lets the model summarize the chat, as the user asked, and puts the summary on the turn.</summary>
    private async Task<string?> RunSummaryAsync(ChatTurn turn, CancellationToken cancellationToken)
    {
        string? error = null;
        try
        {
            var server = _dependencies.GetSettings().Server ?? throw new InvalidOperationException(NoServerError);
            lock (_gate) _runServer = server;
            _ = FindContextSizeAsync(server);

            await foreach (var ev in _summarizer
                               .SummarizeNowAsync(
                                   _session!, _dependencies.CreateClient(server), _dependencies.Tools.Definitions,
                                   cancellationToken)
                               .ConfigureAwait(false))
            {
                Apply(turn, ev);
                UpdateContextTokens();
                Changed?.Invoke();
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // Stopped, and the messages are as they were.
        }
        catch (Exception ex)
        {
            error = Describe(ex);
        }

        turn.DropUnfinishedSummary();
        UpdateContextTokens();
        lock (_gate)
        {
            _isRunning = false;
            _runServer = null;
        }
        RaiseListItemChanged();
        return error;
    }

    /// <summary>Puts an event of the loop on a turn. Once a summary is complete, the chat is saved with it, because the
    /// messages have changed.</summary>
    private void Apply(ChatTurn turn, ChatStreamEvent ev)
    {
        if (ev is not SummaryCompleteEvent)
        {
            ChatTurnApplier.Apply(turn, ev);
            return;
        }

        // Together, so that no other save can come between them, and chat.json never has the one without the other.
        lock (_saveGate)
        {
            TakeSnapshot();
            ChatTurnApplier.Apply(turn, ev);
        }
        Save(includingChat: true);
    }

    /// <summary>Runs the main model until it has ended its reply and there is no subagent left, or until the limit of
    /// round trips. The turn doesn't end with this.</summary>
    private async Task<TurnCompletionReason> RunLoopAsync(
        ChatSession session, TurnRun run, ToolContext context, CancellationToken cancellationToken)
    {
        var turn = run.Turn;
        // The loop counts from zero each time it is started, so it is told how many requests were made before that.
        int requests = 0, earlierRequests = 0;
        var loop = new AgentLoop(
            session, run.Client, _dependencies.Tools, context, () => GetMaxRoundTrips() - earlierRequests,
            summarizer: _summarizer);
        while (true)
        {
            earlierRequests = requests;
            var completion = TurnCompletionReason.AssistantReply;
            await foreach (var ev in loop.ContinueTurnAsync(cancellationToken).ConfigureAwait(false))
            {
                switch (ev)
                {
                    case TurnCompleteEvent complete:
                        completion = complete.Reason;
                        continue;
                    case ModelRequestStartedEvent:
                        requests++;
                        break;
                    // It is sent again, and counts once.
                    case ReplyDroppedEvent:
                        requests--;
                        break;
                }

                // The card of an interrupted subagent stays open, although its tool has returned.
                if (ev is not ToolCallResultEvent result || !IsOnCardOfSubagent(turn, result)) Apply(turn, ev);
                UpdateContextTokens();
                if (ev is AssistantMessageEvent) TakeSnapshot();
                if (ev is ToolCallResultEvent) SaveMessages();
                Changed?.Invoke();
            }

            if (completion == TurnCompletionReason.RoundTripLimitReached || GetSubagent() is not { } subagent)
                return completion;

            session.AppendUser(await GoOnWithSubagentAsync(turn, subagent, cancellationToken).ConfigureAwait(false));
            UpdateContextTokens();
            SaveMessages();
            Changed?.Invoke();
        }
    }

    /// <summary>Whether a result belongs to the call that started the subagent, if that hasn't been taken yet. Servers
    /// can use an id again, but the card of a later call is found first.</summary>
    private bool IsOnCardOfSubagent(ChatTurn turn, ToolCallResultEvent result) =>
        GetSubagent() is { } subagent && turn.FindPendingToolCall(result.CallId) == subagent.Card;

    /// <summary>What the tools need, for the main model or a subagent.</summary>
    /// <param name="turn">Where the calls are: the turn of the chat, or that of the subagent.</param>
    private ToolContext CreateToolContext(
        TurnRun run, ChatTurn turn, ProcessAccess processes, SubagentAccess? subagents)
    {
        var files = new FileChanger(
            ScratchFolder, _dependencies.Store.DataFolder, _dependencies.Store.GetBackupsFolder(Id),
            GetFolders, run.Turn.Allowance, AsksBeforeEdits, IsYoloModeOn,
            (path, token) => AskAboutFolderAsync(turn, path, token),
            (path, token) => AskAboutEditAsync(turn, path, token),
            change => RecordChange(run.Turn, turn, change), _dependencies.FileGate);
        var commands = new CommandApprover(
            run.Shell, () => _dependencies.GetSettings().Permissions, SavePrefixes,
            async (question, token) => (await AskAsync(turn, question, token).ConfigureAwait(false)).Answer);
        return new ToolContext(
            run.WorkingFolder, ScratchFolder, files, run.Shell, commands, processes,
            text => ReportOutput(turn, text), subagents);
    }

    /// <summary>Runs a subagent on the card of the call that is running, and waits until it has ended or the user has
    /// interrupted it. Only called by the tool, while the run waits for it.</summary>
    /// <param name="cancellationToken">That of the run.</param>
    private async Task<ToolResult> RunSubagentAsync(TurnRun run, string prompt, CancellationToken cancellationToken)
    {
        if (GetSubagent() is not null)
        {
            return ToolResult.Error("There is already a subagent, which is paused. It goes on by itself once you have "
                + "finished your reply. Use stop_subagent first if the user wants another one instead.");
        }

        var turn = new ChatTurn(prompt);
        var processes = new SubagentProcesses(_processes);
        var context = CreateToolContext(
            run, turn,
            new ProcessAccess(
                _dependencies.Processes,
                (process, isNew) =>
                {
                    lock (_gate) processes.Follow(process, isNew);
                    // At once, as for the main model.
                    Save(includingChat: false);
                },
                process =>
                {
                    lock (_gate) processes.Unfollow(process);
                }),
            subagents: null);
        var systemPrompt = SystemPrompt.Build(
            _dependencies.GetSettings().SystemPrompt, run.WorkingFolder, AddedFolders, ScratchFolder, run.Shell.Name,
            isSubagent: true);
        var card = GetRunningCall(run.Turn);
        var summarizer = new ContextSummarizer(
            () => MaxContextTokens, IsSummarizingOn, () => prompt,
            () => GetFacts(run.Shell, turn, processes));
        var subagent = new ActiveSubagent(
            new SubagentRun(
                turn, systemPrompt, run.Client, _dependencies.Tools, context, GetMaxRoundTrips, summarizer,
                async (question, token) =>
                    await AskAsync(turn, question, token).ConfigureAwait(false) is (true, var goesOn) ? goesOn : null,
                ev =>
                {
                    if (ev is ToolCallResultEvent) Save(includingChat: true);
                    Changed?.Invoke();
                },
                cancellationToken),
            card, processes);

        card.Subagent = turn;
        // From here on, a message can interrupt it.
        lock (_gate) _subagent = subagent;
        // So that the card is still there if the app ends before the first result.
        Save(includingChat: true);
        Changed?.Invoke();

        subagent.Ended = RunOnCardAsync(subagent);
        if (await WaitForSubagentAsync(subagent).ConfigureAwait(false) is { } message)
        {
            lock (_gate)
            {
                AddProcessNotes();
                return ToolResult.Ok(
                    $"The subagent is paused, because the user sent this message:\n\n{TakeNotes()}{message}\n\n"
                    + "Answer it. The subagent goes on by itself once you have finished your reply, and you get its result then.\n"
                    + "Use stop_subagent if the user wants it to stop.") with
                {
                    ErrorForLaterCalls =
                        "This wasn't run, because the user sent a message. Call it again if it is still needed.",
                };
            }
        }
        return await TakeSubagentEndAsync(subagent, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Works until the subagent has ended, and then puts the result on its card, which can be before the main
    /// model gets it.</summary>
    private async Task<SubagentEnd> RunOnCardAsync(ActiveSubagent subagent)
    {
        var end = await subagent.Run.RunAsync().ConfigureAwait(false);
        ToolResult result;
        lock (_gate) result = end.ToToolResult(DescribeWork(subagent));
        subagent.Card.Finish(result.IsError, result.Content);
        Changed?.Invoke();
        return end;
    }

    /// <summary>Returns the message of the user that interrupts the subagent, or null once it has ended.</summary>
    private static async Task<string?> WaitForSubagentAsync(ActiveSubagent subagent)
    {
        var interruption = subagent.Run.Interruption;
        await Task.WhenAny(subagent.Ended, interruption).ConfigureAwait(false);
        // If both have happened, the message came first, and the main model has to answer it.
        return interruption.IsCompleted ? await interruption.ConfigureAwait(false) : null;
    }

    /// <summary>What the main model is told about a subagent that has ended. Throws if it was stopped together with the
    /// turn, and then leaves it to <see cref="EndSubagentAsync"/>.</summary>
    private async Task<ToolResult> TakeSubagentEndAsync(ActiveSubagent subagent, CancellationToken cancellationToken)
    {
        var end = await subagent.Ended.ConfigureAwait(false);
        if (end.Outcome == SubagentOutcome.Stopped) throw new OperationCanceledException(cancellationToken);
        lock (_gate)
        {
            _subagent = null;
            return end.ToToolResult(DescribeWork(subagent));
        }
    }

    /// <summary>Lets the paused subagent go on after a reply of the main model, and returns the next message for it:
    /// the result, or another message of the user.</summary>
    private async Task<string> GoOnWithSubagentAsync(
        ChatTurn turn, ActiveSubagent subagent, CancellationToken cancellationToken)
    {
        turn.Activity = TurnActivity.RunningTools;
        subagent.Run.Resume();
        Changed?.Invoke();

        if (await WaitForSubagentAsync(subagent).ConfigureAwait(false) is { } message)
        {
            lock (_gate)
            {
                AddProcessNotes();
                return TakeNotes("The subagent is paused. It goes on by itself once you have finished your reply, and you "
                    + "get its result then. Use stop_subagent if the user wants it to stop.") + message;
            }
        }
        var result = await TakeSubagentEndAsync(subagent, cancellationToken).ConfigureAwait(false);
        return $"[Note: {SubagentEnd.FinishedNote}]\n\n{result.Content}";
    }

    /// <summary>Stops the paused subagent. Only called by the tool, while the run waits for it.</summary>
    private async Task<ToolResult> StopSubagentAsync()
    {
        if (GetSubagent() is not { } subagent) return ToolResult.Error("There is no subagent to stop.");

        subagent.Run.Stop(byUser: false);
        var end = await subagent.Ended.ConfigureAwait(false);
        lock (_gate)
        {
            _subagent = null;
            var text = end.ToToolResult(DescribeWork(subagent)).Content;
            // The tool that was running during the pause can have been subagent_result.
            return ToolResult.Ok(end.Outcome == SubagentOutcome.Result ? $"{SubagentEnd.FinishedNote}\n\n{text}" : text);
        }
    }

    /// <summary>Stops a subagent that is left at the end of the turn, and waits until it has ended. The main model is told
    /// with the next message, because there is no result to say it in.</summary>
    private async Task EndSubagentAsync()
    {
        if (GetSubagent() is not { } subagent) return;

        subagent.Run.Stop(byUser: false);
        var end = await subagent.Ended.ConfigureAwait(false);
        lock (_gate)
        {
            _subagent = null;
            foreach (var note in end.ToNotes(DescribeWork(subagent))) AddNote(note);
        }
    }

    private ActiveSubagent? GetSubagent()
    {
        lock (_gate) return _subagent;
    }

    /// <summary>The files that a subagent changed and the processes it left running, for
    /// <see cref="SubagentEnd"/>.</summary>
    // Needs _gate.
    private string[] DescribeWork(ActiveSubagent subagent) =>
    [
        .. SubagentEnd.DescribeFiles(subagent.Run.Turn, GetShownPath),
        .. SubagentEnd.DescribeProcesses(subagent.Processes.GetRunning()),
    ];

    /// <summary>Has the model told about a subagent that was working when the app ended. This doesn't save the
    /// chat, so the next load can find the same again, and by then the notes may have been saved.</summary>
    // Only for the constructor.
    private void AddNotesAboutInterruptedSubagent(SavedTurn turn)
    {
        var interrupted = turn.Items.OfType<SavedToolCall>()
            .Select(call => call.Subagent)
            .FirstOrDefault(subagent => subagent is { Status: TurnStatus.Running });
        if (interrupted is null || _notes.Contains(SubagentEnd.StoppedNote)) return;

        AddNote(SubagentEnd.StoppedNote);
        // Its processes have ended with the app, and get notes of their own.
        foreach (var fact in SubagentEnd.DescribeFiles(interrupted.ToTurn(), GetShownPath)) AddNote(fact);
    }

    /// <param name="cancellationToken">Only heeded until files are touched, so that no turn is left half
    /// undone.</param>
    private async Task<UndoResult> RunUndoAsync(
        ChatTurn turn, IReadOnlyList<string> replace, CancellationToken cancellationToken)
    {
        var result = UndoResult.NotTried;
        try
        {
            await _dependencies.FileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                result = await new FileRestorer(_dependencies.Store.GetBackupsFolder(Id))
                    .RestoreAsync(turn.Changes, replace).ConfigureAwait(false);
            }
            finally
            {
                _dependencies.FileGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped while another chat was changing a file.
        }

        // Also when only some could be put back, because the model doesn't know about those either.
        var files = result.IsUndone ? turn.ChangedFiles : result.PutBack;
        if (files.Count > 0)
        {
            lock (_gate)
            {
                turn.IsUndone = result.IsUndone;
                var shown = files.Select(file => ToolPaths.Display(_folder ?? ScratchFolder, file));
                AddNote($"The user undid your changes to these files: {string.Join(", ", shown)}. "
                    + "Read them again before you use or change them.");
            }
            Save(includingChat: true);
        }

        lock (_gate) _isRunning = false;
        RaiseListItemChanged();
        return result;
    }

    /// <summary>All folders the chat can write in, apart from the scratch folder.</summary>
    private IReadOnlyList<string> GetFolders()
    {
        lock (_gate) return _folder is null ? [.. _addedFolders] : [_folder, .. _addedFolders];
    }

    private int GetMaxRoundTrips() => _dependencies.GetSettings().GetMaxRoundTrips();

    private bool IsSummarizingOn() => _dependencies.GetSettings().SummarizesLongChats;

    /// <summary>The summarizer of the main model. Its message of the turn is that of the last turn.</summary>
    private ContextSummarizer CreateSummarizer() => new(
        () => MaxContextTokens, IsSummarizingOn,
        // A turn that has ended, and can't go on, isn't worked on any more, and the next message follows the summary.
        () =>
        {
            lock (_gate)
                return _turns.LastOrDefault() is { } turn && (turn.Status == TurnStatus.Running || turn.CanContinue)
                    ? turn.UserMessage
                    : null;
        },
        () =>
        {
            Shell shell;
            lock (_gate) shell = _runShell ?? _dependencies.Shells.Resolve(_shell);
            return GetFacts(shell, subagentTurn: null, subagentProcesses: null);
        });

    /// <summary>What the app knows itself, and adds to a summary: the folders, the shell, the processes that are
    /// running, the files that were changed, and a subagent that is paused.</summary>
    /// <param name="subagentTurn">The turn of the subagent whose chat is summarized, or null for the main
    /// model. A subagent only gets its own files and processes.</param>
    private string[] GetFacts(Shell shell, ChatTurn? subagentTurn, SubagentProcesses? subagentProcesses)
    {
        lock (_gate)
        {
            List<string> facts = [];
            string[] folders = [_folder ?? ScratchFolder, .. _addedFolders];
            facts.Add($"You can write in: {string.Join(", ", folders.Select(ToolPaths.ToForwardSlashes))}");
            facts.Add($"Commands run in: {shell.Name}");

            var processes = subagentProcesses?.GetRunning()
                ?? [.. _processes.Where(IsProcessRunning).Select(process => process.Name)];
            if (processes.Count > 0)
                facts.Add($"Background processes that are running: {string.Join(", ", processes)}");

            IEnumerable<ChatTurn> turns = subagentTurn is null ? _turns.Where(turn => !turn.IsUndone) : [subagentTurn];
            var files = turns.SelectMany(turn => turn.Changes).Select(change => change.Path)
                .Reverse().Distinct(StringComparer.FromComparison(WriteRules.PathComparison))
                .Take(MaxChangedFilesInFacts).Reverse().Select(GetShownPath).ToList();
            if (files.Count > 0) facts.Add($"Files changed so far: {string.Join(", ", files)}");

            if (subagentTurn is null && _subagent is not null) facts.Add(PausedSubagentFact);
            return [.. facts];
        }
    }

    private bool IsProcessRunning(SavedProcess process) =>
        _dependencies.Processes.GetStatus(process.Id) is { State: ProcessState.Running };

    private bool AsksBeforeEdits() => _dependencies.GetSettings().Permissions is { AskBeforeEdits: true };

    private bool IsYoloModeOn() => _dependencies.GetSettings().Permissions is { YoloMode: true };

    /// <summary>Takes away the open question if it asks for a permission and YOLO mode is on, so that the tool goes
    /// on without it. Returns at once, from any thread.</summary>
    internal void WithdrawAllowedQuestion()
    {
        CancellationTokenSource? withdrawal;
        lock (_gate)
            withdrawal = _question is CommandQuestion or WriteQuestion or EditQuestion && IsYoloModeOn() ? _withdrawal : null;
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

    /// <summary>Asks the user whether a tool can change a file outside the chat's folders, and adds the
    /// folder if that is the answer. Returns null like <see cref="AskAsync"/>. Only called by the tool that is
    /// running.</summary>
    private async Task<WriteAnswer?> AskAboutFolderAsync(ChatTurn turn, string path, CancellationToken cancellationToken)
    {
        var call = GetRunningCall(turn);
        var change = AsksBeforeEdits() ? await ReadProposedChangeAsync(call, path, cancellationToken).ConfigureAwait(false) : null;
        var question = new WriteQuestion(call.ToolName, path, change);
        var (_, answer) = await AskAsync(turn, question, cancellationToken).ConfigureAwait(false);
        // The result of the tool tells the model that asked. After a subagent, the main model needs a note.
        if (answer?.FolderToAdd is { } folder) AddFolder(folder, withNote: question.IsFromSubagent);
        return answer;
    }

    /// <summary>Asks the user whether a tool can change a file in the chat's folders. Returns null like
    /// <see cref="AskAsync"/>. Only called by the tool that is running.</summary>
    private async Task<bool?> AskAboutEditAsync(ChatTurn turn, string path, CancellationToken cancellationToken)
    {
        var call = GetRunningCall(turn);
        var change = await ReadProposedChangeAsync(call, path, cancellationToken).ConfigureAwait(false);
        var question = new EditQuestion(call.ToolName, path, change);
        return await AskAsync(turn, question, cancellationToken).ConfigureAwait(false) is (true, var isAllowed) ? isAllowed : null;
    }

    /// <summary>What a call is about to change in a file, or null if it deletes it. Throws if the file
    /// can't be read, which the tool reports to the model.</summary>
    private static async Task<ProposedChange?> ReadProposedChangeAsync(
        ToolCallItem call, string path, CancellationToken cancellationToken)
    {
        if (FileChangeArgs.Parse(call.ToolName, call.ArgumentsJson) is not { } args) return null;
        if (args.OldText is not null)
            return new ProposedChange(args.OldText, args.NewText, IsWholeFile: false, args.IsEveryMatch);

        var oldText = File.Exists(path)
            ? TextContent.TryDecode(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false))?.Text
            : "";
        return new ProposedChange(oldText, args.NewText, IsWholeFile: true, IsEveryMatch: false);
    }

    /// <summary>Shows a question and waits for the answer. A pause of the subagent takes its question away, and then
    /// this returns without an answer. The caller has to check again whether it still has to ask, because the main model
    /// and the user can have changed that. Asking during a pause waits until the subagent goes on, and also returns
    /// without an answer. Only called by a tool, or by the subagent between its loops.</summary>
    private async Task<(bool IsAnswered, TAnswer? Answer)> AskAsync<TAnswer>(
        ChatTurn turn, UserQuestion<TAnswer> question, CancellationToken cancellationToken)
    {
        var subagent = GetSubagent()?.Run;
        if (subagent?.Turn != turn) subagent = null;
        var paused = subagent?.Pause.Token ?? CancellationToken.None;
        if (paused.IsCancellationRequested)
        {
            await subagent!.Pause.WaitAsync(cancellationToken).ConfigureAwait(false);
            return default;
        }

        using var withdrawal = new CancellationTokenSource();
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, paused, withdrawal.Token);
        lock (_gate)
        {
            // Interrupt holds the lock too. From then on, the main model can have a question here.
            if (paused.IsCancellationRequested) return default;
            question.IsFromSubagent = subagent is not null;
            turn.Activity = TurnActivity.WaitingForUser;
            _question = question;
            _withdrawal = withdrawal;
        }
        RaiseListItemChanged();
        // YOLO mode can have been turned on after the tool checked, but before the question was there.
        WithdrawAllowedQuestion();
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
            lock (_gate)
            {
                if (_question == question) _question = null;
                if (_withdrawal == withdrawal) _withdrawal = null;
            }
            RaiseListItemChanged();
        }
    }

    /// <summary>Adds prefixes to the allowed commands of every chat.</summary>
    private void SavePrefixes(IReadOnlyList<string> prefixes) => _dependencies.UpdateSettings(settings =>
    {
        var permissions = settings.Permissions ?? new PermissionSettings();
        var allowed = permissions.AllowedCommands ?? [];
        return settings with
        {
            Permissions = permissions with { AllowedCommands = [.. allowed, .. prefixes.Except(allowed)] },
        };
    });

    /// <summary>Puts output on the card of the tool that is running. Only called by that tool.</summary>
    private void ReportOutput(ChatTurn turn, string text)
    {
        GetRunningCall(turn).AppendLiveOutput(text);
        Changed?.Invoke();
    }

    /// <summary>Has the model told when a process isn't running any more. Saved at once, because the app can be
    /// closed before the tool has a result.</summary>
    private void FollowProcess(BackgroundProcess process)
    {
        lock (_gate)
        {
            // The model now means this one by the name.
            RemoveProcess(process.Name);
            _subagent?.Processes.ForgetReplaced(process.Name);
            _processes.Add(new SavedProcess(process.Id, process.Name));
        }
        Save(includingChat: false);
    }

    /// <summary>The result of a tool tells the model that a process isn't running, so it needs no note. It is
    /// saved with that result.</summary>
    private void UnfollowProcess(BackgroundProcess process)
    {
        lock (_gate)
        {
            RemoveProcess(process.Name);
            _subagent?.Processes.ForgetReplaced(process.Name);
        }
    }

    // Nothing is added to the turn while a tool runs, apart from the message that interrupts run_subagent, which looks
    // for its card before that.
    private static ToolCallItem GetRunningCall(ChatTurn turn) => (ToolCallItem)turn.LastItem!;

    /// <summary>Puts a change on the card of the tool that is running, or takes it off for null, and saves
    /// the chat. Only called by that tool.</summary>
    /// <param name="chatTurn">The turn of the chat, which has the numbers.</param>
    /// <param name="turn">Where the call is, which can be the turn of a subagent.</param>
    // No two at once, because the tool holds the gate for files.
    private void RecordChange(ChatTurn chatTurn, ChatTurn turn, FileChange? change)
    {
        var call = GetRunningCall(turn);
        if (change is { IsFinished: false } && call.Change is not null)
            throw new InvalidOperationException("A tool call can't change files twice.");

        call.Change = change is null ? null : change with
        {
            // Keeps it when the change is finished.
            Number = call.Change?.Number ?? (chatTurn.Changes.Max(earlier => earlier.Number) ?? 0) + 1,
        };
        Save(includingChat: true);
        Changed?.Invoke();
    }

    /// <summary>Asks the server for its context size. The last answer of the same server counts until the new one is
    /// there.</summary>
    private async Task FindContextSizeAsync(ServerSettings server)
    {
        int question;
        lock (_gate)
        {
            if (!server.IsSameServer(_contextSizeServer)) _reportedContextSize = null;
            _contextSizeServer = server;
            question = ++_contextSizeQuestions;
        }

        var size = await _dependencies.GetContextSize(server).ConfigureAwait(false);
        lock (_gate)
        {
            // A later run can have asked another server in the meantime, or already have an answer.
            if (!server.IsSameServer(_contextSizeServer) || question < _answeredContextSizeQuestion) return;
            _answeredContextSizeQuestion = question;
            _reportedContextSize = size;
        }
        Changed?.Invoke();
    }

    /// <summary>The caller holds the lock.</summary>
    private int? GetContextSize()
    {
        var current = _dependencies.GetSettings().Server;
        // A run goes on with its server when the user chooses another one.
        if ((_runServer ?? current) is not { } server) return null;
        if (_reportedContextSize is { } reported && server.IsSameServer(_contextSizeServer)) return reported;
        // A number that was entered during the run counts at once.
        return (server.IsSameServer(current) ? current! : server).GetContextSize();
    }

    private void UpdateContextTokens()
    {
        var tokens = _session?.CountInputTokens(_dependencies.Tools.Definitions) ?? 0;
        lock (_gate) _contextTokens = tokens;
    }

    /// <summary>Makes the messages as they are now the ones that are saved. Only for the run.</summary>
    private void TakeSnapshot()
    {
        if (_session is null) return;
        ChatMessage[] messages = [.. _session.Messages];
        lock (_gate)
        {
            _messages = messages;
            _notesInSnapshot = _sentNotes;
        }
    }

    /// <summary>Saves the chat with the messages as they are now. Only for the run.</summary>
    private void SaveMessages()
    {
        TakeSnapshot();
        Save(includingChat: true);
    }

    /// <summary>Saves the chat, or only its <c>session.json</c>, with the messages of the last
    /// <see cref="TakeSnapshot"/>. A failure is kept in <see cref="SaveError"/>.</summary>
    private void Save(bool includingChat)
    {
        lock (_saveGate)
        {
            SavedSession session;
            IReadOnlyList<ChatMessage>? messages;
            int savedNotes;
            lock (_gate)
            {
                if (_isClosed) return;
                messages = _messages;
                // Notes are only left out together with the messages that have them.
                savedNotes = includingChat ? _notesInSnapshot : 0;
                string[] notes = [.. _notes.Skip(savedNotes)];
                session = new SavedSession(
                    ChatStore.SchemaVersion, Id, GetTitle(), _created, _updated, _customTitle, _folder,
                    _addedFolders.Count > 0 ? [.. _addedFolders] : null,
                    notes.Length > 0 ? notes : null,
                    _shell,
                    _processes.Count > 0 ? [.. _processes] : null);
            }

            string? error = null;
            try
            {
                // In this order, so that a chat in the list always has its messages.
                if (includingChat)
                {
                    if (messages is null) throw new InvalidOperationException("It has no messages yet.");
                    _isChatFileOld = true;
                    _dependencies.Store.WriteChat(Id, new SavedChat(
                        ChatStore.SchemaVersion, messages, [.. Turns.Select(SavedTurn.From)]));
                    _isChatFileOld = false;
                    lock (_gate)
                    {
                        _notes.RemoveRange(0, savedNotes);
                        _sentNotes -= savedNotes;
                        _notesInSnapshot -= savedNotes;
                    }
                }
                _dependencies.Store.WriteSession(session);
            }
            catch (Exception ex)
            {
                // Whatever it is, the chat goes on, and the next save may work.
                error = $"This chat couldn't be saved: {ex.Message}";
            }

            lock (_gate)
            {
                if (error is not null || !_isChatFileOld) _saveError = error;
            }
        }
    }

    private void OnFoldersChanged()
    {
        if (HasStarted) Save(includingChat: false);
        Changed?.Invoke();
    }

    private void RaiseListItemChanged()
    {
        ListItemChanged?.Invoke(this);
        Changed?.Invoke();
    }

    // Needs _gate.
    private SubagentRun? GetSubagentToInterrupt() =>
        !_isClosed && _subagent is { Run.IsWorking: true } subagent && !_stop!.IsCancellationRequested ? subagent.Run : null;

    /// <summary>Whether the newest round has something before it to replace. The calls without a result aren't closed
    /// yet, but that doesn't change the rounds.</summary>
    // Needs _gate.
    private bool CanSummarizeNow() =>
        !_isRunning && !_isClosed && _turns.Count > 0 && _session is not null
        && HistoryCut.CanReplace(_session.Messages);

    // Needs _gate.
    private ChatTurn? GetTurnToContinue() =>
        !_isRunning && _turns.LastOrDefault() is { CanContinue: true } turn ? turn : null;

    // Needs _gate.
    private ChatTurn? GetTurnToContinueWithoutImages() =>
        GetTurnToContinue() is { Status: TurnStatus.Failed, Images.Count: > 0 } turn ? turn : null;

    /// <summary>Keeps something to tell the model with the next message. Before the first one there
    /// is no need, because the system prompt isn't written yet.</summary>
    // Needs _gate.
    private void AddNote(string note)
    {
        if (_turns.Count > 0) _notes.Add(note);
    }

    /// <summary>Adds a note about each process that isn't running any more, although the model believes
    /// it.</summary>
    // Needs _gate.
    private void AddProcessNotes()
    {
        foreach (var process in _processes.ToList())
        {
            var status = _dependencies.Processes.GetStatus(process.Id);
            if (status is { State: ProcessState.Running }) continue;

            _processes.Remove(process);
            AddNote(status?.Describe(process.Name)
                ?? $"The background process \"{process.Name}\" was stopped, because Raccacodey was closed.");
        }
    }

    // Needs _gate.
    private void RemoveProcess(string name) =>
        _processes.RemoveAll(process => process.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The notes that haven't been sent, as the start of a message. Empty when there are
    /// none.</summary>
    /// <param name="last">Another one to put after them. It isn't kept if the message can't be saved.</param>
    // Needs _gate.
    private string TakeNotes(string? last = null)
    {
        string[] unsent = [.. _notes.Skip(_sentNotes), .. last is null ? Array.Empty<string>() : [last]];
        var notes = unsent.Select(note => $"[Note: {note}]\n").ToList();
        _sentNotes = _notes.Count;
        return notes.Count > 0 ? string.Concat(notes) + "\n" : "";
    }

    // Needs _gate.
    private int FindAddedFolder(string folder) => _addedFolders.FindIndex(added => IsSameFolder(folder, added));

    // Needs _gate.
    private string GetTitle()
    {
        if (_customTitle is not null) return _customTitle;
        if (_turns.Count == 0) return "New chat";

        var line = _turns[0].UserMessage.Trim().Split('\n', '\r')[0].TrimEnd();
        // A message can be only images.
        if (line.Length == 0) return "New chat";
        if (line.Length <= MaxTitleLength) return line;

        // Not between the two halves of an emoji.
        var length = char.IsHighSurrogate(line[MaxTitleLength - 1]) ? MaxTitleLength - 1 : MaxTitleLength;
        return line[..length].TrimEnd() + "…";
    }

    internal static string NormalizeFolder(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static bool IsSameFolder(string folder, string? other) => folder.Equals(other, WriteRules.PathComparison);

    /// <summary>What went wrong, for the user.</summary>
    /// <param name="contextFullAdvice">What comes before the error if the context is full, which is while summarizing
    /// is off. Null for nothing.</param>
    internal static string Describe(Exception ex, string? contextFullAdvice = null)
    {
        // Some messages only say "see inner exception".
        var cause = ex.GetBaseException().Message;
        var text = ex.Message.Contains(cause, StringComparison.Ordinal) ? ex.Message : $"{ex.Message} {cause}";
        return ex is ContextFullException && contextFullAdvice is not null ? $"{contextFullAdvice} {text}" : text;
    }

    /// <summary>What a run and the subagents in it share.</summary>
    /// <param name="Turn">The turn of the chat.</param>
    private sealed record TurnRun(ChatTurn Turn, string WorkingFolder, Shell Shell, IChatCompletionClient Client);

    /// <param name="Card">The call that started it. It stays open until the subagent has ended.</param>
    private sealed record ActiveSubagent(SubagentRun Run, ToolCallItem Card, SubagentProcesses Processes)
    {
        /// <summary>Set before the run waits for it.</summary>
        public Task<SubagentEnd> Ended { get; set; } = null!;
    }
}
