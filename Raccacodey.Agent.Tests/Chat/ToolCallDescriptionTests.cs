using Raccacodey.Agent.Chat;

namespace Raccacodey.Agent.Tests.Chat;

public class ToolCallDescriptionTests
{
    [TestCase("read_file", "Read")]
    [TestCase("grep", "Search")]
    [TestCase("subagent_result", "Pass on the result")]
    [TestCase("some_mcp_tool", "some_mcp_tool")]
    public void Title_NamesTheTool(string toolName, string expected) =>
        Assert.That(ToolCallDescription.Of(toolName, "{}").Title, Is.EqualTo(expected));

    [TestCase("read_file", """{"path":"a.cs"}""", "a.cs")]
    [TestCase("find_files", """{"pattern":"*.cs"}""", "*.cs")]
    [TestCase("grep", """{"pattern":"foo","path":"src"}""", "foo in src")]
    [TestCase("get_process_output", """{"name":"server"}""", "server")]
    [TestCase("grep", """{"pattern":"a\nb","path":5}""", "a b")]
    [TestCase("list_directory", """{"recursive":true}""", "")]
    public void Summary_SaysWhatTheCallIsAbout(string toolName, string argumentsJson, string expected) =>
        Assert.That(ToolCallDescription.Of(toolName, argumentsJson).Summary, Is.EqualTo(expected));

    [Test]
    public void RunCommand_HasTheCommandAndItsDirectory() =>
        Assert.That(
            ToolCallDescription.Of("run_command", """{"command":"dotnet\r\nbuild","working_directory":"src"}"""),
            Is.EqualTo(new ToolCallDescription(
                "Run", "dotnet build", "{\n  \"command\": \"dotnet\\r\\nbuild\",\n  \"working_directory\": \"src\"\n}".ReplaceLineEndings(),
                Command: "dotnet\r\nbuild", Directory: "src")));

    [Test]
    public void StartProcess_PutsTheNameBeforeTheCommand()
    {
        var description = ToolCallDescription.Of("start_process", """{"command":"npm run dev","name":"web"}""");

        Assert.Multiple(() =>
        {
            Assert.That(description.Summary, Is.EqualTo("web: npm run dev"));
            Assert.That(description.Process, Is.EqualTo("web"));
            Assert.That(description.Directory, Is.Null);
        });
    }

    [Test]
    public void Command_WithoutOne_StillCountsAsOne()
    {
        var description = ToolCallDescription.Of("run_command", """{"working_directory":"src"}""");

        Assert.Multiple(() =>
        {
            Assert.That(description.Command, Is.Null);
            Assert.That(description.Summary, Is.Empty);
            Assert.That(description.Directory, Is.EqualTo("src"));
        });
    }

    [Test]
    public void Command_ShowsHiddenCharactersInTheSummaryNameAndDirectory_ButNotInTheCommand()
    {
        var description = ToolCallDescription.Of(
            "start_process", """{"command":"a‮b","name":"n‮m","working_directory":"d‮e"}""");

        Assert.Multiple(() =>
        {
            Assert.That(description.Command, Is.EqualTo("a‮b"));
            Assert.That(description.Summary, Is.EqualTo("nU+202Em: aU+202Eb"));
            Assert.That(description.Process, Is.EqualTo("nU+202Em"));
            Assert.That(description.Directory, Is.EqualTo("dU+202Ee"));
        });
    }

    [Test]
    public void Arguments_AreIndentedAndKeepTheirLettersAndQuotes() =>
        Assert.That(
            ToolCallDescription.Of("read_file", """{"path":"café \"x\".txt"}""").Arguments,
            Is.EqualTo("{\n  \"path\": \"café \\\"x\\\".txt\"\n}".ReplaceLineEndings()));

    [Test]
    public void Arguments_ThatAreNotJson_AreShownAsWritten() =>
        Assert.That(
            ToolCallDescription.Of("read_file", """{"path":"a.c"""),
            Is.EqualTo(new ToolCallDescription("Read", "", """{"path":"a.c""")));

    [Test]
    public void Arguments_ThatAreNotAnObject_HaveNoSummaryOrCommand() =>
        Assert.That(
            ToolCallDescription.Of("run_command", """["dir"]"""),
            Is.EqualTo(new ToolCallDescription("Run", "", "[\n  \"dir\"\n]".ReplaceLineEndings())));

    [Test]
    public void Change_IsThatOfAWriteOrEdit()
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                ToolCallDescription.Of("write_file", """{"path":"a.cs","content":"hi"}""").Change,
                Is.EqualTo(new FileChangeArgs("a.cs", null, "hi")));
            Assert.That(ToolCallDescription.Of("read_file", """{"path":"a.cs"}""").Change, Is.Null);
        });
    }
}
