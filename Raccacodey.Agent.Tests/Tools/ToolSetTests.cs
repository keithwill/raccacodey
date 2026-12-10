using System.Text.Json;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Tests.Tools;

public class ToolSetTests
{
    private static readonly ITool[] All =
    [
        new ReadFileTool(), new ListDirectoryTool(), new FindFilesTool(), new GrepTool(),
        new WriteFileTool(), new EditFileTool(), new DeleteFileTool(),
    ];

    [Test]
    public void FindsToolsByName()
    {
        var tools = new ToolSet(All);

        Assert.Multiple(() =>
        {
            Assert.That(tools.Get("grep"), Is.SameAs(All[3]));
            Assert.That(tools.Get("run_command"), Is.Null);
            Assert.That(tools.Definitions.Select(tool => tool.Name),
                Is.EqualTo(new[]
                {
                    "read_file", "list_directory", "find_files", "grep", "write_file", "edit_file", "delete_file",
                }));
        });
    }

    [Test]
    public void RefusesDuplicates()
    {
        Assert.That(() => new ToolSet([new GrepTool(), new GrepTool()]),
            Throws.ArgumentException.With.Message.Contains("'grep'"));
    }

    [Test]
    public void DefinitionsAreValidAndMentionNothingThatDoesNotExist()
    {
        foreach (var tool in new ToolSet(All).Definitions)
        {
            using var schema = JsonDocument.Parse(tool.ParametersJsonSchema);
            Assert.That(schema.RootElement.GetProperty("type").GetString(), Is.EqualTo("object"));

            foreach (var word in new[] { "workspace", "lookup_tool", "call_tool" })
                Assert.That(tool.Description + tool.ParametersJsonSchema, Does.Not.Contain(word), tool.Name);
        }
    }
}
