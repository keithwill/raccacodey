using System.Text.Json;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Tests.Chat;

/// <summary>Records its calls, and does whatever <see cref="Responder"/> says.</summary>
internal sealed class StubTool(string name) : ITool
{
    public string Name => name;
    public string Description => $"stub tool {name}";
    public string ParametersSchema => """{ "type": "object", "properties": {} }""";

    public Func<CancellationToken, Task<ToolResult>> Responder { get; set; } =
        _ => Task.FromResult(ToolResult.Ok($"{name} ok"));

    public List<(JsonElement Arguments, ToolContext Context)> Invocations { get; } = [];

    public Task<ToolResult> ExecuteAsync(
        JsonElement arguments, ToolContext context, CancellationToken cancellationToken)
    {
        Invocations.Add((arguments, context));
        return Responder(cancellationToken);
    }
}
