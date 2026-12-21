using System.Net;
using System.Text;
using System.Text.Json;

namespace Raccacodey.Agent.Llm;

/// <summary>Finds out whether a server works, which models it has, how much context it allows, whether it
/// takes images, and which reasoning efforts it has.</summary>
public sealed class ServerProbe
{
    private const string ChatCompletionsPath = "/chat/completions";

    private readonly ServerClientFactory _clients;

    public ServerProbe(ServerClientFactory clients)
    {
        ArgumentNullException.ThrowIfNull(clients);
        _clients = clients;
    }

    /// <summary>The limit for all of <see cref="ConnectAsync"/>, and for each request of the others. The
    /// clients from the factory have none of their own.</summary>
    internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Asks the server for its models, trying the URL both with and without <c>/v1</c>.
    /// Every failure is returned as a message. It only throws when
    /// <paramref name="cancellationToken"/> is cancelled.</summary>
    public async Task<ConnectResult> ConnectAsync(
        string url, string? apiKey, CancellationToken cancellationToken = default)
    {
        if (ParseAddress(url) is not { } address)
            return new ConnectResult(null, [], "That isn't a server address. It should look like http://localhost:8080.");

        var server = address.Authority;
        var candidates = GetCandidates(address);

        ConnectResult Failed(string message, string detail) =>
            new(candidates[0], [], $"{message} Details: {detail}");

        if (apiKey is not null && apiKey.Any(c => c is < ' ' or > '~'))
            return Failed("The API key can't be sent.", "It contains a line break or a character that isn't plain ASCII.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);

        var problems = new List<string>();
        foreach (var candidate in candidates)
        {
            try
            {
                using var http = _clients.CreateHttpClient(new ServerSettings(candidate, apiKey));
                using var request = new HttpRequestMessage(HttpMethod.Get, "models");
                using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    var models = await ReadModelNamesAsync(response, timeout.Token).ConfigureAwait(false);
                    if (models is not null) return new ConnectResult(candidate, models, null);

                    problems.Add($"{request.RequestUri} didn't answer with a list of models.");
                    continue;
                }

                var problem = await DescribeFailureAsync(request, response, timeout.Token).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    var wanted = string.IsNullOrWhiteSpace(apiKey) ? "an API key" : "a different API key";
                    return Failed($"The server at {server} wants {wanted}.", problem);
                }

                problems.Add(problem);
            }
            catch (HttpRequestException ex)
            {
                // The outer message can be as vague as "see inner exception".
                return Unreachable(ex.GetBaseException().Message);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Unreachable($"It didn't answer within {Timeout.TotalSeconds} seconds.");
            }
        }

        return Failed(
            $"The server at {server} answered, but it doesn't look like an OpenAI-compatible server.",
            string.Join(" ", problems));

        ConnectResult Unreachable(string detail) =>
            Failed($"Can't reach the server at {server}. Check the address, and that the server is running.", detail);
    }

    /// <summary>The server's context size in tokens, or null when it doesn't say. OpenAI's API has
    /// no field for it, so this looks for what some servers add: llama.cpp's <c>/props</c>, then
    /// <c>max_model_len</c> from <c>models</c>, as vLLM has. It only throws when
    /// <paramref name="cancellationToken"/> is cancelled.</summary>
    public async Task<int?> GetContextSizeAsync(ServerSettings server, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);

        // /props is at the root of the server, not under /v1.
        return await TryReadAsync(server, "/props", root => Positive(ReadPropsContextSize(root)), cancellationToken).ConfigureAwait(false)
            ?? await TryReadAsync(server, "models", root => Positive(ReadMaxModelLen(root, server.Model)), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whether the server's model can take images, from <c>modalities.vision</c> in llama.cpp's
    /// <c>/props</c>. Null when the server doesn't say. It only throws when <paramref name="cancellationToken"/> is
    /// cancelled.</summary>
    public Task<bool?> GetVisionAsync(ServerSettings server, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        return TryReadAsync(
            server, "/props",
            root => TryGet(root, "modalities", out var modalities) ? ReadBool(modalities, "vision") : null,
            cancellationToken);
    }

    /// <summary>The reasoning efforts of the server's model, or null when the server doesn't say. OpenAI's API has
    /// nothing for it, so this looks for what some servers add, and stops at the first that says something. It only
    /// throws when <paramref name="cancellationToken"/> is cancelled.</summary>
    public async Task<ReasoningLevels?> GetReasoningLevelsAsync(
        ServerSettings server, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        var model = string.IsNullOrWhiteSpace(server.Model) ? null : server.Model;

        // llama.cpp's router needs the model, and would load it without autoload=false.
        var props = model is null ? "/props" : $"/props?model={Uri.EscapeDataString(model)}&autoload=false";
        var levels = await TryReadAsync(server, props, ReadPropsLevels, cancellationToken).ConfigureAwait(false)
            ?? await TryReadAsync(server, "models", root => ReadOpenRouterLevels(root, model), cancellationToken).ConfigureAwait(false);
        if (levels is not null || model is null) return levels;

        return await TryReadAsync(server, "/api/show", ReadOllamaLevels, cancellationToken, body: new { model }).ConfigureAwait(false)
            ?? await TryReadAsync(server, "/api/v1/models", root => ReadLmStudioLevels(root, model), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What <paramref name="read"/> finds in the answer, or null if there is no useful answer. With a
    /// <paramref name="body"/> it is a POST with that as JSON, and otherwise a GET.</summary>
    private async Task<T?> TryReadAsync<T>(
        ServerSettings server, string path, Func<JsonElement, T?> read, CancellationToken cancellationToken,
        object? body = null)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);

            using var http = _clients.CreateHttpClient(server);
            using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, path);
            if (body is not null)
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return default;

            using var doc = await ParseAsync(response, timeout.Token).ConfigureAwait(false);
            return read(doc.RootElement);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A server that doesn't say is normal, and this is never worth stopping a chat for.
            return default;
        }
    }

    private static int? Positive(int? size) => size is > 0 ? size : null;

    private static int? ReadPropsContextSize(JsonElement root) =>
        // Some builds have it at the top level.
        (TryGet(root, "default_generation_settings", out var settings) ? ReadInt(settings, "n_ctx") : null)
            ?? ReadInt(root, "n_ctx");

    /// <summary>The <c>max_model_len</c> of <paramref name="model"/>, or of the first model that has
    /// one.</summary>
    private static int? ReadMaxModelLen(JsonElement root, string? model)
    {
        if (!TryGet(root, "data", out var data) || data.ValueKind != JsonValueKind.Array) return null;

        int? first = null;
        foreach (var item in data.EnumerateArray())
        {
            if (ReadInt(item, "max_model_len") is not { } length) continue;
            if (!string.IsNullOrWhiteSpace(model) && ReadString(item, "id") == model) return length;
            first ??= length;
        }
        return first;
    }

    /// <summary>From llama.cpp's <c>/props</c>. It accepts <c>none</c> with any template, also when that isn't among
    /// the levels, but some templates ignore it.</summary>
    private static ReasoningLevels? ReadPropsLevels(JsonElement root)
    {
        if (!TryGet(root, "chat_template_caps", out var caps)) return null;
        if (ReadBool(caps, "supports_reasoning_effort") == false) return ReasoningLevels.Read([ReasoningLevels.Off], null);

        // An empty list means that its test of the template failed.
        return ReadWords(caps, "reasoning_effort_levels") is { Count: > 0 } words
            ? ReasoningLevels.Read([ReasoningLevels.Off, .. words], null)
            : null;
    }

    /// <summary>From OpenRouter's fields in <c>models</c>. Without a <paramref name="model"/> it is the only one, if
    /// there is just one.</summary>
    private static ReasoningLevels? ReadOpenRouterLevels(JsonElement root, string? model)
    {
        if (!TryGet(root, "data", out var data) || data.ValueKind != JsonValueKind.Array) return null;

        var item = model is not null ? data.EnumerateArray().FirstOrDefault(m => ReadString(m, "id") == model)
            : data.GetArrayLength() == 1 ? data[0]
            : default;

        // Other servers don't have this list, and then a field that is missing says nothing.
        var parameters = ReadWords(item, "supported_parameters");
        if (parameters is not null && !parameters.Contains("reasoning_effort")) return ReasoningLevels.None;

        // OpenRouter's routers take a level, but have no "reasoning", since the levels depend on the model they pick.
        if (!TryGet(item, "reasoning", out var reasoning) || reasoning.ValueKind != JsonValueKind.Object) return null;
        if (!reasoning.TryGetProperty("supported_efforts", out var efforts))
            return parameters is null ? null : ReasoningLevels.None;

        // The default effort of a model that doesn't reason by default is only what it uses once it is turned on.
        var defaultWord = ReadBool(reasoning, "default_enabled") == false
            ? ReasoningLevels.Off
            : ReadString(reasoning, "default_effort");
        if (efforts.ValueKind != JsonValueKind.Null) return ReadLevels(reasoning, "supported_efforts", defaultWord);

        var isMandatory = ReadBool(reasoning, "mandatory") == true;
        return ReasoningLevels.Read(
            ReasoningLevels.Common.Where(level => !isMandatory || level != ReasoningLevels.Off), defaultWord);
    }

    /// <summary>From Ollama's <c>/api/show</c>.</summary>
    private static ReasoningLevels? ReadOllamaLevels(JsonElement root) =>
        TryGet(root, "thinking", out var thinking) ? ReadLevels(thinking, "values", ReadWord(thinking, "default")) : null;

    /// <summary>From LM Studio's own list of models, where a model can also go by the name it was loaded
    /// with.</summary>
    private static ReasoningLevels? ReadLmStudioLevels(JsonElement root, string model)
    {
        if (!TryGet(root, "models", out var models) || models.ValueKind != JsonValueKind.Array) return null;

        var item = models.EnumerateArray().FirstOrDefault(m => ReadString(m, "key") == model || IsLoadedAs(m, model));
        if (!TryGet(item, "capabilities", out var capabilities) || capabilities.ValueKind != JsonValueKind.Object) return null;

        return TryGet(capabilities, "reasoning", out var reasoning)
            ? ReadLevels(reasoning, "allowed_options", ReadWord(reasoning, "default"))
            : ReasoningLevels.None;
    }

    private static bool IsLoadedAs(JsonElement item, string model) =>
        TryGet(item, "loaded_instances", out var instances)
        && instances.ValueKind == JsonValueKind.Array
        && instances.EnumerateArray().Any(instance => ReadString(instance, "id") == model);

    /// <summary>The levels in the array <paramref name="name"/>, where an empty one means there are none to
    /// choose.</summary>
    private static ReasoningLevels? ReadLevels(JsonElement element, string name, string? defaultWord) =>
        TryGet(element, name, out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() == 0
            ? ReasoningLevels.None
            : ReasoningLevels.Read(ReadWords(element, name) ?? [], defaultWord);

    /// <summary>The names in the <c>data</c> array, or null if the answer isn't JSON with one.</summary>
    private static async Task<IReadOnlyList<string>?> ReadModelNamesAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var doc = await ParseAsync(response, cancellationToken).ConfigureAwait(false);
            if (!TryGet(doc.RootElement, "data", out var data) || data.ValueKind != JsonValueKind.Array) return null;

            return data.EnumerateArray()
                .Select(item => ReadString(item, "id"))
                .OfType<string>()
                .Where(id => id.Length > 0)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        // InvalidOperationException is for text that isn't valid UTF-8.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<string> DescribeFailureAsync(
        HttpRequestMessage request, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var status = $"{(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd();
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var body = string.Join(' ', Encoding.UTF8.GetString(bytes).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        // The source of an error page tells the user nothing.
        if (body.Length == 0 || body.StartsWith('<')) return $"{request.RequestUri} answered {status}.";
        return $"{request.RequestUri} answered {status}: {(body.Length > 200 ? body[..200] + "…" : body)}";
    }

    private static async Task<JsonDocument> ParseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static Uri? ParseAddress(string? url)
    {
        var text = url?.Trim() ?? "";
        // Without a scheme, "localhost:8080" would be read as one named "localhost".
        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;

        return Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                ? uri
                : null;
    }

    /// <summary>The URLs to try, in order, with no trailing slash. A query is dropped, because
    /// nothing can be added after it.</summary>
    private static string[] GetCandidates(Uri address)
    {
        var root = address.GetLeftPart(UriPartial.Authority);
        var path = address.AbsolutePath.TrimEnd('/');
        if (path.EndsWith(ChatCompletionsPath, StringComparison.OrdinalIgnoreCase))
            path = path[..^ChatCompletionsPath.Length].TrimEnd('/');

        var url = root + path;
        return path.Length == 0 ? [url + "/v1", url] : [url, url + "/v1"];
    }

    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value);
    }

    private static int? ReadInt(JsonElement element, string name) =>
        TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;

    private static bool? ReadBool(JsonElement element, string name) =>
        TryGet(element, name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static string? ReadString(JsonElement element, string name) =>
        TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The words in the array <paramref name="name"/>, or null if there is no such array. Anything else in it
    /// is left out.</summary>
    private static IReadOnlyList<string>? ReadWords(JsonElement element, string name) =>
        TryGet(element, name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(ToWord).OfType<string>().ToList()
            : null;

    private static string? ReadWord(JsonElement element, string name) =>
        TryGet(element, name, out var value) ? ToWord(value) : null;

    /// <summary>A string, or <c>true</c> or <c>false</c> as text, as Ollama mixes them.</summary>
    private static string? ToWord(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null,
    };
}
