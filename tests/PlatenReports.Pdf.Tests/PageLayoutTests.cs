using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using PlatenReports.Pdf.Layout;
using Xunit;

namespace PlatenReports.Pdf.Tests;

public class PageLayoutTests
{
    // 100 × 140 page, margin 10: content area 80 × 120.
    private static readonly PageGeometry _small = new(100, 140, 10);

    private static PageLayout Layout(LayoutNode body, LayoutNode? header = null, LayoutNode? footer = null) =>
        new(_small, header, body, footer, NullLogger.Instance, "test");

    [Fact]
    public void Flows_the_body_across_pages_under_the_header_and_above_the_footer()
    {
        var body = T.Text(string.Join('\n', Enumerable.Range(1, 25).Select(i => i.ToString())));

        var pages = Layout(body, header: T.Text("H"), footer: T.Text("F")).Paginate();

        // 120 - 10 header - 10 footer = 100pt of body = 10 lines a page.
        pages.Should().HaveCount(3);
        pages.Select(p => p.BodyHeight).Should().Equal(100, 100, 50);
    }

    [Fact]
    public void Paints_page_counters_with_the_final_total()
    {
        var style = T.Style10;
        var footer = new TextNode(
            [TextRun.Counter(TextRunKind.PageNumber, style), new TextRun("/", style), TextRun.Counter(TextRunKind.TotalPages, style)],
            style, TextAlign.Left, T.Measurer);
        var body = T.Text(string.Join('\n', Enumerable.Range(1, 25).Select(i => i.ToString())));
        var layout = Layout(body, footer: footer);

        var pages = layout.Paginate();
        using var writer = new RecordingWriter();
        PageLayout.Paint(pages, _small, writer);

        writer.Pages.Select(p => string.Concat(p.Texts.Where(t => t.Y > 120).Select(t => t.Text)))
            .Should().Equal("1/3", "2/3", "3/3");
    }

    [Fact]
    public void Footer_sits_at_the_bottom_margin()
    {
        var pages = Layout(T.Text("x"), footer: T.Text("F")).Paginate();
        using var writer = new RecordingWriter();
        PageLayout.Paint(pages, _small, writer);

        writer.Pages.Single().Texts.Single(t => t.Text == "F").Y.Should().Be(140 - 10 - 10 + 8);
    }

    [Fact]
    public void Content_taller_than_a_page_that_cannot_split_is_clipped_not_thrown_and_layout_ends()
    {
        var body = new StackNode([T.Text("before"), new FixedHeightNode(500), T.Text("after")], 0);

        var pages = Layout(body).Paginate();

        pages.Should().HaveCount(2, "the oversized block goes to its own page, clipped, and the rest is dropped with a warning");
    }

    [Fact]
    public void A_header_taller_than_half_the_page_is_clipped_so_the_body_still_progresses()
    {
        var header = T.Text(string.Join('\n', Enumerable.Range(1, 30)));
        var body = T.Text(string.Join('\n', Enumerable.Range(1, 12)));

        var pages = Layout(body, header: header).Paginate();

        pages[0].HeaderHeight.Should().Be(60);
        pages.Should().HaveCount(2);
    }

    [Fact]
    public void An_empty_body_still_produces_one_page()
    {
        Layout(new StackNode([], 6)).Paginate().Should().HaveCount(1);
    }
}
