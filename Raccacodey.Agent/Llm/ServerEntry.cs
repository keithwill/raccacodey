namespace Raccacodey.Agent.Llm;

/// <summary>What is entered in the server form, and what follows from it: what Save would save, what to ask the
/// server and what to tell the user. The form asks the server and passes on its answers.</summary>
public sealed class ServerEntry
{
    // What the server said about its context size, for the server and model it was asked about.
    private ContextSizeAnswer? _lastAnswer;

    /// <param name="saved">The settings that are saved now. Null on the first run.</param>
    public ServerEntry(ServerSettings? saved)
    {
        Saved = saved;
        Url = saved?.Url ?? "";
        ApiKey = saved?.ApiKey ?? "";
        Model = saved?.Model;
        ContextSize = saved?.GetContextSize();
    }

    /// <summary>The settings that are saved now. Null until something is.</summary>
    public ServerSettings? Saved { get; private set; }

    /// <summary>Whether this form has saved, so it can say so while nothing has changed since.</summary>
    public bool WasSaved { get; private set; }

    /// <summary>As typed.</summary>
    public string Url { get; private set; }

    /// <summary>As typed. Can be blank.</summary>
    public string ApiKey { get; private set; }

    /// <summary>As typed or chosen. Can be blank.</summary>
    public string? Model { get; private set; }

    /// <summary>The entered size, also while the field isn't shown.</summary>
    public int? ContextSize { get; set; }

    /// <summary>The API key to send: null when it is blank.</summary>
    public string? ApiKeyToSend => NullIfBlank(ApiKey);

    public bool IsConnecting { get; private set; }

    /// <summary>What Connect found for the URL and API key in the fields. Null while connecting, and when they
    /// have changed since.</summary>
    public ConnectResult? Result { get; private set; }

    /// <summary>Null when there is nothing to save yet. What was typed can lack the http:// or the /v1 that is
    /// needed, so only a URL from Connect can be saved, or the one that already is.</summary>
    public string? SavableUrl =>
        Result is not null ? Result.Url
        : Saved is not null && Url.Trim() == Saved.Url && ApiKeyToSend == Saved.ApiKey ? Saved.Url
        : null;

    /// <summary>What Save would save. Null when there is nothing to save yet.</summary>
    public ServerSettings? Entered => SavableUrl is { } url
        // What the server reports wins, so an old number is of no use then.
        ? new(url, ApiKeyToSend, NullIfBlank(Model), ReportedContextSize is null ? ContextSize : null)
        : null;

    /// <summary>What to ask for the context size. Null when not connected.</summary>
    public ServerSettings? Connected =>
        Result is { Success: true } connected ? new(connected.Url, ApiKeyToSend, NullIfBlank(Model)) : null;

    /// <summary>The context size that the server reported for the model in the field. Null if it hasn't answered,
    /// or doesn't say.</summary>
    public int? ReportedContextSize => Answer?.Size;

    public bool CanConnect => !IsConnecting && !string.IsNullOrWhiteSpace(Url);

    public bool CanSave => !IsConnecting && SavableUrl is not null;

    /// <summary>Whether Save would save a URL that Connect couldn't reach.</summary>
    public bool SavesFailedUrl => Result is { Success: false, Url: not null };

    /// <summary>Whether to show that the settings are saved: this form saved them, and nothing has changed
    /// since.</summary>
    public bool ShowsSaved => WasSaved && Entered == Saved;

    /// <summary>Whether to ask for the context size: the server doesn't say, or there is no answer yet but there
    /// is a number.</summary>
    public bool ShowsContextSize =>
        Answer is { } answer ? answer.Size is null : ContextSize is not null || Saved?.ContextSize is not null;

    /// <summary>The help under the model field.</summary>
    public string ModelHelp => Result switch
    {
        { Success: true, Models.Count: 0 } => "The server didn't list any models. Type a name, or leave this blank.",
        { Success: true } when NullIfBlank(Model) is { } model && !Result.Models.Contains(model) =>
            "The server doesn't list this model.",
        { Success: true, Models.Count: > 1 } => $"Choose one of the server's {Result.Models.Count} models, or type a name.",
        { Success: true } => "The only model on the server.",
        _ => "Connect to list the server's models. Can be blank if it only has one.",
    };

    private ContextSizeAnswer? Answer => _lastAnswer is { } answer && answer.Server == Connected ? answer : null;

    public void SetUrl(string? url)
    {
        Url = url ?? "";
        Result = null;
    }

    public void SetApiKey(string? apiKey)
    {
        ApiKey = apiKey ?? "";
        Result = null;
    }

    /// <summary>Returns whether to ask for the context size again, since some servers have a size for each
    /// model.</summary>
    public bool SetModel(string? model)
    {
        var before = Connected;
        Model = model;
        return Connected is not null && Connected != before;
    }

    /// <summary>Returns false if Connect can't start now. Enter submits the form even where the button is
    /// disabled.</summary>
    public bool StartConnecting()
    {
        if (!CanConnect) return false;
        IsConnecting = true;
        Result = null;
        return true;
    }

    /// <param name="result">Null if connecting was cancelled.</param>
    public void FinishConnecting(ConnectResult? result)
    {
        IsConnecting = false;
        Result = result;
        if (result is { Models.Count: 1 } && NullIfBlank(Model) is null) Model = result.Models[0];
    }

    /// <summary>What the server said about its context size. It is ignored if another model or server has been
    /// chosen while it was asked.</summary>
    /// <param name="size">Null if the server doesn't say.</param>
    public void SetContextSizeAnswer(ServerSettings server, int? size)
    {
        if (server == Connected) _lastAnswer = new(server, size);
    }

    /// <summary>The server's models that contain the text, for the model field to offer.</summary>
    public IEnumerable<string> FindModels(string? text)
    {
        IEnumerable<string> models = Result?.Models ?? [];
        return string.IsNullOrWhiteSpace(text)
            ? models
            : models.Where(model => model.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary><see cref="Entered"/> has been saved. The form stays open in the settings page, so it goes on from
    /// here.</summary>
    public void MarkSaved(ServerSettings server)
    {
        Saved = server;
        Url = server.Url;
        ContextSize = server.ContextSize;
        WasSaved = true;
    }

    private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private sealed record ContextSizeAnswer(ServerSettings Server, int? Size);
}
