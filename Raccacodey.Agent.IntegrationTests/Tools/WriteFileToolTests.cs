using System.Text;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.IntegrationTests.Tools;

public class WriteFileToolTests : WriteToolTests
{
    private readonly WriteFileTool _tool = new();

    [Test]
    public async Task CreatesNewFile()
    {
        var result = await RunAsync(_tool, new { path = "out.txt", content = "hé\n" });

        Assert.That(result, Is.EqualTo(ToolResult.Ok("Created out.txt")));
        Assert.That(ReadBytes("out.txt"), Is.EqualTo("hé\n"u8.ToArray()));
    }

    [Test]
    public async Task OverwritesExisting()
    {
        WriteFile("out.txt", "a longer old text");

        var result = await RunAsync(_tool, new { path = "out.txt", content = "new" });

        Assert.That(result, Is.EqualTo(ToolResult.Ok("Replaced the content of out.txt")));
        Assert.That(ReadText("out.txt"), Is.EqualTo("new"));
    }

    [Test]
    public async Task CreatesParentDirectories()
    {
        var result = await RunAsync(_tool, new { path = "nested/dir/out.txt", content = "x" });

        Assert.That(result, Is.EqualTo(ToolResult.Ok("Created nested/dir/out.txt")));
        Assert.That(ReadText("nested/dir/out.txt"), Is.EqualTo("x"));
    }

    [Test]
    public async Task EmptyFileCanBeWritten()
    {
        Assert.That((await RunAsync(_tool, new { path = "out.txt", content = "" })).Content, Is.EqualTo("Created out.txt"));
        Assert.That(ReadBytes("out.txt"), Is.Empty);
    }

    [Test]
    public async Task MissingContentIsAnError()
    {
        var result = await RunAsync(_tool, new { path = "out.txt" });

        Assert.That(result, Is.EqualTo(ToolResult.Error("Missing required argument 'content'.")));
        Assert.That(File.Exists(FullPath("out.txt")), Is.False);
    }

    [Test]
    public async Task FolderIsAnError()
    {
        WriteFile("sub/a.txt", "x");

        var result = await RunAsync(_tool, new { path = "sub", content = "x" });

        Assert.That(result, Is.EqualTo(ToolResult.Error("This is a folder, not a file: sub")));
    }

    [Test]
    public async Task OutsideTheFoldersIsAnError()
    {
        var result = await RunAsync(_tool, new { path = "../outside.txt", content = "x" });

        Assert.That(result.IsError, Is.True);
        Assert.That(result.Content, Does.Contain("isn't in one of this chat's folders"));
        Assert.That(File.Exists(Path.Combine(OuterFolder, "outside.txt")), Is.False);
    }

    [Test]
    [Platform("Win")]
    public async Task DeviceOrStreamIsAnError()
    {
        WriteFile("a.txt", "old");

        foreach (var path in new[] { "NUL", "a.txt:stream" })
            Assert.That((await RunAsync(_tool, new { path, content = "x" })).IsError, Is.True, path);

        Assert.That(Recorded, Is.Empty);
        Assert.That(ReadText("a.txt"), Is.EqualTo("old"));
    }

    [Test]
    public async Task KeepsByteOrderMark()
    {
        WriteBytes("a.txt", [0xEF, 0xBB, 0xBF, .. "old"u8]);

        await RunAsync(_tool, new { path = "a.txt", content = "new" });

        Assert.That(ReadBytes("a.txt"), Is.EqualTo((byte[])[0xEF, 0xBB, 0xBF, .. "new"u8]));
    }

    // Only a file where every line ends with CRLF makes the new one like that.
    [TestCase("a\r\nb\r\n", "x\r\ny\r\nz")]
    [TestCase("a\r\nb\n", "x\ny\r\nz")]
    [TestCase("a\nb\n", "x\ny\r\nz")]
    [TestCase("a", "x\ny\r\nz")]
    public async Task KeepsCrlf(string old, string expected)
    {
        WriteFile("a.txt", old);

        await RunAsync(_tool, new { path = "a.txt", content = "x\ny\r\nz" });

        Assert.That(ReadText("a.txt"), Is.EqualTo(expected));
    }

    [Test]
    public async Task Latin1FileIsReplacedWithUtf8()
    {
        var old = Encoding.Latin1.GetBytes("café");
        WriteBytes("a.txt", old);

        var result = await RunAsync(_tool, new { path = "a.txt", content = "thé" });

        Assert.That(result.IsError, Is.False, result.Content);
        Assert.That(ReadBytes("a.txt"), Is.EqualTo(Encoding.UTF8.GetBytes("thé")));
        Assert.That(File.ReadAllBytes(Path.Combine(OuterFolder, "data", "backups", Recorded[^1]!.Copy!)), Is.EqualTo(old));
    }

    [TestCase("one\ntwo\n")]
    [TestCase("one\r\ntwo\r\n")]
    [TestCase("﻿one\ntwo\n")]
    public async Task SameContentChangesNothing(string old)
    {
        var path = WriteFile("a.txt", old);
        var time = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, time);

        var result = await RunAsync(_tool, new { path = "a.txt", content = "one\ntwo\n" });

        Assert.That(result, Is.EqualTo(ToolResult.Ok("a.txt already has this content, so nothing was changed.")));
        Assert.That(File.GetLastWriteTimeUtc(path), Is.EqualTo(time));
        Assert.That(Recorded, Is.Empty);
    }

    [Test]
    public async Task StopDuringTheWrite_DoesNotInterruptIt()
    {
        WriteFile("a.txt", "old");
        using var stop = new CancellationTokenSource();
        OnRecord = _ => stop.Cancel();

        var result = await RunAsync(_tool, new { path = "a.txt", content = "new" }, stop.Token);

        Assert.That(result.IsError, Is.False, result.Content);
        Assert.That(ReadText("a.txt"), Is.EqualTo("new"));
        Assert.That(Recorded[^1]!.IsFinished, Is.True);
    }

    [Test]
    public void StopBeforeTheWrite_Throws()
    {
        WriteFile("a.txt", "old");

        Assert.That(
            async () => await RunAsync(_tool, new { path = "a.txt", content = "new" }, new CancellationToken(canceled: true)),
            Throws.InstanceOf<OperationCanceledException>());
        Assert.That(ReadText("a.txt"), Is.EqualTo("old"));
    }
}
