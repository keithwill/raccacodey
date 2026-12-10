using System.Text.Json;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Tests.Tools;

public class ToolArgumentsTests
{
    [TestCase("200", 200)]
    [TestCase("\"200\"", 200)]
    [TestCase("\" 200 \"", 200)]
    [TestCase("200.0", 200)]
    [TestCase("null", 50)]
    [TestCase("-3", 1)]
    [TestCase("99999999999", 1000)]
    [TestCase("\"99999999999\"", 1000)]
    public void NumbersCanBeQuotedAndAreKeptInRange(string json, int expected)
    {
        Assert.That(ToolArguments.TryGetInt(Parse(json), "n", 50, 1, 1000, out var value, out var error), Is.True, error);
        Assert.That(value, Is.EqualTo(expected));
    }

    [TestCase("1.5")]
    [TestCase("\"many\"")]
    [TestCase("\"\"")]
    [TestCase("\"Infinity\"")]
    [TestCase("true")]
    [TestCase("[1]")]
    public void OtherValuesAreNotNumbers(string json)
    {
        Assert.That(ToolArguments.TryGetInt(Parse(json), "n", 50, 1, 1000, out _, out var error), Is.False);
        Assert.That(error, Is.EqualTo("Argument 'n' must be a whole number."));
    }

    [TestCase("false", false)]
    [TestCase("\"false\"", false)]
    [TestCase("\"False\"", false)]
    [TestCase("\"true\"", true)]
    [TestCase("null", true)]
    public void BooleansCanBeQuoted(string json, bool expected)
    {
        Assert.That(ToolArguments.TryGetBool(Parse(json), "n", true, out var value, out var error), Is.True, error);
        Assert.That(value, Is.EqualTo(expected));
    }

    [TestCase("\"yes\"")]
    [TestCase("1")]
    public void OtherValuesAreNotBooleans(string json)
    {
        Assert.That(ToolArguments.TryGetBool(Parse(json), "n", true, out _, out var error), Is.False);
        Assert.That(error, Is.EqualTo("Argument 'n' must be true or false."));
    }

    [Test]
    public void StringsOfTheWrongTypeAreErrors()
    {
        Assert.That(ToolArguments.TryGetString(Parse("5"), "n", out _, out var error), Is.False);
        Assert.That(error, Is.EqualTo("Argument 'n' must be a string."));
        Assert.That(ToolArguments.TryGetString(Parse("5"), "n", "default", out _, out error), Is.False);
        Assert.That(error, Is.EqualTo("Argument 'n' must be a string."));
        Assert.That(ToolArguments.TryGetString(Parse("null"), "n", out _, out error), Is.False);
        Assert.That(error, Is.EqualTo("Missing required argument 'n'."));
    }

    [Test]
    public void MissingOptionalArgumentsHaveTheirDefaults()
    {
        var empty = JsonSerializer.SerializeToElement(new { });

        Assert.That(ToolArguments.TryGetInt(empty, "n", 50, 1, 1000, out var number, out _), Is.True);
        Assert.That(ToolArguments.TryGetBool(empty, "n", true, out var boolean, out _), Is.True);
        Assert.That(ToolArguments.TryGetString(empty, "n", "default", out var missing, out _), Is.True);
        Assert.That(ToolArguments.TryGetString(Parse("\" \""), "n", "default", out var blank, out _), Is.True);
        Assert.That((number, boolean, missing, blank), Is.EqualTo((50, true, "default", "default")));
    }

    [Test]
    public void ArgumentsThatAreNotAnObjectAreAnError()
    {
        var array = JsonSerializer.SerializeToElement(new[] { 1 });

        Assert.That(ToolArguments.TryGetString(array, "n", out _, out var error), Is.False);
        Assert.That(error, Is.EqualTo("Arguments must be a JSON object."));
    }

    private static JsonElement Parse(string value)
    {
        using var document = JsonDocument.Parse($$"""{ "n": {{value}} }""");
        return document.RootElement.Clone();
    }
}
