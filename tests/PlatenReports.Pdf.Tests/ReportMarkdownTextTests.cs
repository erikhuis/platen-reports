using FluentAssertions;
using Xunit;
using static PlatenReports.Pdf.ReportMarkdownText;

namespace PlatenReports.Pdf.Tests;

/// <summary>
/// Origin issue #2168 — the markdown span model, carried over with the renderer (issue #24). <see cref="ReportMarkdownText.ToSpans"/> is
/// pure (markdown string in, span list out), so these tests assert the AST walk directly without
/// composing an actual PDF; <see cref="PdfReportRendererTests"/> covers end-to-end PDF
/// composition through the renderer.
/// </summary>
public class ReportMarkdownTextTests
{
    [Fact]
    public void Renders_the_issue_screenshot_scenario_with_no_literal_markers()
    {
        // The exact repro from the issue screenshot (WorkOrder.ActivityText on a real seeded work
        // order): raw "**"/"_"/"- " markers must never survive into the rendered spans.
        const string activityText =
            "- Lubricate bearings with: _Calithia EPT 2_\n" +
            "- Spray chain with: **Molykote chain spray**\n" +
            "- Check oil level of gear case\n" +
            "- Check for leaks\n\n" +
            "[2026-07-13 08:54 UTC · 000005 - N. Adams] test";

        var spans = ToSpans(activityText).ToList();

        spans.Should().NotContain(s => s.Text.Contains("**") || s.Text.Contains('_'));
        spans.Should().ContainSingle(s => s.Text == "Calithia EPT 2" && s.Italic && !s.Bold);
        spans.Should().ContainSingle(s => s.Text == "Molykote chain spray" && s.Bold && !s.Italic);
        spans.Where(s => s.Kind == MarkdownSpanKind.Run && s.Text.StartsWith('•')).Should().HaveCount(4);
        // The timestamp/employee prefix stays literal (CommonMark's link-bracket handling may
        // split the leading "[" into its own adjacent Run — those still concatenate onto the
        // same visible line, so assert on the joined trailing paragraph).
        var lastParagraphStart = spans.FindLastIndex(s => s.Kind == MarkdownSpanKind.Break && s.Text == "\n\n") + 1;
        string.Concat(spans.Skip(lastParagraphStart).Select(s => s.Text))
            .Should().Be("[2026-07-13 08:54 UTC · 000005 - N. Adams] test");
    }

    [Fact]
    public void Empty_or_null_content_yields_no_spans()
    {
        ToSpans(null).Should().BeEmpty();
        ToSpans(string.Empty).Should().BeEmpty();
    }

    [Fact]
    public void Bold_and_italic_markers_produce_styled_runs()
    {
        var spans = ToSpans("**bold** and *italic* text");

        spans.Should().ContainSingle(s => s.Text == "bold" && s.Bold && !s.Italic);
        spans.Should().ContainSingle(s => s.Text == "italic" && s.Italic && !s.Bold);
        spans.Should().ContainSingle(s => s.Text == " and " && !s.Bold && !s.Italic);
    }

    [Fact]
    public void Nested_bold_and_italic_combine()
    {
        var spans = ToSpans("***both***");

        spans.Should().ContainSingle(s => s.Text == "both" && s.Bold && s.Italic);
    }

    [Fact]
    public void Underscore_emphasis_is_equivalent_to_asterisk()
    {
        var spans = ToSpans("_italic_ and __bold__");

        spans.Should().ContainSingle(s => s.Text == "italic" && s.Italic && !s.Bold);
        spans.Should().ContainSingle(s => s.Text == "bold" && s.Bold && !s.Italic);
    }

    [Fact]
    public void Unordered_list_items_get_bullet_prefixes_separated_by_single_breaks()
    {
        var spans = ToSpans("- first\n- second\n- third");

        spans.Where(s => s.Kind == MarkdownSpanKind.Run && s.Text.StartsWith('•'))
            .Should().HaveCount(3);
        spans.Where(s => s.Kind == MarkdownSpanKind.Break && s.Text == "\n")
            .Should().HaveCount(2, "list items are separated by a single break, not a paragraph gap");
        spans.Should().Contain(s => s.Text == "first").And.Contain(s => s.Text == "second").And.Contain(s => s.Text == "third");
    }

    [Fact]
    public void Ordered_list_items_are_numbered_in_order()
    {
        var spans = ToSpans("1. alpha\n2. beta\n3. gamma");

        var prefixes = spans.Where(s => s.Kind == MarkdownSpanKind.Run && s.Text.EndsWith(". ")).Select(s => s.Text).ToList();
        prefixes.Should().Equal("1. ", "2. ", "3. ");
    }

    [Fact]
    public void Single_newline_renders_as_a_hard_break_soft_break_parity_with_remark_breaks()
    {
        // #2120 soft-break parity trap: the frontend's remark-breaks renders a lone "\n" as <br>,
        // so legacy plain-text WO/Asset content (single Enter presses) must keep its line breaks.
        // Markdig treats a bare "\n" as a SOFT LineBreakInline (IsHard == false) — the emitter must
        // still surface it as a hard "\n" break, not collapse it into inter-word whitespace.
        var spans = ToSpans("line one\nline two");

        spans.Should().ContainSingle(s => s.Kind == MarkdownSpanKind.Break && s.Text == "\n");
        spans.Should().Contain(s => s.Text == "line one").And.Contain(s => s.Text == "line two");
    }

    [Fact]
    public void Blank_line_between_paragraphs_renders_as_a_paragraph_gap()
    {
        var spans = ToSpans("first paragraph\n\nsecond paragraph");

        spans.Should().ContainSingle(s => s.Kind == MarkdownSpanKind.Break && s.Text == "\n\n");
    }

    [Fact]
    public void Activity_log_entries_render_as_separate_paragraphs()
    {
        // Mirrors AppendActivityLine (#2120): timestamped entries joined by "\n\n" must render as
        // distinct paragraphs, and the literal "[…]" prefix must survive untouched. The leading
        // "[" is CommonMark link-delimiter bracket handling, so it may land in its own adjacent
        // Run span — that still concatenates back to the same visible line in the PDF (spans are
        // emitted consecutively onto one TextDescriptor), so assert on the joined text.
        const string entry1 = "[2026-07-13 08:54 UTC · 000005 - N. Adams] Replaced the belt.";
        const string entry2 = "[2026-07-13 09:10 UTC · 000005 - N. Adams] Tested the motor.";
        var spans = ToSpans($"{entry1}\n\n{entry2}").ToList();

        var breakIndex = spans.FindIndex(s => s.Kind == MarkdownSpanKind.Break && s.Text == "\n\n");
        breakIndex.Should().BeGreaterThan(0, "the two entries must be separated by a paragraph gap");

        string Join(IEnumerable<MarkdownSpan> run) => string.Concat(run.Select(s => s.Text));
        Join(spans.Take(breakIndex)).Should().Be(entry1);
        Join(spans.Skip(breakIndex + 1)).Should().Be(entry2);
    }

    [Fact]
    public void Https_link_renders_as_a_hyperlink_span()
    {
        var spans = ToSpans("See [the manual](https://example.com/manual) for details.");

        var link = spans.Should().ContainSingle(s => s.Kind == MarkdownSpanKind.Hyperlink).Subject;
        link.Text.Should().Be("the manual");
        link.Url.Should().Be("https://example.com/manual");
    }

    [Fact]
    public void Non_https_link_degrades_to_plain_text()
    {
        // Defence in depth: the write-path sanitizer already strips non-https link syntax to bare
        // text, but the emitter must never render one as a clickable hyperlink either way.
        var spans = ToSpans("[bad](javascript:alert(1))");

        spans.Should().NotContain(s => s.Kind == MarkdownSpanKind.Hyperlink);
        spans.Should().Contain(s => s.Text == "bad");
    }

    [Theory]
    [InlineData("# Heading\ntext", "Heading")]
    [InlineData("`code span`", "code span")]
    [InlineData("> quoted text", "quoted text")]
    public void Disallowed_constructs_degrade_to_their_inner_plain_text(string markdown, string expectedText)
    {
        var spans = ToSpans(markdown);

        spans.Should().Contain(s => s.Text == expectedText);
        spans.Should().NotContain(s => s.Kind == MarkdownSpanKind.Hyperlink);
    }

    [Fact]
    public void Fenced_code_block_degrades_to_its_literal_lines()
    {
        var spans = ToSpans("```\nvar x = 1;\nconsole.log(x);\n```");

        spans.Should().ContainSingle(s => s.Text == "var x = 1;\nconsole.log(x);");
    }

    [Fact]
    public void Malformed_markdown_never_throws()
    {
        var pathological = new[]
        {
            "**unclosed bold",
            "[link](unterminated",
            "***", "___",
            "- \n- \n-",
            new string('*', 500) + "x" + new string('*', 500),
            "\uD800", // lone surrogate
        };

        foreach (var input in pathological)
        {
            var act = () => ToSpans(input);
            act.Should().NotThrow($"input {input.Length} chars must degrade, not throw");
        }
    }
}
