using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using PlatenReports.Pdf.Drawing;
using PlatenReports.Pdf.Layout;
using Xunit;

namespace PlatenReports.Pdf.Tests;

public class TableNodeTests
{
    private static readonly IReadOnlyList<TableColumn> _twoColumns = [new TableColumn(ConstantWidth: 20), new TableColumn(Weight: 1)];

    private static IReadOnlyList<TableCell> Row(string a, string b) => [new TableCell(T.Text(a)), new TableCell(T.Text(b))];

    private static TableNode Table(int rows, bool header = true, Func<int, IReadOnlyList<TableCell>>? row = null) => new(
        _twoColumns,
        header ? Row("#", "Name") : null,
        Enumerable.Range(1, rows).Select(i => row?.Invoke(i) ?? Row(i.ToString(), $"item {i}")).ToList());

    private static List<string> FirstColumnTexts(LayoutResult result, double width = 100)
    {
        var canvas = new RecordingCanvas();
        T.Paint(result, canvas, width);
        return canvas.Texts.Where(t => t.X < 20).Select(t => t.Text!).ToList();
    }

    [Fact]
    public void Lays_cells_on_shared_column_widths()
    {
        var canvas = new RecordingCanvas();
        T.Paint(Table(2).Layout(100, 1000), canvas, 100);

        canvas.Texts.Where(t => t.X == 20).Select(t => t.Text).Should().Equal("Name", "item 1", "item 2");
    }

    [Fact]
    public void Repeats_the_header_on_every_page_it_spans()
    {
        var first = Table(5).Layout(100, 30);
        first.Status.Should().Be(LayoutStatus.Partial);
        FirstColumnTexts(first).Should().Equal("#", "1", "2");

        var second = first.Remainder!.Layout(100, 30);
        FirstColumnTexts(second).Should().Equal("#", "3", "4");
    }

    [Fact]
    public void Moves_a_row_that_does_not_fit_to_the_next_page_whole()
    {
        var table = Table(3, header: false, row: i => i == 2 ? Row("2", "a\nb\nc") : Row(i.ToString(), "x"));

        var first = table.Layout(100, 30);

        first.Height.Should().Be(10, "row 2 needs 30pt and only 20 is left, so it does not start here");
        FirstColumnTexts(first.Remainder!.Layout(100, 100)).Should().Equal("2", "3");
    }

    [Fact]
    public void Splits_a_row_only_when_it_is_first_on_the_page_and_still_does_not_fit()
    {
        var table = Table(1, row: _ => Row("1", "a\nb\nc\nd"));

        var first = table.Layout(100, 30);

        first.Status.Should().Be(LayoutStatus.Partial);
        first.Height.Should().Be(30);
        var rest = first.Remainder!.Layout(100, 100);
        rest.Height.Should().Be(30, "header again, then the last two lines of the split row");
    }

    [Fact]
    public void Never_strands_a_header_without_a_body_row_beneath_it()
    {
        Table(3).Layout(100, 15).Status.Should().Be(LayoutStatus.Wrap);
    }

    [Fact]
    public void A_spanning_cell_covers_its_columns()
    {
        var table = new TableNode(_twoColumns, null, [[new TableCell(new BackgroundNode(T.Text("Group"), PdfColor.GreyLighten3), ColumnSpan: 2)]]);

        var canvas = new RecordingCanvas();
        T.Paint(table.Layout(100, 100), canvas, 100);

        canvas.Rects.Single().Width.Should().Be(100);
    }

    [Fact]
    public void Cells_paint_at_the_height_of_their_row()
    {
        var bordered = new BorderNode(T.Text("1"), new Edges(0, 0, 0, 1), PdfColor.Black);
        var table = new TableNode(_twoColumns, null, [[new TableCell(bordered), new TableCell(T.Text("a\nb"))]]);

        var canvas = new RecordingCanvas();
        T.Paint(table.Layout(100, 100), canvas, 100);

        canvas.Rects.Single().Y.Should().Be(19.5, "the bottom border sits on the 20pt row's edge, not the 10pt cell's");
    }

    [Fact]
    public void Five_thousand_rows_paginate_with_a_header_on_every_page()
    {
        var geometry = new PageGeometry(595, 842, 24);
        var pages = new PageLayout(geometry, null, Table(5000), null, NullLogger.Instance, "t").Paginate();

        // 794pt content = 79 lines: a header and 78 rows a page.
        pages.Should().HaveCount((int)Math.Ceiling(5000 / 78.0));
        using var writer = new RecordingWriter();
        PageLayout.Paint(pages, geometry, writer);
        writer.Pages.Should().OnlyContain(p => p.Texts.First().Text == "#");
        writer.Pages.Sum(p => p.Texts.Count(t => t.Text!.StartsWith("item", StringComparison.Ordinal))).Should().Be(5000);
    }
}
