using System.Net;
using System.Net.Sockets;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Tests.Llm;

namespace Raccacodey.Agent.IntegrationTests.Llm;

/// <summary>What <c>ServerProbeTests</c> leaves out: a real connection, and waiting for real time limits.</summary>
public class ServerProbeConnectionTests
{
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

    private static ServerProbe Probe(HttpMessageHandler handler, TimeSpan? timeout = null) =>
        new(new ServerClientFactory(new StubFactory(handler))) { Timeout = timeout ?? TimeSpan.FromSeconds(10) };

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

    [TestCase(false, TestName = "Connect_NoAnswer_TimesOut")]
    [TestCase(true, TestName = "Connect_AnswerThatNeverEnds_TimesOut")]
    public async Task Connect_Timeout(bool headersArrive)
    {
        var handler = new FakeHttpMessageHandler(async (_, ct) =>
        {
            if (!headersArrive) await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new EndlessContent() };
        });
        var probe = Probe(handler, TimeSpan.FromMilliseconds(50));

        var result = await probe.ConnectAsync("http://box", null);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Does.StartWith("Can't reach the server at box.").And.Contain("didn't answer within"));
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ContextSize_PropsTimesOut_StillAsksForModels()
    {
        var handler = new FakeHttpMessageHandler(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/props") await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":[{"id":"qwen","max_model_len":32768}]}"""),
            };
        });
        var probe = Probe(handler, TimeSpan.FromMilliseconds(200));

        Assert.That(await probe.GetContextSizeAsync(new ServerSettings("http://box/v1")), Is.EqualTo(32768));
    }
}
