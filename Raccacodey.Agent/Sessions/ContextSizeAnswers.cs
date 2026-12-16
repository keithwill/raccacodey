using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Sessions;

/// <summary>
/// What the server last said about its context size. The questions are numbered, so that a late answer can't replace
/// a newer one, and an answer only counts for the server that gave it. Not thread-safe: the chat's lock guards it.
/// </summary>
internal sealed class ContextSizeAnswers
{
    private ServerSettings? _server;
    // Null until the server has said, and if it doesn't say.
    private int? _size;
    private int _asked;
    private int _answered;

    /// <summary>Records that a server is being asked, and returns the number of the question for
    /// <see cref="Answer"/>. The last answer of the same server counts until the new one is there.</summary>
    public int Ask(ServerSettings server)
    {
        if (!server.IsSameServer(_server)) _size = null;
        _server = server;
        return ++_asked;
    }

    /// <summary>Keeps the answer to a question, unless another server has been asked since, or a later question has
    /// been answered. Returns whether it was kept.</summary>
    public bool Answer(ServerSettings server, int question, int? size)
    {
        if (!server.IsSameServer(_server) || question < _answered) return false;
        _answered = question;
        _size = size;
        return true;
    }

    /// <summary>The size of the model's context: what the server last reported, or else what the user entered.</summary>
    /// <param name="runServer">The server of the run, which goes on with it when the user chooses another one. Null
    /// between runs.</param>
    /// <param name="current">The server in the settings.</param>
    public int? Get(ServerSettings? runServer, ServerSettings? current)
    {
        if ((runServer ?? current) is not { } server) return null;
        if (_size is { } reported && server.IsSameServer(_server)) return reported;
        // A number that was entered during the run counts at once.
        return (server.IsSameServer(current) ? current! : server).GetContextSize();
    }
}
