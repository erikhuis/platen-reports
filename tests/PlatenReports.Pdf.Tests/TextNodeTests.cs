using FluentAssertions;
using PlatenReports.Pdf.Drawing;
using PlatenReports.Pdf.Layout;
using Xunit;

namespace PlatenReports.Pdf.Tests;

public class TextNodeTests
{
    // Fake metrics: 10pt text is 5pt per character and 10pt per line.

    [Fact]
    public void Wraps_at_spaces_and_drops_the_space_at_the_break()
    {
        var lines = T.Text("aaaa bbbb cccc").LinesFor(50);

        lines.Select(l => string.Concat(l.Segments.Select(s => s.Text))).Should().Equal("aaaa bbbb", "cccc");
    }

    [Fact]
    public void A_word_wider_than_the_column_breaks_between_characters()
    {
        var lines = T.Text("abcdefghij").LinesFor(20);

        lines.Select(l => string.Concat(l.Segments.Select(s => s.Text))).Should().Equal("abcd", "efgh", "ij");
    }

    [Fact]
    public void A_hard_break_pair_leaves_a_blank_line_of_full_height()
    {
        var node = T.Text("a\n\nb");

        var result = node.Layout(100, 1000);

        result.Status.Should().Be(LayoutStatus.Full);
        result.Height.Should().Be(30);
    }

    [Fact]
    public void Empty_text_takes_no_space()
    {
        T.Text(string.Empty).Layout(100, 1000).Should().BeSameAs(LayoutResult.Empty);
    }

    [Fact]
    public void Splits_between_lines_and_continues_with_the_rest()
    {
        var node = T.Text("aaaa bbbb cccc dddd");

        var first = node.Layout(20, 25);

        first.Status.Should().Be(LayoutStatus.Partial);
        first.Height.Should().Be(20);
        var second = first.Remainder!.Layout(20, 100);
        second.Status.Should().Be(LayoutStatus.Full);
        second.Height.Should().Be(20);

        var canvas = new RecordingCanvas();
        T.Paint(second, canvas, 20);
        canvas.Texts.Select(t => t.Text).Should().Equal("cccc", "dddd");
    }

    [Fact]
    public void Wraps_when_not_even_one_line_fits()
    {
        T.Text("a").Layout(100, 9).Status.Should().Be(LayoutStatus.Wrap);
    }

    [Theory]
    [InlineData("Left", 0)]
    [InlineData("Center", 40)]
    [InlineData("Right", 80)]
    public void Aligns_each_line_within_the_column(string alignName, double expectedX)
    {
        var align = Enum.Parse<TextAlign>(alignName);
        var canvas = new RecordingCanvas();
        T.Paint(T.Text("abcd", align).Layout(100, 100), canvas, 100);

        canvas.Texts.Single().X.Should().Be(expectedX);
        canvas.Texts.Single().Y.Should().Be(8, "the baseline sits one ascent below the top");
    }

    [Fact]
    public void Page_counters_resolve_in_the_paint_pass_and_align_on_their_real_width()
    {
        var style = T.Style10;
        var node = new TextNode(
            [new TextRun("Page ", style), TextRun.Counter(TextRunKind.PageNumber, style), new TextRun(" / ", style), TextRun.Counter(TextRunKind.TotalPages, style)],
            style, TextAlign.Right, T.Measurer);

        var canvas = new RecordingCanvas();
        T.Paint(node.Layout(200, 100), canvas, 200, page: 7, total: 123);

        canvas.Texts.Select(t => t.Text).Should().Equal("Page ", "7", " / ", "123");
        // "Page 7 / 123" is 12 characters = 60pt, flush right in 200.
        canvas.Texts.First().X.Should().Be(140);
    }

    [Fact]
    public void Hyperlinks_add_a_link_over_their_text()
    {
        var node = new TextNode(
            [new TextRun("see ", T.Style10), new TextRun("docs", T.Style10, Url: "https://example.org")],
            T.Style10, TextAlign.Left, T.Measurer);

        var canvas = new RecordingCanvas();
        T.Paint(node.Layout(200, 100), canvas, 200);

        var link = canvas.Ops.Single(o => o.Kind == "link");
        link.Text.Should().Be("https://example.org");
        link.X.Should().Be(20);
        link.Width.Should().Be(20);
    }

    [Fact]
    public void Runs_of_one_style_on_a_line_are_drawn_as_one_operation()
    {
        var canvas = new RecordingCanvas();
        T.Paint(T.Text("one two three").Layout(500, 100), canvas, 500);

        canvas.Texts.Should().ContainSingle().Which.Text.Should().Be("one two three");
    }

    [Fact]
    public void A_line_is_as_tall_as_its_largest_run()
    {
        var node = new TextNode(
            [new TextRun("small ", TextStyle.Default(10)), new TextRun("BIG", TextStyle.Default(20))],
            TextStyle.Default(10), TextAlign.Left, T.Measurer);

        node.Layout(500, 100).Height.Should().Be(20);
    }

    [Fact]
    public void Urls_break_after_a_slash_and_words_after_a_hyphen()
    {
        T.Text("see https://example.com/manual").LinesFor(130)
            .Select(l => string.Concat(l.Segments.Select(s => s.Text)))
            .Should().Equal("see https://example.com/", "manual");

        T.Text("a follow-up").LinesFor(50)
            .Select(l => string.Concat(l.Segments.Select(s => s.Text)))
            .Should().Equal("a follow-", "up");
    }

    [Fact]
    public void Leading_or_trailing_hyphens_and_double_slashes_are_not_break_points()
    {
        T.Text("-5 a//b").LinesFor(1000).Single().Segments.Single().Text.Should().Be("-5 a//b");
        T.Text("x-").LinesFor(5).Select(l => string.Concat(l.Segments.Select(s => s.Text))).Should().Equal("x", "-");
    }
}
