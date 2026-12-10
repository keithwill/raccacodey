using Raccacodey.Agent.Chat;

namespace Raccacodey.Agent.Tests.Chat;

public class MarkdownRendererTests
{
    [TestCase("[web](https://example.com/a?b=1&c=2)", "<a href=\"https://example.com/a?b=1&amp;c=2\">web</a>")]
    [TestCase("[web](HTTP://example.com)", "<a href=\"HTTP://example.com\">web</a>")]
    [TestCase("[mail](mailto:a@example.com)", "<a href=\"mailto:a@example.com\">mail</a>")]
    [TestCase("<https://example.com>", "<a href=\"https://example.com\">https://example.com</a>")]
    [TestCase("<a@example.com>", "<a href=\"mailto:a@example.com\">a@example.com</a>")]
    [TestCase("https://example.com", "<a href=\"https://example.com\">https://example.com</a>")]
    [TestCase("[web][1]\n\n[1]: https://example.com", "<a href=\"https://example.com\">web</a>")]
    public void WebAndMailLinks_AreKept(string markdown, string expected) =>
        Assert.That(Render(markdown), Is.EqualTo($"<p>{expected}</p>"));

    [TestCase("[file](file:///C:/Windows/win.ini)", "file")]
    [TestCase("[file](C:\\Windows\\win.ini)", "file")]
    [TestCase("[file](src/Program.cs)", "file")]
    [TestCase("[file](//server/share)", "file")]
    [TestCase("[top](#top)", "top")]
    [TestCase("[script](javascript:alert(1))", "script")]
    [TestCase("[script](&#106;avascript:alert(1))", "script")]
    [TestCase("[app](app://localhost/)", "app")]
    [TestCase("[file][1]\n\n[1]: file:///C:/a.txt", "file")]
    [TestCase("[a **bold** file](file:///C:/a.txt)", "a <strong>bold</strong> file")]
    [TestCase("<file:///C:/a.txt>", "file:///C:/a.txt")]
    [TestCase("ftp://example.com", "ftp://example.com")]
    public void OtherLinks_BecomePlainText(string markdown, string expected) =>
        Assert.That(Render(markdown), Is.EqualTo($"<p>{expected}</p>"));

    [TestCase("![cat](https://example.com/cat.png)", "<a href=\"https://example.com/cat.png\">cat</a>")]
    [TestCase("![](https://example.com/cat.png)", "<a href=\"https://example.com/cat.png\">https://example.com/cat.png</a>")]
    [TestCase("![cat][1]\n\n[1]: https://example.com/cat.png", "<a href=\"https://example.com/cat.png\">cat</a>")]
    [TestCase("![video](https://www.youtube.com/watch?v=abc)", "<a href=\"https://www.youtube.com/watch?v=abc\">video</a>")]
    [TestCase("![cat](cat.png)", "cat")]
    [TestCase("![](cat.png)", "cat.png")]
    [TestCase("![](data:image/png;base64,AAAA)", "image")]
    public void Images_BecomeLinks(string markdown, string expected) =>
        Assert.That(Render(markdown), Is.EqualTo($"<p>{expected}</p>"));

    [TestCase("[![badge](https://a.example/b.png)](https://b.example)", "<a href=\"https://b.example\">badge</a>")]
    [TestCase("[![badge](https://a.example/b.png)](docs/a.md)", "<a href=\"https://a.example/b.png\">badge</a>")]
    [TestCase("![a [link](https://b.example)](https://a.example/b.png)", "<a href=\"https://a.example/b.png\">a link</a>")]
    public void ImageInLink_LeavesOneLink(string markdown, string expected) =>
        Assert.That(Render(markdown), Is.EqualTo($"<p>{expected}</p>"));

    [Test]
    public void LinksInsideOtherBlocks_AreCleanedToo()
    {
        var html = Render("""
            # ![a](https://example.com/a.png)

            > - [b](file:///b)

            | c |
            |---|
            | ![d](https://example.com/d.png) [e](file:///e) |
            """);

        Assert.That(html, Does.Not.Contain("<img"));
        Assert.That(html, Does.Not.Contain("file:"));
        Assert.That(html, Does.Contain("<h1><a href=\"https://example.com/a.png\">a</a></h1>"));
        Assert.That(html, Does.Contain("<a href=\"https://example.com/d.png\">d</a> e"));
    }

    [TestCase("<b>x</b> <script>alert(1)</script>")]
    [TestCase("<script>alert(1)</script>")]
    [TestCase("<div>\n<img src=\"https://example.com/a.png\">\n</div>")]
    [TestCase("a <!-- b --> c")]
    [TestCase("```\n<b>x</b>\n```")]
    [TestCase("`<b>x</b>`")]
    public void RawHtml_ShowsAsText(string markdown)
    {
        var html = Render(markdown);

        Assert.That(html, Does.Not.Match("<(b|script|div|img|!--)"));
        Assert.That(html, Does.Contain("&lt;"));
    }

    [Test]
    public void Attributes_CannotBeSet()
    {
        var html = Render("# Title {#app onclick=\"alert(1)\"}\n\n[a](https://example.com){style=\"color:red\"}");

        Assert.That(html, Does.StartWith("<h1>Title {"));
        Assert.That(html, Does.Contain("<a href=\"https://example.com\">a</a>{"));
    }

    [Test]
    public void CommonMarkdown_IsRendered()
    {
        var html = Render("~~old~~\n\n- [x] done\n\n| a |\n|---|\n| b |\n\n```csharp\nvar x = 1;\n```");

        Assert.That(html, Does.Contain("<del>old</del>"));
        Assert.That(html, Does.Contain("type=\"checkbox\""));
        Assert.That(html, Does.Contain("<td>b</td>"));
        Assert.That(html, Does.Contain("<pre><code class=\"language-csharp\">var x = 1;"));
    }

    [Test]
    public void EachBlock_IsSeparate_AndStaysTheSameWhenTextIsAdded()
    {
        const string start = "# Title\n\nFirst\n\n- a\n- b\n\n";

        var before = MarkdownRenderer.ToHtmlBlocks(start + "Las");
        var after = MarkdownRenderer.ToHtmlBlocks(start + "Last one\n\nMore");

        Assert.That(before, Has.Count.EqualTo(4));
        Assert.That(after, Has.Count.EqualTo(5));
        Assert.That(after.Take(3), Is.EqualTo(before.Take(3)));
    }

    [Test]
    public void EmptyText_HasNoBlocks() => Assert.That(MarkdownRenderer.ToHtmlBlocks(""), Is.Empty);

    [TestCase("> ")]
    [TestCase("[")]
    [TestCase("![")]
    [TestCase("*a ")]
    [TestCase("- ")]
    public void DeepNesting_DoesNotThrow(string piece)
    {
        var markdown = string.Concat(Enumerable.Repeat(piece, 5000)) + "<b>x</b>"
            + string.Concat(Enumerable.Repeat("](https://example.com)", 5000));

        Assert.That(Render(markdown), Does.Contain("&lt;b").And.Not.Contain("<b>"));
    }

    private static string Render(string markdown) =>
        string.Concat(MarkdownRenderer.ToHtmlBlocks(markdown)).Trim().ReplaceLineEndings("\n");
}
