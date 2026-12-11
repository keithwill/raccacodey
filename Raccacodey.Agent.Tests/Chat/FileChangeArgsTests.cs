using Raccacodey.Agent.Chat;

namespace Raccacodey.Agent.Tests.Chat;

public class FileChangeArgsTests
{
    [Test]
    public void Edit_HasBothTexts() =>
        Assert.That(
            FileChangeArgs.Parse("edit_file", """{"path":"a.cs","old_string":"foo","new_string":"bar"}"""),
            Is.EqualTo(new FileChangeArgs("a.cs", "foo", "bar")));

    [TestCase("true", true)]
    [TestCase("\"true\"", true)]
    [TestCase("false", false)]
    [TestCase("null", false)]
    public void Edit_SaysWhetherItReplacesEveryMatch(string replaceAll, bool expected) =>
        Assert.That(
            FileChangeArgs.Parse(
                "edit_file", $$"""{"path":"a.cs","old_string":"foo","new_string":"bar","replace_all":{{replaceAll}}}"""),
            Is.EqualTo(new FileChangeArgs("a.cs", "foo", "bar", expected)));

    [Test]
    public void Write_DoesNotKnowTheOldText() =>
        Assert.That(
            FileChangeArgs.Parse("write_file", """{"path":"a.cs","content":"hello"}"""),
            Is.EqualTo(new FileChangeArgs("a.cs", null, "hello")));

    [TestCase("read_file", """{"path":"a.cs"}""")]
    [TestCase("delete_file", """{"path":"a.cs"}""")]
    [TestCase("edit_file", """{"path":"a.cs","old_str""")]
    [TestCase("edit_file", """{"path":"a.cs","old_string":"foo"}""")]
    [TestCase("edit_file", """{"path":"a.cs","old_string":"foo","new_string":null}""")]
    [TestCase("write_file", """{"path":"a.cs","content":5}""")]
    [TestCase("write_file", """{"content":"hello"}""")]
    [TestCase("write_file", """["a.cs"]""")]
    [TestCase("write_file", "")]
    public void AnythingElse_IsNull(string toolName, string argumentsJson) =>
        Assert.That(FileChangeArgs.Parse(toolName, argumentsJson), Is.Null);
}
