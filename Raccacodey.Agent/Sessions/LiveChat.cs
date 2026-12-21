using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Subagents;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Sessions;

/// <summary>
/// One open chat. It runs its turns on the thread pool and saves itself as it goes. Everything here
/// can be used from any thread, and nothing waits for a turn.
/// </summary>
public sealed class LiveChat : ISubagentHost
{
    private const string NoServerError = "There is no server to send this to. Add one in the server settings.";

    private readonly ChatDependencies _dependencies;
    private readonly DateTimeOffset _created;

    // Held only for a moment, and never while raising an event or using the disk. Guards every field
    // below it, apart from those of the run.
    private readonly Lock _gate = new();
    private readonly List<ChatTurn> _turns = [];
    private string? _customTitle;
    private readonly ChatFolders _folders;
    // Its snapshot is the saver's.
    private readonly ChatNotes _notes;
    // What the model was last told, in the system prompt or a note.
    private ShellKind? _shell;
    // Kept while another server or model is in the settings, where it doesn't count.
    private SavedReasoningEffort? _reasoningEffort;
    private readonly ChatProcesses _processes;
    private DateTimeOffset _updated;
    // Shares _gate.
    private readonly ChatRunSlot _slot;
    // Shares _gate.
    private readonly ChatSubagent _subagent;
    // Shares _gate.
    private readonly ChatQuestions _questions;
    private readonly ChatTools _tools;
    // Shares _gate.
    private readonly ChatContextMeter _meter;
    // The shell that the run uses. Null between runs.
    private Shell? _runShell;
    // Shares _gate, and has the save lock, which is taken before it.
    private readonly ChatSaver _saver;
    // Only used by the run, apart from CanSummarize, which needs _gate.
    private readonly ChatMainModel _main;

    /// <summary>A new chat, which isn't on disk until its first message.</summary>
    internal LiveChat(ChatDependencies dependencies)
    {
        _dependencies = dependencies;
        _slot = new ChatRunSlot(_gate);
        _meter = CreateMeter();
        Id = Guid.NewGuid();
        _created = _updated = DateTimeOffset.UtcNow;
        _folders = new ChatFolders();
        _notes = new ChatNotes();
        _processes = new ChatProcesses(dependencies.Processes.GetStatus);
        _saver = CreateSaver(messages: null);
        _subagent = new ChatSubagent(this, _gate, dependencies);
        _questions = new ChatQuestions(_gate, _subagent, IsYoloModeOn, RaiseListItemChanged);
        _tools = CreateTools();
        _main = CreateMainModel(messages: null);
    }

    /// <summary>As above, but the chat starts in the given folder instead of its scratch folder.</summary>
    internal LiveChat(ChatDependencies dependencies, string folder)
        : this(dependencies) => _folders = new ChatFolders(ChatFolders.Normalize(folder));

    /// <summary>A saved chat. Throws if the messages can't be used.</summary>
    internal LiveChat(ChatDependencies dependencies, SavedSession session, SavedChat chat)
    {
        _dependencies = dependencies;
        _slot = new ChatRunSlot(_gate);
        _meter = CreateMeter();
        Id = session.Id;
        _subagent = new ChatSubagent(this, _gate, dependencies);
        _questions = new ChatQuestions(_gate, _subagent, IsYoloModeOn, RaiseListItemChanged);
        _tools = CreateTools();
        _created = session.Created;
        _updated = session.Updated;
        _customTitle = session.CustomTitle;
        _folders = new ChatFolders(session.Folder, session.AddedFolders);
        _notes = new ChatNotes(session.Notes);
        _saver = CreateSaver(chat.Messages);
        _shell = session.Shell;
        _reasoningEffort = session.ReasoningEffort;
        _processes = new ChatProcesses(dependencies.Processes.GetStatus, session.Processes);
        _turns.AddRange(chat.Turns.Select(turn => turn.ToTurn()));
        if (chat.Turns.Count > 0) _subagent.AddNotesAboutInterrupted(chat.Turns[^1]);
        _main = CreateMainModel(chat.Messages);
        _main.CountTokens();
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
        get { lock (_gate) return _folders.Working; }
    }

    /// <summary>A snapshot of the chat's other folders, in the order they were added.</summary>
    public IReadOnlyList<string> AddedFolders
    {
        get { lock (_gate) return [.. _folders.Added]; }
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
        get { lock (_gate) return _slot.IsRunning; }
    }

    /// <summary>What a tool is asking the user, which it waits for. Null when there is no
    /// question.</summary>
    public UserQuestion? Question
    {
        get { lock (_gate) return _questions.Current; }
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
        get { lock (_gate) return _meter.Tokens; }
    }

    /// <summary>The size of the model's context: what the server last reported, or else what the user
    /// entered. The server is asked in every run. Null when neither is known.</summary>
    public int? MaxContextTokens
    {
        get { lock (_gate) return _meter.MaxTokens; }
    }

    /// <summary>The reasoning effort that was chosen for this chat, or null when it uses that of the settings. One that
    /// was chosen for another server or model than that of the settings doesn't count, but does again when that
    /// comes back.</summary>
    public string? ReasoningEffort
    {
        get
        {
            lock (_gate)
            {
                return _dependencies.GetSettings().Server is { } server && _reasoningEffort?.IsFor(server) == true
                    ? _reasoningEffort.Level
                    : null;
            }
        }
    }

    /// <summary>Why the chat couldn't be saved the last time. Null when it is saved.</summary>
    public string? SaveError
    {
        get { lock (_gate) return _saver.Error; }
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
                return new ChatListItem(Id, GetTitle(), _updated, _folders.Working, _slot.IsRunning, _questions.Current is not null);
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
            _questions.Clear();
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
            if (!_slot.CanStart || !turn.CanUndo || !_turns.Contains(turn))
                return Task.FromResult(UndoResult.NotTried);

            run = _slot.Start(token => RunUndoAsync(turn, replaceable, token));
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

            var turn = _turns[^1];
            var effort = _reasoningEffort;
            run = _slot.Start(token => RunSummaryAsync(turn, effort, token));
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
        _subagent.StopByUser(subagent);
    }

    /// <summary>Adds a folder the chat can write in. The first one added before the first message is
    /// the working folder. Does nothing if the chat already has the folder.</summary>
    public void AddFolder(string path) => AddFolder(path, withNote: true);

    private void AddFolder(string path, bool withNote)
    {
        var folder = ChatFolders.Normalize(path);
        lock (_gate)
        {
            if (!_folders.Add(folder, ScratchFolder, hasStarted: _turns.Count > 0)) return;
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
        var folder = ChatFolders.Normalize(path);
        lock (_gate)
        {
            if (!_folders.Remove(folder, hasStarted: _turns.Count > 0)) return;
            AddNote($"The user removed the folder {ToolPaths.ToForwardSlashes(folder)}. "
                + "Writing there now needs the user's permission.");
        }
        OnFoldersChanged();
    }

    /// <summary>The text of a file as it was before a tool changed it. Empty if there was no file, and
    /// null if it wasn't UTF-8 text. Throws if the copy can't be read.</summary>
    public Task<string?> ReadOldTextAsync(FileChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return FileRestorer.ReadOldTextAsync(_dependencies.Store.GetBackupsFolder(Id), change);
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
        lock (_gate) _customTitle = ChatTitle.Normalize(title);
        if (HasStarted) Save(includingChat: false);
        RaiseListItemChanged();
    }

    /// <summary>Chooses a reasoning effort for this chat, with the server and model in the settings, or goes back to that
    /// of the settings for null or blank. A run that has started goes on with the one it has. Does nothing without a
    /// server.</summary>
    public void SetReasoningEffort(string? level)
    {
        lock (_gate)
        {
            if (_dependencies.GetSettings().Server is not { } server) return;
            if (!string.IsNullOrWhiteSpace(level)) _reasoningEffort = new(level, server.Url, server.Model);
            // One for another model stays, because this model didn't use it anyway.
            else if (_reasoningEffort?.IsFor(server) == true) _reasoningEffort = null;
        }
        if (HasStarted) Save(includingChat: false);
        Changed?.Invoke();
    }

    /// <summary>Like <see cref="Stop"/>. The task ends once the turn has been saved for the last
    /// time.</summary>
    internal Task StopAsync() => _slot.StopAsync();

    /// <summary>Stops the chat for good. Once the task has ended, the chat doesn't touch its files
    /// again.</summary>
    internal Task CloseAsync()
    {
        // Between saves, so that no save is still writing.
        _saver.BetweenSaves(_slot.Close);
        return StopAsync();
    }

    /// <summary>Undoes <see cref="CloseAsync"/>.</summary>
    internal void Reopen() => _slot.Reopen();

    private Task Start(string? message, IReadOnlyList<ChatImage>? images, bool withoutImages = false)
    {
        // The whole run uses this one, also if the setting changes.
        var shell = _dependencies.Shells.Resolve(_dependencies.GetSettings().Shell);
        Task run;
        lock (_gate)
        {
            if (!_slot.CanStart) return Task.CompletedTask;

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
                message = _notes.Take() + message;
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

            _updated = DateTimeOffset.UtcNow;
            // Taken here, because a folder added from now on gets a note, and mustn't be in the system
            // prompt as well.
            string[] addedFolders = [.. _folders.Added];
            // Also taken here, so that a change from now on only counts for the next run.
            var effort = _reasoningEffort;
            run = _slot.Start(token => RunAsync(
                turn, message, images, removedImages, addedFolders, shell, effort, token));
        }
        RaiseListItemChanged();
        return run;
    }

    private async Task RunAsync(
        ChatTurn turn, string? message, IReadOnlyList<ChatImage>? images, IReadOnlyList<ChatImage>? removedImages,
        IReadOnlyList<string> addedFolders, Shell shell, SavedReasoningEffort? effort,
        CancellationToken cancellationToken)
    {
        ToolContext? context = null;
        TurnCompletionReason? completion = null;
        string? error = null;
        try
        {
            var workingFolder = Folder ?? ScratchFolder;
            _main.BeginTurn(
                message, images, removedImages,
                () => SystemPrompt.Build(
                    _dependencies.GetSettings().SystemPrompt, workingFolder, addedFolders, ScratchFolder, shell.Name,
                    _dependencies.ReadInstructions));

            _dependencies.Store.CreateScratchFolder(Id);
            var server = GetRunServer(effort);
            var run = new TurnRun(turn, workingFolder, shell, _dependencies.CreateClient(server));
            context = _tools.Create(
                run, turn,
                new ProcessAccess(_dependencies.Processes, (process, _) => FollowProcess(process), UnfollowProcess),
                new SubagentAccess((prompt, token) => _subagent.RunAsync(run, prompt, token), _subagent.StopAsync));
            lock (_gate) _runShell = shell;
            _meter.StartRun(server);

            completion = await _main.RunTurnAsync(run, context, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // Stopped, which is what is left if there is neither a completion nor an error.
        }
        catch (Exception ex)
        {
            error = ErrorText.Describe(ex, IsSummarizingOn() ? null : ErrorText.ContextFullAdvice);
        }

        // Before the turn ends, because the subagent is part of it.
        await _subagent.EndAsync().ConfigureAwait(false);
        if (completion is { } reason) turn.Complete(reason);
        else if (error is not null) turn.Fail(error);
        else turn.Stop();

        _main.CountTokens();
        lock (_gate)
        {
            _updated = DateTimeOffset.UtcNow;
            // Left when the turn was stopped before the tool had a result to say it in.
            if (context?.Files.TakeNote() is { } note) AddNote(note);
        }
        _main.SaveMessages();

        // Only now, because the next run changes the turn that was being saved.
        lock (_gate)
        {
            _slot.End();
            _meter.EndRun();
            _runShell = null;
        }
        RaiseListItemChanged();
    }

    /// <summary>Lets the model summarize the chat, as the user asked, and puts the summary on the turn.</summary>
    private async Task<string?> RunSummaryAsync(
        ChatTurn turn, SavedReasoningEffort? effort, CancellationToken cancellationToken)
    {
        string? error = null;
        try
        {
            var server = GetRunServer(effort);
            _meter.StartRun(server);
            await _main.SummarizeAsync(turn, _dependencies.CreateClient(server), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // Stopped, and the messages are as they were.
        }
        catch (Exception ex)
        {
            error = ErrorText.Describe(ex);
        }

        turn.DropUnfinishedSummary();
        _main.CountTokens();
        lock (_gate)
        {
            _slot.End();
            _meter.EndRun();
        }
        RaiseListItemChanged();
        return error;
    }

    /// <summary>The server in the settings, with the reasoning effort that the whole run uses.</summary>
    /// <param name="effort">The chat's own when the run started, which wins over that of the settings.</param>
    private ServerSettings GetRunServer(SavedReasoningEffort? effort)
    {
        var server = _dependencies.GetSettings().Server ?? throw new InvalidOperationException(NoServerError);
        return effort?.IsFor(server) == true ? server with { ReasoningEffort = effort.Level } : server;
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
                var shown = files.Select(file => ToolPaths.Display(_folders.Working ?? ScratchFolder, file));
                AddNote($"The user undid your changes to these files: {string.Join(", ", shown)}. "
                    + "Read them again before you use or change them.");
            }
            Save(includingChat: true);
        }

        lock (_gate) _slot.End();
        RaiseListItemChanged();
        return result;
    }

    /// <summary>All folders the chat can write in, apart from the scratch folder.</summary>
    private IReadOnlyList<string> GetFolders()
    {
        lock (_gate) return _folders.All;
    }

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
            var processes = subagentProcesses?.GetRunning() ?? _processes.GetRunningNames();
            IEnumerable<ChatTurn> turns = subagentTurn is null ? _turns.Where(turn => !turn.IsUndone) : [subagentTurn];
            return SummaryFacts.Build(
                [_folders.Working ?? ScratchFolder, .. _folders.Added], shell.Name, processes,
                turns.SelectMany(turn => turn.Changes).Select(change => change.Path), GetShownPath,
                isSubagentPaused: subagentTurn is null && _subagent.Run is not null);
        }
    }

    private bool IsYoloModeOn() => _dependencies.GetSettings().Permissions is { YoloMode: true };

    private ChatTools CreateTools() => new(
        Id, _dependencies, GetFolders, _questions, IsYoloModeOn, AddFolder, Save, () => Changed?.Invoke());

    /// <summary>Takes away the open question if it asks for a permission and YOLO mode is on, so that the tool goes
    /// on without it. Returns at once, from any thread.</summary>
    internal void WithdrawAllowedQuestion() => _questions.WithdrawAllowed();

    /// <summary>Has the model told when a process isn't running any more. Saved at once, because the app can be
    /// closed before the tool has a result.</summary>
    private void FollowProcess(BackgroundProcess process)
    {
        lock (_gate)
        {
            // The model now means this one by the name.
            _processes.Replace(new SavedProcess(process.Id, process.Name));
            _subagent.ForgetReplaced(process.Name);
        }
        Save(includingChat: false);
    }

    /// <summary>The result of a tool tells the model that a process isn't running, so it needs no note. It is
    /// saved with that result.</summary>
    private void UnfollowProcess(BackgroundProcess process)
    {
        lock (_gate)
        {
            _processes.Remove(process.Name);
            _subagent.ForgetReplaced(process.Name);
        }
    }

    private ChatContextMeter CreateMeter() => new(
        _gate, _dependencies.Tools.Definitions, () => _dependencies.GetSettings().Server, _dependencies.GetContextSize,
        () => Changed?.Invoke());

    private ChatMainModel CreateMainModel(IReadOnlyList<ChatMessage>? messages) => new(
        _dependencies, _saver, _meter, _subagent, CreateSummarizer(), messages, () => Changed?.Invoke());

    /// <summary>Saves the chat, or only its <c>session.json</c>, as <see cref="ChatSaver.Save"/> does.</summary>
    private void Save(bool includingChat) => _saver.Save(includingChat);

    private ChatSaver CreateSaver(IReadOnlyList<ChatMessage>? messages) =>
        new(Id, _dependencies.Store, _gate, _notes, messages, GetStateToSave);

    /// <summary>What <see cref="ChatSaver"/> saves of the chat, apart from the messages and notes. Null once the chat
    /// is closed.</summary>
    // Needs _gate.
    private ChatSaver.State? GetStateToSave(bool includingChat) => _slot.IsClosed ? null : new ChatSaver.State(
        new SavedSession(
            ChatStore.SchemaVersion, Id, GetTitle(), _created, _updated, _customTitle, _folders.Working,
            _folders.Added.Count > 0 ? [.. _folders.Added] : null,
            Notes: null,
            _shell,
            _processes.ToSaved(),
            _reasoningEffort),
        includingChat ? [.. _turns] : null);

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
        !_slot.IsClosed && _subagent.Run is { IsWorking: true } run && !_slot.IsStopRequested ? run : null;

    /// <summary>Whether nothing runs, and the main model's messages have something to replace.</summary>
    // Needs _gate. The main model is only read once nothing runs.
    private bool CanSummarizeNow() => _slot.CanStart && _turns.Count > 0 && _main.CanSummarize;

    // Needs _gate.
    private ChatTurn? GetTurnToContinue() =>
        !_slot.IsRunning && _turns.LastOrDefault() is { CanContinue: true } turn ? turn : null;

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
        foreach (var note in _processes.TakeStoppedNotes()) AddNote(note);
    }

    // Needs _gate.
    private string GetTitle() => ChatTitle.Get(_customTitle, _turns.FirstOrDefault()?.UserMessage);

    ChatProcesses ISubagentHost.Processes => _processes;

    ChatNotes ISubagentHost.Notes => _notes;

    ToolContext ISubagentHost.CreateToolContext(TurnRun run, ChatTurn turn, ProcessAccess processes) =>
        _tools.Create(run, turn, processes, subagents: null);

    string[] ISubagentHost.GetFacts(Shell shell, ChatTurn subagentTurn, SubagentProcesses processes) =>
        GetFacts(shell, subagentTurn, processes);

    Task<(bool IsAnswered, TAnswer? Answer)> ISubagentHost.AskAsync<TAnswer>(
        ChatTurn turn, UserQuestion<TAnswer> question, CancellationToken cancellationToken) where TAnswer : default =>
        _questions.AskAsync(turn, question, cancellationToken);

    void ISubagentHost.Save(bool includingChat) => Save(includingChat);

    void ISubagentHost.RaiseChanged() => Changed?.Invoke();

    void ISubagentHost.AddNote(string note) => AddNote(note);

    void ISubagentHost.AddProcessNotes() => AddProcessNotes();
}
