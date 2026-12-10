using System.Net;
using Markdig;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Raccacodey.Agent.Chat;

/// <summary>
/// Turns a reply into HTML that is safe to show. Nothing in it loads by itself, so text in a file
/// can't trick the model into sending data out through an address, and only web and mail links can be
/// clicked.
/// </summary>
public static class MarkdownRenderer
{
    // Not UseAdvancedExtensions as in yamca. It lets a reply set any attribute, such as onclick, and
    // embeds videos.
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseEmphasisExtras(Markdig.Extensions.EmphasisExtras.EmphasisExtraOptions.Strikethrough)
        .UseTaskLists()
        .UseAutoLinks()
        .DisableHtml()
        .Build();

    // The same as Markdig's own limit. Recursing without one would end the app.
    private const int MaxDepth = 128;

    /// <summary>Returns the HTML of each block, such as a paragraph or a table, so that only the blocks
    /// that have changed need to be replaced on the screen while a reply arrives.</summary>
    public static IReadOnlyList<string> ToHtmlBlocks(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        try
        {
            var document = Markdown.Parse(markdown, Pipeline);
            foreach (var block in document.Descendants<LeafBlock>().ToList())
            {
                if (block.Inline is not null) CleanLinks(block.Inline, insideLink: false, depth: 0);
            }

            using var writer = new StringWriter();
            var renderer = new HtmlRenderer(writer);
            Pipeline.Setup(renderer);

            var blocks = new List<string>();
            foreach (var block in document)
            {
                renderer.Render(block);
                if (writer.GetStringBuilder().Length > 0) blocks.Add(writer.ToString());
                writer.GetStringBuilder().Clear();
            }
            return blocks;
        }
        catch (ArgumentException)
        {
            // The text is nested too deeply, for Markdig or for CleanLinks.
            return [$"<pre>{WebUtility.HtmlEncode(markdown)}</pre>"];
        }
    }

    /// <summary>Makes links of the images, and plain text of the links that can't be clicked.</summary>
    private static void CleanLinks(ContainerInline container, bool insideLink, int depth)
    {
        if (depth > MaxDepth) throw new ArgumentException("The links are nested too deeply.");

        for (var inline = container.FirstChild; inline is not null;)
        {
            var next = inline.NextSibling;
            switch (inline)
            {
                case LinkInline link:
                    CleanLink(link, insideLink, depth);
                    break;
                case AutolinkInline link when insideLink || !(link.IsEmail || IsAllowed(link.Url)):
                    link.ReplaceBy(new LiteralInline(link.Url));
                    break;
                case ContainerInline child:
                    CleanLinks(child, insideLink, depth + 1);
                    break;
            }
            inline = next;
        }
    }

    private static void CleanLink(LinkInline link, bool insideLink, int depth)
    {
        var url = link.GetDynamicUrl?.Invoke() ?? link.Url ?? "";
        // HTML has no links inside links, so for an image in a link, the link around it is the one to keep.
        var isLink = !insideLink && IsAllowed(url);

        // An image often has no text, and would disappear.
        if (link.FirstChild is null)
            link.AppendChild(new LiteralInline(url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? "image" : url));
        CleanLinks(link, insideLink || isLink, depth + 1);

        if (isLink)
        {
            link.IsImage = false;
            return;
        }

        while (link.FirstChild is { } child)
        {
            child.Remove();
            link.InsertBefore(child);
        }
        link.Remove();
    }

    private static bool IsAllowed(string url) =>
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);
}
