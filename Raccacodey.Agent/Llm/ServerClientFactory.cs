using System.Net.Http.Headers;

namespace Raccacodey.Agent.Llm;

/// <summary>Builds an <see cref="IChatCompletionClient"/> for a <see cref="ServerSettings"/>, so
/// that the address, API key and timeout are set up in one place.</summary>
public sealed class ServerClientFactory
{
    // Sent when the model is blank. Servers with a single model (the common local case) ignore
    // the field, but the wire format needs a value.
    private const string FallbackModel = "local-model";

    private readonly IHttpClientFactory _httpFactory;

    public ServerClientFactory(IHttpClientFactory httpFactory)
    {
        ArgumentNullException.ThrowIfNull(httpFactory);
        _httpFactory = httpFactory;
    }

    /// <summary>A chat client for <paramref name="server"/>, using its model, or
    /// <c>"local-model"</c> when that is blank, and its reasoning effort.</summary>
    public IChatCompletionClient CreateCompletionClient(ServerSettings server)
    {
        ArgumentNullException.ThrowIfNull(server);

        var model = string.IsNullOrWhiteSpace(server.Model) ? FallbackModel : server.Model;
        return new OpenAIChatCompletionClient(CreateHttpClient(server), model, server.ReasoningEffort);
    }

    /// <summary>An <see cref="HttpClient"/> for <paramref name="server"/>: its URL with a trailing
    /// slash (so relative request URIs resolve under it), bearer auth when there is an API key, and
    /// no timeout, so a long reply is never cut off.</summary>
    public HttpClient CreateHttpClient(ServerSettings server)
    {
        ArgumentNullException.ThrowIfNull(server);

        var url = server.Url.EndsWith('/') ? server.Url : server.Url + "/";
        var http = _httpFactory.CreateClient();
        http.BaseAddress = new Uri(url);
        http.DefaultRequestHeaders.Authorization = string.IsNullOrWhiteSpace(server.ApiKey)
            ? null
            : new AuthenticationHeaderValue("Bearer", server.ApiKey);
        http.Timeout = Timeout.InfiniteTimeSpan;
        return http;
    }
}
