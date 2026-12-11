using Raccacodey.Agent.Llm;

namespace Raccacodey.Agent.Tools;

/// <summary>The tools a chat can use, by name.</summary>
public sealed class ToolSet
{
    private readonly Dictionary<string, ITool> _byName = new(StringComparer.Ordinal);

    public ToolSet(IEnumerable<ITool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);

        Tools = [.. tools];
        var definitions = new List<ChatTool>();
        foreach (var tool in Tools)
        {
            if (!_byName.TryAdd(tool.Name, tool))
                throw new ArgumentException($"There are two tools named '{tool.Name}'.", nameof(tools));
            definitions.Add(new ChatTool(tool.Name, tool.Description, tool.ParametersSchema));
        }
        Definitions = definitions;
    }

    /// <summary>In the order they were given.</summary>
    public IReadOnlyList<ITool> Tools { get; }

    /// <summary>What to send to the model, in the order the tools were given.</summary>
    public IReadOnlyList<ChatTool> Definitions { get; }

    /// <summary>The tool with this exact name, or null if there is none.</summary>
    public ITool? Get(string name) => _byName.GetValueOrDefault(name);
}
