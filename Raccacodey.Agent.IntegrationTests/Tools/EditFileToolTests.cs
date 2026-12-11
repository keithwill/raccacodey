using System.Text;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.IntegrationTests.Tools;

public class EditFileToolTests : WriteToolTests
{
    private readonly EditFileTool _tool = new();

    [Test]
    public async Task ReplacesUniqueMatch()
    {
        WriteFile("a.txt", "hello world");

        var result = await EditAsync("world", "there");

        Assert.That(result, Is.EqualTo(ToolResult.Ok("Edited a.txt (1 replacement)")));
        Assert.That(ReadText("a.txt"), Is.EqualTo("hello there"));
    }

    [Test]
    public async Task OldStringNotFound_ReturnsError()
    {
        WriteFile("a.txt", "hello world");

        var result = await EditAsync("     1\thello", "x");

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.Contain("Read the file again").And.Contain("line numbers"));
        Assert.That(ReadText("a.txt"), Is.EqualTo("hello world"));
    }

    [Test]
    public async Task MultipleMatchesWithoutReplaceAll_ReturnsError()
    {
        WriteFile("a.txt", "foo foo foo");

        var result = await EditAsync("foo", "bar");

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.Contain("found 3 times"));
        Assert.That(ReadText("a.txt"), Is.EqualTo("foo foo foo"));
    }

    [Test]
    public async Task MultipleMatchesWithReplaceAll_ReplacesAll()
    {
        WriteFile("a.txt", "foo foo foo");

        var result = await EditAsync("foo", "bar", replaceAll: true);

        Assert.That(result, Is.EqualTo(ToolResult.Ok("Edited a.txt (3 replacements)")));
        Assert.That(ReadText("a.txt"), Is.EqualTo("bar bar bar"));
    }

    [Test]
    public async Task EmptyNewString_DeletesMatchedText()
    {
        WriteFile("a.txt", "keep [drop] keep");

        var result = await EditAsync(" [drop]", "");

        Assert.That(result.IsError, Is.False, result.Content);
        Assert.That(ReadText("a.txt"), Is.EqualTo("keep keep"));
    }

    [Test]
    public async Task FileDoesNotExist_ReturnsError()
    {
        Assert.That(await EditAsync("a", "b"), Is.EqualTo(ToolResult.Error("File not found: a.txt")));
    }

    [Test]
    public async Task EmptyOldString_ReturnsError()
    {
        WriteFile("a.txt", "hello");

        Assert.That(await EditAsync("", "x"), Is.EqualTo(ToolResult.Error("old_string must not be empty.")));
    }

    // The line endings of both are changed to the file's.
    [TestCase("hello", "hello", "hello")]
    [TestCase("a\r\nb\r\n", "a\nb", "a\r\nb")]
    public async Task IdenticalOldAndNew_ReturnsError(string content, string oldString, string newString)
    {
        WriteFile("a.txt", content);

        var result = await EditAsync(oldString, newString);

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.Contain("nothing to change"));
        Assert.That(Recorded, Is.Empty);
    }

    [Test]
    public async Task MissingRequiredArgument_ReturnsError()
    {
        WriteFile("a.txt", "hello");

        var result = await RunAsync(_tool, new { path = "a.txt", old_string = "hello" });

        Assert.That(result, Is.EqualTo(ToolResult.Error("Missing required argument 'new_string'.")));
    }

    [Test]
    public async Task FolderIsAnError()
    {
        var result = await RunAsync(_tool, new { path = ".", old_string = "a", new_string = "b" });

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.StartWith("This is a folder"));
    }

    [Test]
    public async Task WhatCanBeCheckedIsCheckedBeforeThePath()
    {
        // A path outside the chat's folders asks the user, who shouldn't be asked for nothing.
        WriteFile("../outside.txt", "hello");

        async Task<string> Edit(string path, string oldString) =>
            (await RunAsync(_tool, new { path, old_string = oldString, new_string = "x" })).Content;

        Assert.That(await Edit("../missing.txt", "hello"), Does.StartWith("File not found"));
        Assert.That(await Edit("../outside.txt", "bye"), Does.Contain("was not found"));
        Assert.That(Asked, Is.Empty);
        Assert.That(await Edit("../outside.txt", "hello"), Does.Contain("isn't in one of this chat's folders"));
        Assert.That(Asked, Has.Count.EqualTo(1));
        Assert.That(File.ReadAllText(Path.Combine(OuterFolder, "outside.txt")), Is.EqualTo("hello"));
    }

    [Test]
    public async Task KeepsByteOrderMark()
    {
        WriteBytes("a.txt", [0xEF, 0xBB, 0xBF, .. "old text"u8]);

        await EditAsync("old", "new");

        Assert.That(ReadBytes("a.txt"), Is.EqualTo((byte[])[0xEF, 0xBB, 0xBF, .. "new text"u8]));
    }

    [TestCase("one\r\ntwo\r\nthree\r\n", "one\ntwo", "1\n2", "1\r\n2\r\nthree\r\n")]
    [TestCase("one\r\ntwo\r\nthree\r\n", "one\r\ntwo", "1\n2", "1\r\n2\r\nthree\r\n")]
    [TestCase("one\r\ntwo\r\nthree\r\n", "two", "2\n2.5", "one\r\n2\r\n2.5\r\nthree\r\n")]
    [TestCase("one\ntwo\nthree\n", "two", "2\r\n2.5", "one\n2\n2.5\nthree\n")]
    // Here "\ntwo" is also there as it was given, inside a CRLF. Its CR mustn't stay behind.
    [TestCase("one\r\ntwo\r\nthree\r\n", "\ntwo", "\n2", "one\r\n2\r\nthree\r\n")]
    [TestCase("one\r\ntwo\r\nthree\r\n", "two\n", "", "one\r\nthree\r\n")]
    [TestCase("one", "one", "1\n2", "1\n2")]
    public async Task KeepsLineEndings(string content, string oldString, string newString, string expected)
    {
        WriteFile("a.txt", content);

        var result = await EditAsync(oldString, newString);

        Assert.That(result, Is.EqualTo(ToolResult.Ok("Edited a.txt (1 replacement)")));
        Assert.That(ReadText("a.txt"), Is.EqualTo(expected));
    }

    [TestCase("c\nd", "a\r\nb\r\n1\r\n2\ne\r\n")]
    [TestCase("a\nb", "1\r\n2\r\nc\nd\ne\r\n")]
    public async Task MixedLineEndings_FindsTextOfBothParts(string oldString, string expected)
    {
        WriteFile("a.txt", "a\r\nb\r\nc\nd\ne\r\n");

        var result = await EditAsync(oldString, "1\n2");

        Assert.That(result.IsError, Is.False, result.Content);
        Assert.That(ReadText("a.txt"), Is.EqualTo(expected));
    }

    [Test]
    public async Task MixedLineEndings_TextInBothPartsIsFoundTwice()
    {
        // read_file shows the two the same way, so the model couldn't tell which one was changed.
        WriteFile("a.txt", "a\r\nb\r\nx\r\na\nb\n");

        Assert.That((await EditAsync("a\nb", "c")).Content, Does.Contain("found 2 times"));
        Assert.That(ReadText("a.txt"), Is.EqualTo("a\r\nb\r\nx\r\na\nb\n"));

        Assert.That((await EditAsync("a\nb", "c", replaceAll: true)).Content, Does.Contain("2 replacements"));
        Assert.That(ReadText("a.txt"), Is.EqualTo("c\r\nx\r\nc\n"));
    }

    [Test]
    public async Task FileThatIsNotUtf8StaysUntouched()
    {
        byte[][] contents =
        [
            Encoding.Latin1.GetBytes("café old"),
            [.. "old"u8, 0, 1, 2],
            [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("old")],
        ];
        foreach (var content in contents)
        {
            WriteBytes("a.txt", content);

            var result = await EditAsync("old", "new");

            Assert.That(result.IsError, Is.True);
            Assert.That(result.Content, Does.StartWith("Cannot edit 'a.txt'"));
            Assert.That(ReadBytes("a.txt"), Is.EqualTo(content));
        }
        Assert.That(Recorded, Is.Empty);
    }

    [Test]
    public async Task StopDuringTheWrite_DoesNotInterruptIt()
    {
        WriteFile("a.txt", "old text");
        using var stop = new CancellationTokenSource();
        OnRecord = _ => stop.Cancel();

        var result = await RunAsync(_tool, new { path = "a.txt", old_string = "old", new_string = "new" }, stop.Token);

        Assert.That(result.IsError, Is.False, result.Content);
        Assert.That(ReadText("a.txt"), Is.EqualTo("new text"));
        Assert.That(Recorded[^1]!.IsFinished, Is.True);
    }

    [Test]
    public async Task FileThatChangedWhileItWaited_IsReadAgain()
    {
        var path = WriteFile("a.txt", "old text");
        // Holds the lock, as another chat does while it changes a file.
        using (var held = (await Files.OpenAsync(FullPath("b.txt"), default)).Target!)
        {
            var editing = EditAsync("old", "new");
            await Task.Delay(50);
            Assert.That(editing.IsCompleted, Is.False);
            File.WriteAllText(path, "some old words");
            held.Dispose();

            Assert.That((await editing).IsError, Is.False);
        }

        Assert.That(ReadText("a.txt"), Is.EqualTo("some new words"));
    }

    private Task<ToolResult> EditAsync(string oldString, string newString, bool replaceAll = false) =>
        RunAsync(_tool, new { path = "a.txt", old_string = oldString, new_string = newString, replace_all = replaceAll });
}
