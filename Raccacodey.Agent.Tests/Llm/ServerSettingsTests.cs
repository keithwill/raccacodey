using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Tests.Llm;

public class ServerSettingsTests
{
    [TestCase(null, null)]
    [TestCase(-7, 1_000)]
    [TestCase(0, 1_000)]
    [TestCase(999, 1_000)]
    [TestCase(1_000, 1_000)]
    [TestCase(32_768, 32_768)]
    [TestCase(10_000_000, 10_000_000)]
    [TestCase(10_000_001, 10_000_000)]
    public void ContextSize_StaysInItsRange(int? saved, int? expected) =>
        Assert.That(new ServerSettings("http://box/v1", ContextSize: saved).GetContextSize(), Is.EqualTo(expected));

    [Test]
    public void OnlyTheEnteredSizeAndTheReasoningEffortMakeNoDifferenceToTheServer()
    {
        var server = new ServerSettings("http://box/v1", "secret", "qwen", 8192, "high");

        Assert.Multiple(() =>
        {
            Assert.That(server.IsSameServer(server with { ContextSize = null }), Is.True);
            Assert.That(server.IsSameServer(server with { ReasoningEffort = "low" }), Is.True);
            Assert.That(server.IsSameServer(server with { ReasoningEffort = null }), Is.True);
            Assert.That(server.IsSameServer(server with { Url = "http://other/v1" }), Is.False);
            Assert.That(server.IsSameServer(server with { ApiKey = null }), Is.False);
            Assert.That(server.IsSameServer(server with { Model = "llama" }), Is.False);
            Assert.That(server.IsSameServer(null), Is.False);
        });
    }
}
