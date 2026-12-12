using System.Text;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace PlatenReports.Pdf;

/// <summary>
/// Origin issue #2168 — parses markdown-lite (the same subset the frontend editor produces) and emits
/// text spans, so bound report fields show bold/italic/lists/breaks/https-links instead
/// of raw <c>**</c>/<c>_</c>/<c>- </c> markers. Renders <b>only</b> the subset
/// <c>MarkdownView.tsx</c> allows on the frontend (paragraphs, bold, italic, ordered/unordered
/// lists, hard line breaks, https links); everything else (headings, code, blockquotes, images,
/// tables, raw HTML) degrades to its inner plain text — the same net effect as the frontend's
/// <c>rehype-sanitize</c> allow-list dropping disallowed tags.
///
/// <see cref="ToSpans"/> is pure (markdown string → span list); the renderer turns the spans into
/// text runs. Carried over from the origin codebase's QuestPDF renderer with only the emitter
/// replaced (issue #24); the https-only link rule is unchanged.
/// </summary>
internal static class ReportMarkdownText
{
    private static readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder().Build();

    public enum MarkdownSpanKind
    {
        /// <summary>A styled text run (Bold/Italic apply).</summary>
        Run,

        /// <summary>A literal line break — "\n" for a single break, "\n\n" for a paragraph/block gap.</summary>
        Break,

        /// <summary>An https hyperlink; Text is the link's visible text, Url its target.</summary>
        Hyperlink,
    }

    public sealed record MarkdownSpan(MarkdownSpanKind Kind, string Text, bool Bold = false, bool Italic = false, string? Url = null);

    /// <summary>
    /// Parses <paramref name="content"/> as markdown-lite and returns the ordered span sequence to
    /// emit. Pure and side-effect free — Markdig's CommonMark parser does not throw on malformed
    /// input, but callers should still treat this defensively (degrade-never-throw contract).
    /// </summary>
    public static IReadOnlyList<MarkdownSpan> ToSpans(string? content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return [];
        }

        var document = Markdown.Parse(content, _pipeline);
        var spans = new List<MarkdownSpan>();
        RenderBlockSequence(document, spans, bold: false, italic: false);
        return spans;
    }

    private static void RenderBlockSequence(ContainerBlock container, List<MarkdownSpan> spans, bool bold, bool italic)
    {
        var first = true;
        foreach (var block in container)
        {
            if (!first)
            {
                spans.Add(new MarkdownSpan(MarkdownSpanKind.Break, "\n\n"));
            }

            RenderBlock(block, spans, bold, italic);
            first = false;
        }
    }

    private static void RenderBlock(Block block, List<MarkdownSpan> spans, bool bold, bool italic)
    {
        switch (block)
        {
            case ListBlock list:
                RenderList(list, spans, bold, italic);
                break;

            // Paragraphs and headings both just render their inline content — headings have no
            // special styling in the app's markdown-lite subset, per the degrade rule.
            case ParagraphBlock or HeadingBlock:
                RenderInline(((LeafBlock)block).Inline, spans, bold, italic);
                break;

            case CodeBlock codeBlock: // also matches FencedCodeBlock (subclass)
                {
                    var literal = codeBlock.Lines.ToString();
                    if (literal.Length > 0)
                    {
                        spans.Add(new MarkdownSpan(MarkdownSpanKind.Run, literal, bold, italic));
                    }

                    break;
                }

            case ThematicBreakBlock or HtmlBlock:
                break; // no visual representation in the app's subset

            case ContainerBlock nested: // e.g. QuoteBlock — degrade: render its children in place
                RenderBlockSequence(nested, spans, bold, italic);
                break;

            case LeafBlock { Inline: { } inline }:
                RenderInline(inline, spans, bold, italic);
                break;
        }
    }

    private static void RenderList(ListBlock list, List<MarkdownSpan> spans, bool bold, bool italic)
    {
        var index = int.TryParse(list.OrderedStart, out var start) ? start : 1;

        var first = true;
        foreach (var item in list)
        {
            if (!first)
            {
                spans.Add(new MarkdownSpan(MarkdownSpanKind.Break, "\n"));
            }

            var prefix = list.IsOrdered ? $"{index}. " : "•  ";
            spans.Add(new MarkdownSpan(MarkdownSpanKind.Run, prefix, bold, italic));

            if (item is ListItemBlock itemBlock)
            {
                RenderBlockSequence(itemBlock, spans, bold, italic);
            }

            index++;
            first = false;
        }
    }

    private static void RenderInline(ContainerInline? inline, List<MarkdownSpan> spans, bool bold, bool italic)
    {
        if (inline is null)
        {
            return;
        }

        for (var node = inline.FirstChild; node is not null; node = node.NextSibling)
        {
            RenderInlineNode(node, spans, bold, italic);
        }
    }

    private static void RenderInlineNode(Inline node, List<MarkdownSpan> spans, bool bold, bool italic)
    {
        switch (node)
        {
            case LiteralInline literal:
                {
                    var text = literal.Content.ToString();
                    if (text.Length > 0)
                    {
                        spans.Add(new MarkdownSpan(MarkdownSpanKind.Run, text, bold, italic));
                    }

                    break;
                }

            case LineBreakInline:
                // Soft-break parity with the frontend's remark-breaks (#2120): a Markdig SOFT break
                // (IsHard == false) must still render as a hard line break, or legacy single-\n
                // content collapses onto one visual line.
                spans.Add(new MarkdownSpan(MarkdownSpanKind.Break, "\n"));
                break;

            case EmphasisInline emphasis:
                RenderInline(emphasis, spans, bold || emphasis.DelimiterCount >= 2, italic || emphasis.DelimiterCount == 1);
                break;

            case LinkInline { IsImage: true } image:
                {
                    // Images degrade to their alt text — no image rendering in the app's subset.
                    var alt = ExtractPlainText(image);
                    if (alt.Length > 0)
                    {
                        spans.Add(new MarkdownSpan(MarkdownSpanKind.Run, alt, bold, italic));
                    }

                    break;
                }

            case LinkInline link:
                if (link.Url is { } url && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    var text = ExtractPlainText(link);
                    if (text.Length > 0)
                    {
                        spans.Add(new MarkdownSpan(MarkdownSpanKind.Hyperlink, text, bold, italic, url));
                    }
                }
                else
                {
                    // Non-https (the write-path sanitizer already strips these — render
                    // defensively anyway): unwrap to plain text, same as any other container.
                    RenderInline(link, spans, bold, italic);
                }

                break;

            case CodeInline code:
                if (code.Content.Length > 0)
                {
                    spans.Add(new MarkdownSpan(MarkdownSpanKind.Run, code.Content, bold, italic));
                }

                break;

            case HtmlInline:
                break; // raw HTML is stripped on write (MarkdownSanitizer); ignore defensively

            case ContainerInline container:
                RenderInline(container, spans, bold, italic);
                break;
        }
    }

    private static string ExtractPlainText(ContainerInline container)
    {
        var text = new StringBuilder();
        for (var node = container.FirstChild; node is not null; node = node.NextSibling)
        {
            switch (node)
            {
                case LiteralInline literal:
                    text.Append(literal.Content.ToString());
                    break;
                case CodeInline code:
                    text.Append(code.Content);
                    break;
                case ContainerInline nested:
                    text.Append(ExtractPlainText(nested));
                    break;
            }
        }

        return text.ToString();
    }
}
