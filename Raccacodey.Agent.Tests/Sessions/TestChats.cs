using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tests.Chat;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Tests.Sessions;

/// <summary>A <see cref="ChatManager"/> with scripted replies. By default its chats are kept in a
/// <see cref="MemoryChatStore"/>, with one shell that is never run and no instructions, so nothing touches the
/// disk. The integration tests make one on a temporary data folder, with the real ones.</summary>
internal sealed class TestChats : IAsyncDisposable
{
    private readonly Func<AppPaths, ProcessManager> _newProcesses;
    private readonly Func<string, string> _readInstructions;
    private readonly IDisposable? _owned;
    private readonly List<ChatManager> _managers = [];
    private readonly List<ProcessManager> _processManagers = [];
    private readonly ConcurrentDictionary<string, FakeChatCompletionClient> _clients = new();
    private readonly ConcurrentDictionary<string, FakeChatCompletionClient> _bySystemPrompt = new();

    public TestChats() : this(new MemoryChatStore())
    {
    }

    /// <param name="readInstructions">The instructions for a working folder, or "". None if this is null.</param>
    public TestChats(MemoryChatStore store, Func<string, string>? readInstructions = null)
        : this(
            store.Paths,
            store,
            new ShellResolver([new Shell(ShellKind.Pwsh, "PowerShell 7", "pwsh")]),
            paths => new ProcessManager(paths, deletesOldOutput: false),
            readInstructions ?? (_ => ""))
    {
    }

    /// <param name="newProcesses">Makes the process manager for each <see cref="ChatManager"/>.</param>
    /// <param name="readInstructions">The instructions for a working folder, or "".</param>
    /// <param name="owned">Disposed last, such as the data folder.</param>
    public TestChats(
        AppPaths paths,
        IChatStore store,
        ShellResolver shells,
        Func<AppPaths, ProcessManager> newProcesses,
        Func<string, string> readInstructions,
        IDisposable? owned = null)
    {
        Paths = paths;
        Store = store;
        Shells = shells;
        _newProcesses = newProcesses;
        _readInstructions = readInstructions;
        _owned = owned;
        Processes = newProcesses(Paths);
        Manager = Reload();
    }

    public AppPaths Paths { get; }
    public IChatStore Store { get; }
    public ChatManager Manager { get; private set; }

    /// <summary>The processes of the chats. <see cref="Reload"/> makes a new one, and those of the old one go
    /// on until this is disposed.</summary>
    public ProcessManager Processes { get; private set; }

    /// <summary>The replies for every chat that <see cref="For"/> wasn't called for.</summary>
    public FakeChatCompletionClient Llm { get; } = new();

    public StubTool Tool { get; } = new("read_file");

    /// <summary>The tools of every chat, if not only <see cref="Tool"/>. A change only counts after
    /// <see cref="Reload"/>.</summary>
    public IReadOnlyList<ITool>? Tools { get; set; }

    /// <summary>Setting it tells the manager, like the settings store of the app.</summary>
    public AppSettings Settings
    {
        get;
        set
        {
            field = value;
            Manager.OnSettingsChanged();
        }
    } = new(new ServerSettings("http://localhost/v1"));

    /// <summary>What saving the settings throws, if anything.</summary>
    public Exception? SettingsFailure { get; set; }

    /// <summary>A change only counts after <see cref="Reload"/>.</summary>
    public ShellResolver Shells { get; set; }

    public ConcurrentQueue<ServerSettings> ServersUsed { get; } = [];
    public Func<ServerSettings, Task<int?>> ContextSize { get; set; } = _ => Task.FromResult<int?>(null);
    public Func<ServerSettings, Task<bool?>> Vision { get; set; } = _ => Task.FromResult<bool?>(null);
    public Func<ServerSettings, Task<ReasoningLevels?>> Levels { get; set; } =
        _ => Task.FromResult<ReasoningLevels?>(null);

    /// <summary>The replies for the chat that begins with this message. Chats that run at the same
    /// time each need their own.</summary>
    public FakeChatCompletionClient For(string firstMessage) => _clients.GetOrAdd(firstMessage, _ => new());

    /// <summary>A new manager on the same data folder, as after a restart. The old one isn't told,
    /// as when the app has crashed.</summary>
    public ChatManager Reload(TimeSpan? stopTimeout = null)
    {
        Processes = _newProcesses(Paths);
        _processManagers.Add(Processes);
        Manager = new ChatManager(new ChatDependencies(
            Store,
            new ToolSet(Tools ?? [Tool]),
            Shells,
            Processes,
            () => Settings,
            change =>
            {
                if (SettingsFailure is { } failure) throw failure;
                Settings = change(Settings);
            },
            server =>
            {
                ServersUsed.Enqueue(server);
                return new RoutingClient(this);
            },
            server => ContextSize(server),
            server => Vision(server),
            server => Levels(server),
            _readInstructions))
        {
            StopTimeout = stopTimeout ?? TimeSpan.FromSeconds(30),
        };
        _managers.Add(Manager);
        return Manager;
    }

    public async Task<LiveChat> OpenAsync(Guid id)
    {
        var chat = await Manager.OpenAsync(id);
        Assert.That(chat, Is.Not.Null);
        return chat!;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var manager in _managers) await manager.StopAllAsync();
        foreach (var processes in _processManagers) await processes.StopAllAsync();
        _owned?.Dispose();
    }

    /// <summary>Waits until something that happens on another thread has happened.</summary>
    public static async Task UntilAsync(
        Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string description = "")
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail($"Never happened: {description}");
            await Task.Delay(2);
        }
    }

    public static string[] Describe(ChatTurn turn) => TurnText.Describe(turn);

    public static string[] Describe(RecordedRequest request) =>
        request.Messages.Select(message => $"{message.Role}: {message.Content}").ToArray();

    /// <summary>Finds the replies by the first message, and after a summary, which replaces that, by the system
    /// prompt, which is another one in each chat and subagent.</summary>
    private sealed class RoutingClient(TestChats owner) : IChatCompletionClient
    {
        public IAsyncEnumerable<LlmStreamEvent> StreamAsync(
            IReadOnlyList<ChatMessage> messages, IReadOnlyList<ChatTool> tools, CancellationToken cancellationToken)
        {
            var systemPrompt = messages[0].Content;
            if (owner._clients.TryGetValue(messages[1].Content, out var client))
                owner._bySystemPrompt[systemPrompt] = client;
            else
                client = owner._bySystemPrompt.GetValueOrDefault(systemPrompt, owner.Llm);
            return client.StreamAsync(messages, tools, cancellationToken);
        }
    }
}
