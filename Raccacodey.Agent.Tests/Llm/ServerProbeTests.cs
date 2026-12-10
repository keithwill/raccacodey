using System.Net;
using System.Net.Sockets;
using System.Text;
using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Tests.Llm;

[TestFixture]
public class ServerProbeTests
{
    private const string OneModel = """{"object":"list","data":[{"id":"qwen","object":"model"}]}""";

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>A body that starts but never ends.</summary>
    private sealed class EndlessContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(
            Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static ServerProbe Probe(HttpMessageHandler handler) => new(new ServerClientFactory(new StubFactory(handler)));

    private static HttpResponseMessage Answer(
        string body, HttpStatusCode status = HttpStatusCode.OK, string contentType = "application/json") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, contentType) };

    /// <summary>A server with only these paths. Anything else is 404.</summary>
    private static FakeHttpMessageHandler ServerWith(params (string Path, Func<HttpResponseMessage> Answer)[] paths) =>
        new((request, _) =>
        {
            var match = paths.FirstOrDefault(p => p.Path == request.RequestUri!.AbsolutePath);
            return Task.FromResult(match.Answer?.Invoke() ?? Answer("not here", HttpStatusCode.NotFound, "text/plain"));
        });

    private static string[] Asked(FakeHttpMessageHandler handler) =>
        handler.Requests.Select(r => r.RequestUri!.AbsoluteUri).ToArray();

    // URL rules

    [TestCase("http://box:8080", "http://box:8080/v1", TestName = "Connect_NoPath_TriesV1First")]
    [TestCase("http://box:8080/", "http://box:8080/v1", TestName = "Connect_OnlyASlash_IsNoPath")]
    [TestCase("http://box:8080/v1", "http://box:8080/v1", TestName = "Connect_WithPath_TriesItFirst")]
    [TestCase("http://box:8080/api/v1/", "http://box:8080/api/v1", TestName = "Connect_TrailingSlash_IsRemoved")]
    [TestCase("https://box/v1", "https://box/v1", TestName = "Connect_Https_IsKept")]
    [TestCase("box:8080", "http://box:8080/v1", TestName = "Connect_NoScheme_AddsHttp")]
    [TestCase("localhost", "http://localhost/v1", TestName = "Connect_NoSchemeOrPort_AddsHttp")]
    [TestCase("  box:8080/v1  ", "http://box:8080/v1", TestName = "Connect_SpacesAround_AreRemoved")]
    [TestCase("http://box:8080/v1/chat/completions", "http://box:8080/v1", TestName = "Connect_ChatCompletions_IsRemoved")]
    [TestCase("box:8080/v1/chat/completions/", "http://box:8080/v1", TestName = "Connect_ChatCompletionsWithSlash_IsRemoved")]
    [TestCase("http://box:8080/chat/completions", "http://box:8080/v1", TestName = "Connect_OnlyChatCompletions_IsNoPath")]
    [TestCase("http://chat/completions", "http://chat/completions", TestName = "Connect_HostNamedChat_IsKept")]
    [TestCase("http://box:8080/v1?a=b#c", "http://box:8080/v1", TestName = "Connect_Query_IsRemoved")]
    public async Task Connect_FirstUrl(string typed, string expected)
    {
        var handler = FakeHttpMessageHandler.ReturnsOk(OneModel);

        var result = await Probe(handler).ConnectAsync(typed, null);

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(result.Url, Is.EqualTo(expected));
        Assert.That(result.Models, Is.EqualTo(new[] { "qwen" }));
        Assert.That(Asked(handler), Is.EqualTo(new[] { expected + "/models" }));
    }

    [Test]
    public async Task Connect_NoPath_FallsBackToTheUrlItself()
    {
        var handler = ServerWith(("/models", () => Answer(OneModel)));

        var result = await Probe(handler).ConnectAsync("http://box:8080", null);

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(result.Url, Is.EqualTo("http://box:8080"));
        Assert.That(Asked(handler), Is.EqualTo(new[] { "http://box:8080/v1/models", "http://box:8080/models" }));
    }

    [Test]
    public async Task Connect_WithPath_FallsBackToV1UnderIt()
    {
        var handler = ServerWith(("/api/v1/models", () => Answer(OneModel)));

        var result = await Probe(handler).ConnectAsync("http://box:8080/api", null);

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(result.Url, Is.EqualTo("http://box:8080/api/v1"));
        Assert.That(Asked(handler), Is.EqualTo(new[] { "http://box:8080/api/models", "http://box:8080/api/v1/models" }));
    }

    [Test]
    public async Task Connect_FirstUrlIsAPage_TriesTheSecond()
    {
        var handler = ServerWith(
            ("/v1/models", () => Answer("<html></html>", contentType: "text/html")),
            ("/models", () => Answer(OneModel)));

        var result = await Probe(handler).ConnectAsync("http://box:8080", null);

        Assert.That(result.Url, Is.EqualTo("http://box:8080"));
        Assert.That(result.Success, Is.True, result.Error);
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("http://")]
    [TestCase("my server")]
    [TestCase("box:99999")]
    [TestCase("ftp://box/v1")]
    public async Task Connect_UnusableAddress_SaysSoWithoutAsking(string typed)
    {
        var handler = FakeHttpMessageHandler.ReturnsOk(OneModel);

        var result = await Probe(handler).ConnectAsync(typed, null);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Url, Is.Null);
        Assert.That(result.Error, Does.Contain("isn't a server address"));
        Assert.That(handler.Requests, Is.Empty);
    }

    // API key and models

    [TestCase("sk-abc", "Bearer sk-abc")]
    [TestCase(null, null)]
    [TestCase(" ", null)]
    public async Task Connect_SendsTheApiKey_WhenThereIsOne(string? apiKey, string? header)
    {
        var handler = FakeHttpMessageHandler.ReturnsOk(OneModel);

        await Probe(handler).ConnectAsync("http://box", apiKey);

        Assert.That(handler.Requests.Single().Headers.Authorization?.ToString(), Is.EqualTo(header));
    }

    [TestCase("sk-abc\n")]
    [TestCase("sk–abc")]
    public async Task Connect_ApiKeyThatCantBeSent_SaysSo(string apiKey)
    {
        var handler = FakeHttpMessageHandler.ReturnsOk(OneModel);

        var result = await Probe(handler).ConnectAsync("http://box", apiKey);

        Assert.That(result.Error, Does.Contain("API key can't be sent"));
        Assert.That(handler.Requests, Is.Empty);
    }

    [Test]
    public async Task Connect_SortsModels_AndSkipsEntriesWithoutAName()
    {
        var handler = FakeHttpMessageHandler.ReturnsOk(
            """{"data":[{"id":"bbb"},{"id":"AAA"},{"id":null},{"id":""},{},"text",null]}""");

        var result = await Probe(handler).ConnectAsync("http://box", null);

        Assert.That(result.Models, Is.EqualTo(new[] { "AAA", "bbb" }));
    }

    [Test]
    public async Task Connect_EmptyModelList_IsASuccess()
    {
        var handler = FakeHttpMessageHandler.ReturnsOk("""{"object":"list","data":[]}""");

        var result = await Probe(handler).ConnectAsync("http://box", null);

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(result.Url, Is.EqualTo("http://box/v1"));
        Assert.That(result.Models, Is.Empty);
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
    }

    // Can't reach

    [Test]
    public async Task Connect_RefusedConnection_SaysItCantReachTheServer()
    {
        // Bound but not listening, so connections are refused and nothing else can take the port.
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)socket.LocalEndPoint!).Port;
        using var handler = new SocketsHttpHandler { UseProxy = false };

        var result = await Probe(handler).ConnectAsync($"127.0.0.1:{port}", null);

        var refused = new SocketException((int)SocketError.ConnectionRefused).Message;
        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Does.StartWith($"Can't reach the server at 127.0.0.1:{port}.").And.Contain(refused));
        Assert.That(result.Url, Is.EqualTo($"http://127.0.0.1:{port}/v1"), "can still be saved");
    }

    [Test]
    public async Task Connect_Unreachable_DoesntTryTheSecondUrl_AndGivesTheInnerReason()
    {
        var handler = new FakeHttpMessageHandler((_, _) => throw new HttpRequestException(
            "The SSL connection could not be established, see inner exception.", new IOException("bad certificate")));

        var result = await Probe(handler).ConnectAsync("https://box", null);

        Assert.That(result.Error, Does.StartWith("Can't reach the server at box.").And.Contain("bad certificate"));
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
    }

    [TestCase(false, TestName = "Connect_NoAnswer_TimesOut")]
    [TestCase(true, TestName = "Connect_AnswerThatNeverEnds_TimesOut")]
    public async Task Connect_Timeout(bool headersArrive)
    {
        var handler = new FakeHttpMessageHandler(async (_, ct) =>
        {
            if (!headersArrive) await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new EndlessContent() };
        });
        var probe = new ServerProbe(new ServerClientFactory(new StubFactory(handler))) { Timeout = TimeSpan.FromMilliseconds(50) };

        var result = await probe.ConnectAsync("http://box", null);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Does.StartWith("Can't reach the server at box.").And.Contain("didn't answer within"));
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    public void Timeout_IsTenSeconds() =>
        Assert.That(Probe(FakeHttpMessageHandler.ReturnsOk("")).Timeout, Is.EqualTo(TimeSpan.FromSeconds(10)));

    [Test]
    public void Connect_CancelledByTheCaller_Throws()
    {
        using var cancel = new CancellationTokenSource();
        var handler = new FakeHttpMessageHandler(async (_, ct) =>
        {
            cancel.Cancel();
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return new HttpResponseMessage();
        });

        Assert.That(
            async () => await Probe(handler).ConnectAsync("http://box", null, cancel.Token),
            Throws.InstanceOf<OperationCanceledException>());
    }

    // Wrong API key

    [TestCase(HttpStatusCode.Unauthorized, "401")]
    [TestCase(HttpStatusCode.Forbidden, "403")]
    public async Task Connect_KeyRefused_SaysSo_AndDoesntTryTheSecondUrl(HttpStatusCode status, string code)
    {
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(Answer("Invalid key", status, "text/plain")));

        var result = await Probe(handler).ConnectAsync("http://box:8080", "sk-abc");

        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Does.StartWith("The server at box:8080 wants a different API key.")
            .And.Contain(code).And.Contain("Invalid key"));
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Connect_KeyNeeded_SaysSo()
    {
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(Answer("", HttpStatusCode.Unauthorized)));

        var result = await Probe(handler).ConnectAsync("http://box:8080", null);

        Assert.That(result.Error, Does.StartWith("The server at box:8080 wants an API key."));
    }

    // Not an OpenAI-compatible server

    [Test]
    public async Task Connect_404_SaysItIsntCompatible_AndNamesBothUrls()
    {
        var handler = ServerWith();

        var result = await Probe(handler).ConnectAsync("http://box:8080", null);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Does.StartWith(
            "The server at box:8080 answered, but it doesn't look like an OpenAI-compatible server."));
        Assert.That(result.Error, Does.Contain("http://box:8080/v1/models answered 404 Not Found: not here"));
        Assert.That(result.Error, Does.Contain("http://box:8080/models answered 404 Not Found: not here"));
        Assert.That(result.Url, Is.EqualTo("http://box:8080/v1"));
        Assert.That(handler.Requests, Has.Count.EqualTo(2));
    }

    [TestCase("<!DOCTYPE html><title>Router</title>")]
    [TestCase("")]
    [TestCase("[]")]
    [TestCase("null")]
    [TestCase("""{"models":[]}""")]
    [TestCase("""{"data":{}}""")]
    public async Task Connect_AnswerWithoutADataArray_SaysItIsntCompatible(string body)
    {
        var handler = FakeHttpMessageHandler.ReturnsOk(body, "text/html");

        var result = await Probe(handler).ConnectAsync("http://box:8080", null);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Does.Contain("doesn't look like an OpenAI-compatible server")
            .And.Contain("http://box:8080/v1/models didn't answer with a list of models."));
        Assert.That(handler.Requests, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task Connect_ErrorPage_IsLeftOutOfTheMessage()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(Answer("\n<html>Oops</html>", HttpStatusCode.BadGateway, "text/html")));

        var result = await Probe(handler).ConnectAsync("http://box/v1", null);

        Assert.That(result.Error, Does.Contain("http://box/v1/models answered 502 Bad Gateway.").And.Not.Contain("html"));
    }

    // Context size

    private static Task<int?> ContextSize(HttpMessageHandler handler, string? model = "qwen", string url = "http://box:8080/v1") =>
        Probe(handler).GetContextSizeAsync(new ServerSettings(url, "sk-abc", model));

    [TestCase("""{"default_generation_settings":{"n_ctx":8192,"id":0}}""")]
    [TestCase("""{"n_ctx":8192}""")]
    [TestCase("""{"default_generation_settings":{"n_ctx":null},"n_ctx":8192}""")]
    public async Task ContextSize_ComesFromPropsAtTheRoot(string props)
    {
        var handler = ServerWith(
            ("/props", () => Answer(props)),
            ("/v1/models", () => Answer("""{"data":[{"id":"qwen","max_model_len":1}]}""")));

        Assert.That(await ContextSize(handler), Is.EqualTo(8192));
        Assert.That(Asked(handler), Is.EqualTo(new[] { "http://box:8080/props" }));
        Assert.That(handler.Requests[0].Headers.Authorization?.Parameter, Is.EqualTo("sk-abc"));
    }

    [TestCase("qwen", 32768)]
    [TestCase("unknown", 4096)]
    [TestCase(null, 4096)]
    public async Task ContextSize_FallsBackToMaxModelLen(string? model, int expected)
    {
        var handler = ServerWith(("/v1/models", () => Answer(
            """{"data":[{"id":"adapter","max_model_len":null},{"id":"other","max_model_len":4096},{"id":"qwen","max_model_len":32768}]}""")));

        Assert.That(await ContextSize(handler, model), Is.EqualTo(expected));
    }

    [TestCase("<html></html>")]
    [TestCase("[]")]
    [TestCase("""{"default_generation_settings":{"n_ctx":0}}""")]
    public async Task ContextSize_UselessProps_FallsBackToMaxModelLen(string props)
    {
        var handler = ServerWith(
            ("/props", () => Answer(props)),
            ("/v1/models", () => Answer("""{"data":[{"id":"qwen","max_model_len":32768}]}""")));

        Assert.That(await ContextSize(handler), Is.EqualTo(32768));
    }

    [Test]
    public async Task ContextSize_PropsTimesOut_StillAsksForModels()
    {
        var handler = new FakeHttpMessageHandler(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/props") await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return Answer("""{"data":[{"id":"qwen","max_model_len":32768}]}""");
        });
        var probe = new ServerProbe(new ServerClientFactory(new StubFactory(handler))) { Timeout = TimeSpan.FromMilliseconds(200) };

        Assert.That(await probe.GetContextSizeAsync(new ServerSettings("http://box/v1")), Is.EqualTo(32768));
    }

    [Test]
    public async Task ContextSize_IsUnknown_WhenNothingSaysIt()
    {
        Assert.That(await ContextSize(ServerWith()), Is.Null);
        Assert.That(await ContextSize(FakeHttpMessageHandler.ReturnsOk(OneModel)), Is.Null);
        Assert.That(await ContextSize(new FakeHttpMessageHandler((_, _) => throw new HttpRequestException("off"))), Is.Null);
        Assert.That(await ContextSize(ServerWith(), url: "not a url"), Is.Null);
    }
}
