using System.Text.Json;
using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Tests.Llm;

[TestFixture]
public class ServerClientFactoryTests
{
    private sealed class StubFactory(HttpMessageHandler? handler = null) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => handler is null ? new() : new(handler);
    }

    private static ServerSettings Server(string url = "http://localhost:8080/v1", string? apiKey = null, string? model = "m") =>
        new(url, apiKey, model);

    [Test]
    public void CreateHttpClient_EnforcesTrailingSlashOnBaseAddress()
    {
        var factory = new ServerClientFactory(new StubFactory());

        using var http = factory.CreateHttpClient(Server("http://localhost:8080/v1"));

        Assert.That(http.BaseAddress, Is.EqualTo(new Uri("http://localhost:8080/v1/")));
    }

    [Test]
    public void CreateHttpClient_KeepsExistingTrailingSlash()
    {
        var factory = new ServerClientFactory(new StubFactory());

        using var http = factory.CreateHttpClient(Server("http://localhost:8080/v1/"));

        Assert.That(http.BaseAddress, Is.EqualTo(new Uri("http://localhost:8080/v1/")));
    }

    [Test]
    public void CreateHttpClient_SetsBearerAuth_WhenApiKeyPresent()
    {
        var factory = new ServerClientFactory(new StubFactory());

        using var http = factory.CreateHttpClient(Server(apiKey: "secret"));

        Assert.That(http.DefaultRequestHeaders.Authorization?.Scheme, Is.EqualTo("Bearer"));
        Assert.That(http.DefaultRequestHeaders.Authorization?.Parameter, Is.EqualTo("secret"));
    }

    [TestCase(null)]
    [TestCase("  ")]
    public void CreateHttpClient_LeavesAuthUnset_WhenApiKeyBlank(string? apiKey)
    {
        var factory = new ServerClientFactory(new StubFactory());

        using var http = factory.CreateHttpClient(Server(apiKey: apiKey));

        Assert.That(http.DefaultRequestHeaders.Authorization, Is.Null);
    }

    [Test]
    public void CreateHttpClient_DisablesTimeout_SoStreamingTurnsAreUnbounded()
    {
        var factory = new ServerClientFactory(new StubFactory());

        using var http = factory.CreateHttpClient(Server());

        Assert.That(http.Timeout, Is.EqualTo(Timeout.InfiniteTimeSpan));
    }

    [TestCase(null, "local-model")]
    [TestCase(" ", "local-model")]
    [TestCase("qwen", "qwen")]
    public async Task CreateCompletionClient_SendsTheModelToTheServersUrl(string? model, string sentModel)
    {
        var handler = FakeHttpMessageHandler.ReturnsOk("data: [DONE]\n\n", "text/event-stream");
        var factory = new ServerClientFactory(new StubFactory(handler));

        var client = factory.CreateCompletionClient(Server(model: model));
        await foreach (var _ in client.StreamAsync([], [], CancellationToken.None)) { }

        using var body = JsonDocument.Parse(handler.RequestBodies.Single());
        Assert.That(body.RootElement.GetProperty("model").GetString(), Is.EqualTo(sentModel));
        Assert.That(handler.Requests.Single().RequestUri, Is.EqualTo(new Uri("http://localhost:8080/v1/chat/completions")));
    }

    [TestCase("high", "high")]
    [TestCase("none", "none")]
    [TestCase(null, null)]
    [TestCase("", null)]
    [TestCase("  ", null)]
    public async Task CreateCompletionClient_SendsTheReasoningEffort_UnlessItIsBlank(string? effort, string? sentEffort)
    {
        var handler = FakeHttpMessageHandler.ReturnsOk("data: [DONE]\n\n", "text/event-stream");
        var factory = new ServerClientFactory(new StubFactory(handler));

        var client = factory.CreateCompletionClient(Server() with { ReasoningEffort = effort });
        await foreach (var _ in client.StreamAsync([], [], CancellationToken.None)) { }

        using var body = JsonDocument.Parse(handler.RequestBodies.Single());
        var isSent = body.RootElement.TryGetProperty("reasoning_effort", out var sent);
        Assert.That(isSent, Is.EqualTo(sentEffort is not null));
        if (isSent) Assert.That(sent.GetString(), Is.EqualTo(sentEffort));
    }
}
