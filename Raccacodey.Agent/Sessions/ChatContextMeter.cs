using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Sessions;

/// <summary>
/// How much of the model's context a chat takes up, and how large that context is, as the server of its run or of the
/// settings says. Can be used from any thread.
/// </summary>
/// <remarks>
/// It has no lock of its own, but takes the chat's, like <see cref="ChatQuestions"/>, so that the chat's properties
/// read it in the same hold of the lock as the rest. It never holds the lock while it counts or waits for the server.
/// </remarks>
/// <param name="gate">The chat's lock, which guards this too.</param>
/// <param name="tools">The tools that every request has, which count too.</param>
/// <param name="getServer">The server in the settings now, or null.</param>
/// <param name="getContextSize">Asks a server for its context size. Returns null when the server doesn't say, and
/// doesn't throw.</param>
/// <param name="raiseChanged">Raises the chat's <see cref="LiveChat.Changed"/>. Called without the gate.</param>
internal sealed class ChatContextMeter(
    Lock gate, IReadOnlyList<ChatTool> tools, Func<ServerSettings?> getServer,
    Func<ServerSettings, Task<int?>> getContextSize, Action raiseChanged)
{
    private readonly ContextSizeAnswers _answers = new();
    // The server that the run uses, which goes on with it when the user chooses another one. Null between runs.
    private ServerSettings? _runServer;

    /// <summary>How much of the context the next request takes up, as of the last <see cref="Count"/>. Needs the
    /// gate.</summary>
    public int Tokens { get; private set; }

    /// <summary>The size of the model's context: what the server last reported, or else what the user entered. Null
    /// when neither is known. Needs the gate.</summary>
    public int? MaxTokens => _answers.Get(_runServer, getServer());

    /// <summary>Counts the next request of a chat's messages, which are none for null. Only for the run, or before
    /// the chat is used.</summary>
    public void Count(ChatSession? session)
    {
        var tokens = session?.CountInputTokens(tools) ?? 0;
        lock (gate) Tokens = tokens;
    }

    /// <summary>Makes this the server of the run, and asks it for its size without waiting. The last answer of the
    /// same server counts until the new one is there.</summary>
    public void StartRun(ServerSettings server)
    {
        lock (gate) _runServer = server;
        _ = FindSizeAsync(server);
    }

    /// <summary>Forgets the server of the run, at its end. Needs the gate.</summary>
    public void EndRun() => _runServer = null;

    private async Task FindSizeAsync(ServerSettings server)
    {
        int question;
        lock (gate) question = _answers.Ask(server);

        var size = await getContextSize(server).ConfigureAwait(false);
        bool isKept;
        // A later run can have asked another server in the meantime, or already have an answer.
        lock (gate) isKept = _answers.Answer(server, question, size);
        if (isKept) raiseChanged();
    }
}
