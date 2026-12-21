using System.Net;
using System.Text;
using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Tests.Llm;

/// <summary>With a scripted server. <c>ServerProbeConnectionTests</c> has a real connection and real time limits.</summary>
[TestFixture]
public class ServerProbeTests
{
    private const string OneModel = """{"object":"list","data":[{"id":"qwen","object":"model"}]}""";

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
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
    public async Task Connect_Unreachable_DoesntTryTheSecondUrl_AndGivesTheInnerReason()
    {
        var handler = new FakeHttpMessageHandler((_, _) => throw new HttpRequestException(
            "The SSL connection could not be established, see inner exception.", new IOException("bad certificate")));

        var result = await Probe(handler).ConnectAsync("https://box", null);

        Assert.That(result.Error, Does.StartWith("Can't reach the server at box.").And.Contain("bad certificate"));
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
            await Task.Delay(Timeout.Infinite, ct);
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
    public async Task ContextSize_IsUnknown_WhenNothingSaysIt()
    {
        Assert.That(await ContextSize(ServerWith()), Is.Null);
        Assert.That(await ContextSize(FakeHttpMessageHandler.ReturnsOk(OneModel)), Is.Null);
        Assert.That(await ContextSize(new FakeHttpMessageHandler((_, _) => throw new HttpRequestException("off"))), Is.Null);
        Assert.That(await ContextSize(ServerWith(), url: "not a url"), Is.Null);
    }

    // Vision

    private static Task<bool?> Vision(HttpMessageHandler handler) =>
        Probe(handler).GetVisionAsync(new ServerSettings("http://box:8080/v1", "sk-abc", "qwen"));

    // As llama.cpp's get_res_props writes it.
    [TestCase("""{"default_generation_settings":{"n_ctx":8192},"modalities":{"vision":true,"video":false,"audio":false}}""", true)]
    [TestCase("""{"default_generation_settings":{"n_ctx":8192},"modalities":{"vision":false,"video":false,"audio":true}}""", false)]
    public async Task Vision_ComesFromPropsAtTheRoot(string props, bool expected)
    {
        var handler = ServerWith(("/props", () => Answer(props)));

        Assert.That(await Vision(handler), Is.EqualTo(expected));
        Assert.That(Asked(handler), Is.EqualTo(new[] { "http://box:8080/props" }));
        Assert.That(handler.Requests[0].Headers.Authorization?.Parameter, Is.EqualTo("sk-abc"));
    }

    [TestCase("""{"default_generation_settings":{"n_ctx":8192}}""")]
    [TestCase("""{"modalities":{}}""")]
    [TestCase("""{"modalities":{"vision":null}}""")]
    [TestCase("""{"modalities":{"vision":"true"}}""")]
    [TestCase("""{"modalities":true}""")]
    [TestCase("""{"vision":true}""")]
    [TestCase("[]")]
    [TestCase("<html></html>")]
    public async Task Vision_IsUnknown_WhenPropsDoesntSay(string props)
    {
        Assert.That(await Vision(ServerWith(("/props", () => Answer(props)))), Is.Null);
    }

    [Test]
    public async Task Vision_IsUnknown_WithoutProps()
    {
        Assert.That(await Vision(ServerWith()), Is.Null);
        Assert.That(await Vision(new FakeHttpMessageHandler((_, _) => throw new HttpRequestException("off"))), Is.Null);
    }

    // Reasoning levels

    private static Task<ReasoningLevels?> Levels(HttpMessageHandler handler, string? model = "qwen") =>
        Probe(handler).GetReasoningLevelsAsync(new ServerSettings("http://box:8080/v1", "sk-abc", model));

    /// <summary>Checks the levels, written with spaces between them, and the rest of the answer.</summary>
    private static void AssertLevels(ReasoningLevels? actual, string levels, string? defaultLevel = null, bool isSwitch = false)
    {
        Assert.That(actual, Is.Not.Null);
        Assert.That(string.Join(' ', actual!.Levels), Is.EqualTo(levels));
        Assert.That(actual.Default, Is.EqualTo(defaultLevel));
        Assert.That(actual.IsSwitch, Is.EqualTo(isSwitch));
    }

    // As llama.cpp's get_res_props writes it.
    [TestCase("""{"supports_tools":true,"supports_reasoning_effort":true,"reasoning_effort_levels":["low","medium","high"],"reasoning_effort_rejected":[]}""", "none low medium high")]
    [TestCase("""{"supports_reasoning_effort":true,"reasoning_effort_levels":["none","low","max"]}""", "none low max")]
    [TestCase("""{"supports_tools":true,"supports_reasoning_effort":false,"reasoning_effort_levels":[]}""", "none")]
    public async Task Levels_LlamaCpp(string caps, string expected)
    {
        var handler = ServerWith(("/props", () => Answer(
            $$"""{"default_generation_settings":{"n_ctx":8192},"chat_template_caps":{{caps}},"modalities":{"vision":false} }""")));

        AssertLevels(await Levels(handler), expected);
        Assert.That(Asked(handler), Is.EqualTo(new[] { "http://box:8080/props?model=qwen&autoload=false" }));
        Assert.That(handler.Requests[0].Headers.Authorization?.Parameter, Is.EqualTo("sk-abc"));
    }

    [TestCase("""{"chat_template_caps":{"supports_reasoning_effort":true,"reasoning_effort_levels":[]}}""", TestName = "Levels_LlamaCpp_FailedTest_IsUnknown")]
    [TestCase("""{"chat_template_caps":{"supports_reasoning_effort":true}}""", TestName = "Levels_LlamaCpp_BeforeTheList_IsUnknown")]
    [TestCase("""{"chat_template_caps":{}}""", TestName = "Levels_LlamaCpp_NoCaps_IsUnknown")]
    [TestCase("""{"chat_template_caps":{"reasoning_effort_levels":"high"}}""", TestName = "Levels_LlamaCpp_NotAList_IsUnknown")]
    [TestCase("""{"chat_template_caps":{"reasoning_effort_levels":[1,null]}}""", TestName = "Levels_LlamaCpp_NoNames_IsUnknown")]
    public async Task Levels_LlamaCpp_Unknown(string props)
    {
        Assert.That(await Levels(ServerWith(("/props", () => Answer(props)))), Is.Null);
    }

    private const string TakesEffort = "\"supported_parameters\":[\"max_tokens\",\"reasoning\",\"reasoning_effort\",\"tools\"]";
    private const string TakesNoEffort = "\"supported_parameters\":[\"max_tokens\",\"tools\"]";

    private static FakeHttpMessageHandler OpenRouter(string fields) => ServerWith(("/v1/models", () => Answer(
        $$"""{"data":[{"id":"other","supported_parameters":[]},{"id":"qwen","context_length":131072,{{fields}} }]}""")));

    [TestCase("""{"mandatory":false,"default_enabled":true,"supported_efforts":["max","high","low","none"],"default_effort":"high"}""",
        "none low high max", "high", TestName = "Levels_OpenRouter_AreSorted")]
    [TestCase("""{"mandatory":false,"default_enabled":false,"supported_efforts":["high","none"],"default_effort":"high"}""",
        "none high", "none", TestName = "Levels_OpenRouter_OffByDefault")]
    [TestCase("""{"mandatory":false,"supported_efforts":null,"default_effort":"medium"}""",
        "none minimal low medium high xhigh max", "medium", TestName = "Levels_OpenRouter_Null_IsAll")]
    [TestCase("""{"mandatory":true,"supported_efforts":null,"default_effort":null}""",
        "minimal low medium high xhigh max", null, TestName = "Levels_OpenRouter_NullAndMandatory_IsAllButOff")]
    [TestCase("""{"mandatory":true}""", "", null, TestName = "Levels_OpenRouter_Missing_IsNone")]
    [TestCase("""{"mandatory":true,"supported_efforts":[]}""", "", null, TestName = "Levels_OpenRouter_Empty_IsNone")]
    public async Task Levels_OpenRouter(string reasoning, string expected, string? defaultLevel)
    {
        var handler = OpenRouter($"{TakesEffort},\"reasoning\":{reasoning}");

        AssertLevels(await Levels(handler), expected, defaultLevel);
        Assert.That(handler.Requests, Has.Count.EqualTo(2), "it stops at the first that says something");
    }

    [TestCase(TakesNoEffort)]
    [TestCase(TakesNoEffort + ",\"reasoning\":{\"mandatory\":false,\"supported_efforts\":null}")]
    public async Task Levels_OpenRouter_WithoutTheParameter_AreNone(string fields)
    {
        AssertLevels(await Levels(OpenRouter(fields)), "");
    }

    [TestCase(TakesEffort, TestName = "Levels_OpenRoutersRouter_IsUnknown")]
    [TestCase("\"max_model_len\":32768", TestName = "Levels_VLlm_IsUnknown")]
    [TestCase("\"reasoning\":{}", TestName = "Levels_ReasoningFromAnotherServer_IsUnknown")]
    [TestCase(TakesEffort + ",\"reasoning\":{\"supported_efforts\":\"high\"}", TestName = "Levels_OpenRouter_NotAList_IsUnknown")]
    public async Task Levels_Models_Unknown(string fields)
    {
        Assert.That(await Levels(OpenRouter(fields)), Is.Null);
    }

    [TestCase("""{"values":[false,"low","medium","high"],"default":"medium"}""", "none low medium high", "medium", false)]
    [TestCase("""{"values":[true,false],"default":true}""", "none medium", "medium", true)]
    [TestCase("""{"values":[true,false],"default":false}""", "none medium", "none", true)]
    public async Task Levels_Ollama(string thinking, string expected, string? defaultLevel, bool isSwitch)
    {
        var handler = ServerWith(("/api/show", () => Answer(
            $$"""{"details":{"family":"qwen3"},"capabilities":["completion","thinking"],"thinking":{{thinking}} }""")));

        AssertLevels(await Levels(handler, "qwen3:8b"), expected, defaultLevel, isSwitch);
        Assert.That(handler.Requests[^1].Method, Is.EqualTo(HttpMethod.Post));
        Assert.That(handler.Requests[^1].Content!.Headers.ContentType!.MediaType, Is.EqualTo("application/json"));
        Assert.That(handler.RequestBodies[^1], Is.EqualTo("""{"model":"qwen3:8b"}"""));
    }

    [TestCase("""{"capabilities":["completion"]}""")]
    [TestCase("""{"thinking":null}""")]
    [TestCase("""{"thinking":true}""")]
    [TestCase("""{"thinking":{"values":null,"default":true}}""")]
    public async Task Levels_Ollama_Unknown(string body)
    {
        Assert.That(await Levels(ServerWith(("/api/show", () => Answer(body)))), Is.Null);
    }

    private const string LmStudioModels = """
        {"models":[
          {"type":"llm","key":"openai/gpt-oss-20b","loaded_instances":[{"id":"my-gpt","config":{"context_length":4096}}],
           "capabilities":{"vision":false,"trained_for_tool_use":true,"reasoning":{"allowed_options":["low","medium","high"],"default":"low"}}},
          {"type":"llm","key":"google/gemma-4-26b-a4b","loaded_instances":[],
           "capabilities":{"vision":true,"trained_for_tool_use":true,"reasoning":{"allowed_options":["off","on"],"default":"on"}}},
          {"type":"llm","key":"deepseek-r1","loaded_instances":[],
           "capabilities":{"vision":false,"trained_for_tool_use":true,"reasoning":{"allowed_options":["on"],"default":"on"}}},
          {"type":"llm","key":"llama-3","loaded_instances":[],"capabilities":{"vision":false,"trained_for_tool_use":true}},
          {"type":"embedding","key":"nomic","loaded_instances":[]}]}
        """;

    [TestCase("openai/gpt-oss-20b", "low medium high", "low", false)]
    [TestCase("my-gpt", "low medium high", "low", false)]
    [TestCase("google/gemma-4-26b-a4b", "none medium", "medium", true)]
    [TestCase("deepseek-r1", "", "medium", true)]
    [TestCase("llama-3", "", null, false)]
    public async Task Levels_LmStudio(string model, string expected, string? defaultLevel, bool isSwitch)
    {
        var handler = ServerWith(("/api/v1/models", () => Answer(LmStudioModels)));

        AssertLevels(await Levels(handler, model), expected, defaultLevel, isSwitch);
    }

    [TestCase("nomic")]
    [TestCase("not-there")]
    public async Task Levels_LmStudio_Unknown(string model)
    {
        Assert.That(await Levels(ServerWith(("/api/v1/models", () => Answer(LmStudioModels))), model), Is.Null);
    }

    [Test]
    public async Task Levels_AsksInOrder_WithTheModelEscaped()
    {
        var handler = ServerWith();

        Assert.That(await Levels(handler, "org/a b&c:Q4"), Is.Null);
        Assert.That(handler.Requests.Select(r => $"{r.Method} {r.RequestUri!.AbsoluteUri}"), Is.EqualTo(new[]
        {
            "GET http://box:8080/props?model=org%2Fa%20b%26c%3AQ4&autoload=false",
            "GET http://box:8080/v1/models",
            "POST http://box:8080/api/show",
            "GET http://box:8080/api/v1/models",
        }));
    }

    [TestCase(null)]
    [TestCase(" ")]
    public async Task Levels_WithoutAModel_OnlyAsksWhatNeedsNone(string? model)
    {
        var handler = ServerWith();

        Assert.That(await Levels(handler, model), Is.Null);
        Assert.That(Asked(handler), Is.EqualTo(new[] { "http://box:8080/props", "http://box:8080/v1/models" }));
    }

    [Test]
    public async Task Levels_WithoutAModel_AreThoseOfTheOnlyOne()
    {
        const string model = """{"id":"a","reasoning":{"supported_efforts":["high","low"]}}""";

        AssertLevels(await Levels(ServerWith(("/v1/models", () => Answer($$"""{"data":[{{model}}]}"""))), null), "low high");
        Assert.That(await Levels(ServerWith(("/v1/models", () => Answer($$"""{"data":[{{model}},{{model}}]}"""))), null), Is.Null);
    }

    [TestCase("<html></html>")]
    [TestCase("[]")]
    [TestCase("null")]
    [TestCase("""{"chat_template_caps":7,"data":[1,null],"thinking":"high","models":[[],{"key":"qwen","capabilities":[]}]}""")]
    [TestCase("""{"data":{},"thinking":{"values":{}},"models":{}}""")]
    public async Task Levels_AreUnknown_WhenTheAnswersAreNonsense(string body)
    {
        var handler = FakeHttpMessageHandler.ReturnsOk(body);

        Assert.That(await Levels(handler), Is.Null);
        Assert.That(handler.Requests, Has.Count.EqualTo(4));
    }

    [Test]
    public async Task Levels_AreUnknown_WhenTheServerIsOff()
    {
        Assert.That(await Levels(new FakeHttpMessageHandler((_, _) => throw new HttpRequestException("off"))), Is.Null);
    }

    [Test]
    public void Levels_Cancelled_Throws()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var handler = new FakeHttpMessageHandler((_, ct) => Task.FromCanceled<HttpResponseMessage>(ct));

        Assert.That(
            () => Probe(handler).GetReasoningLevelsAsync(new ServerSettings("http://box/v1"), cancelled.Token),
            Throws.InstanceOf<OperationCanceledException>());
    }
}
