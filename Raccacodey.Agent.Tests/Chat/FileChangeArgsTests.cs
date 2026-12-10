using Raccacodey.Agent.Chat;

namespace Raccacodey.Agent.Tests.Chat;

public class FileChangeArgsTests
{
    [Test]
    public void Edit_HasBothTexts() =>
        Assert.That(
            FileChangeArgs.Parse("edit_file", """{"path":"a.cs","old_string":"foo","new_string":"bar"}"""),
            Is.EqualTo(new FileChangeArgs("a.cs", "foo", "bar")));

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
