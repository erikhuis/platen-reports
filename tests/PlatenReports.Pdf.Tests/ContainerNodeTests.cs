using FluentAssertions;
using PlatenReports.Pdf.Drawing;
using PlatenReports.Pdf.Layout;
using Xunit;

namespace PlatenReports.Pdf.Tests;

public class ContainerNodeTests
{
    [Fact]
    public void Stack_places_children_with_spacing_between_them()
    {
        var stack = new StackNode([T.Text("a"), T.Text("b"), T.Text("c")], spacing: 5);

        var result = stack.Layout(100, 1000);

        result.Height.Should().Be(40);
        var canvas = new RecordingCanvas();
        T.Paint(result, canvas, 100);
        canvas.Texts.Select(t => t.Y).Should().Equal(8, 23, 38);
    }

    [Fact]
    public void Stack_gives_no_gap_to_a_child_with_no_height()
    {
        var stack = new StackNode([T.Text("a"), EmptyNode.Instance, T.Text("b")], spacing: 5);

        stack.Layout(100, 1000).Height.Should().Be(25);
    }

    [Fact]
    public void Stack_breaks_between_children_and_resumes_with_the_one_that_did_not_fit()
    {
        var stack = new StackNode([T.Text("a"), T.Text("b"), T.Text("c")], spacing: 5);

        var first = stack.Layout(100, 30);
        first.Status.Should().Be(LayoutStatus.Partial);
        first.Height.Should().Be(25);

        var canvas = new RecordingCanvas();
        T.Paint(first.Remainder!.Layout(100, 100), canvas, 100);
        canvas.Texts.Select(t => t.Text).Should().Equal("c");
    }

    [Fact]
    public void Stack_splits_inside_a_child_that_can_split()
    {
        var stack = new StackNode([T.Text("a"), T.Text("b\nc\nd")], spacing: 0);

        var first = stack.Layout(100, 30);

        first.Height.Should().Be(30);
        first.Remainder!.Layout(100, 100).Height.Should().Be(10);
    }

    [Fact]
    public void Stack_wraps_when_its_first_child_does_not_fit()
    {
        new StackNode([T.Text("a")], 0).Layout(100, 5).Status.Should().Be(LayoutStatus.Wrap);
    }

    [Fact]
    public void Row_divides_width_after_constant_items_and_spacing_by_weight()
    {
        RowNode.ResolveWidths(
            [new RowItem(EmptyNode.Instance, ConstantWidth: 40), new RowItem(EmptyNode.Instance, Weight: 1), new RowItem(EmptyNode.Instance, Weight: 3)],
            width: 260, spacing: 10).Should().Equal(40, 50, 150);
    }

    [Fact]
    public void Row_is_as_tall_as_its_tallest_item_and_stretches_items_that_ask()
    {
        var shortCard = new BorderNode(T.Text("a"), new Edges(1, 1, 1, 1), PdfColor.Black);
        var row = new RowNode(
            [new RowItem(shortCard, Stretch: true), new RowItem(T.Text("a\nb\nc"))],
            spacing: 0);

        var result = row.Layout(100, 1000);
        result.Height.Should().Be(30);

        var canvas = new RecordingCanvas();
        T.Paint(result, canvas, 100);
        var leftBorder = canvas.Rects.Single(r => r.Width == 1 && r.X < 1);
        leftBorder.Height.Should().Be(31, "the short card's border spans the full row height (plus half a border at each end)");
    }

    [Fact]
    public void Row_wraps_if_any_item_wraps()
    {
        var row = new RowNode([new RowItem(T.Text("a")), new RowItem(new FixedHeightNode(50))], 0);

        row.Layout(100, 20).Status.Should().Be(LayoutStatus.Wrap);
    }

    [Fact]
    public void Row_continues_split_items_and_leaves_finished_items_empty()
    {
        var row = new RowNode([new RowItem(T.Text("a")), new RowItem(T.Text("1\n2\n3"))], 0);

        var first = row.Layout(100, 20);
        first.Status.Should().Be(LayoutStatus.Partial);

        var canvas = new RecordingCanvas();
        T.Paint(first.Remainder!.Layout(100, 100), canvas, 100);
        canvas.Texts.Select(t => t.Text).Should().Equal("3");
    }

    [Fact]
    public void Padding_insets_and_repeats_on_every_fragment()
    {
        var node = new PaddingNode(T.Text("a\nb"), 2, 3, 4, 5);

        var first = node.Layout(100, 20);
        first.Status.Should().Be(LayoutStatus.Partial);
        first.Height.Should().Be(18);

        var canvas = new RecordingCanvas();
        T.Paint(first, canvas, 100);
        canvas.Texts.Single().X.Should().Be(2);
        canvas.Texts.Single().Y.Should().Be(11);

        first.Remainder!.Layout(100, 100).Height.Should().Be(18);
    }

    [Fact]
    public void Background_paints_before_its_content_and_border_after()
    {
        var node = new BorderNode(new BackgroundNode(T.Text("a"), PdfColor.GreyLighten3), new Edges(0, 1, 0, 0), PdfColor.Black);

        var canvas = new RecordingCanvas();
        T.Paint(node.Layout(100, 100), canvas, 100);

        canvas.Ops.Select(o => o.Kind).Should().Equal("rect", "text", "rect");
        canvas.Ops[0].Color.Should().Be(PdfColor.GreyLighten3);
        canvas.Ops[2].Color.Should().Be(PdfColor.Black);
    }

    [Fact]
    public void MaxHeight_clips_content_taller_than_the_cap_instead_of_pushing_it_on()
    {
        var node = new MaxHeightNode(T.Text("a\nb\nc"), 20);

        var result = node.Layout(100, 1000);

        result.Status.Should().Be(LayoutStatus.Full);
        result.Height.Should().Be(20);
    }

    [Fact]
    public void Fixed_height_wraps_rather_than_splitting()
    {
        new FixedHeightNode(10).Layout(100, 9).Status.Should().Be(LayoutStatus.Wrap);
        new FixedHeightNode(10).Layout(100, 10).Height.Should().Be(10);
    }

    [Fact]
    public void Line_is_as_tall_as_it_is_thick_and_spans_the_column()
    {
        var canvas = new RecordingCanvas();
        T.Paint(new HorizontalLineNode(0.5, PdfColor.Black).Layout(120, 100), canvas, 120);

        canvas.Rects.Single().Should().Be(new DrawOp("rect", 0, 0, 120, 0.5, Color: PdfColor.Black));
    }

    [Theory]
    [InlineData(2000, 367, 100, 18.35)] // wide logo: width-bound, shorter than the cap
    [InlineData(300, 900, 100, 30)]     // portrait logo: height-bound by the cap
    public void Image_fits_the_cell_and_the_cap_at_its_own_aspect_ratio(double pw, double ph, double cellWidth, double expectedHeight)
    {
        var node = new MaxHeightNode(new ImageNode(new FakeImage(pw, ph)), 30);

        var result = node.Layout(cellWidth, 500);

        result.Status.Should().Be(LayoutStatus.Full);
        result.Height.Should().BeApproximately(expectedHeight, 0.01);

        var canvas = new RecordingCanvas();
        T.Paint(result, canvas, cellWidth);
        var image = canvas.Ops.Single(o => o.Kind == "image");
        image.Width.Should().BeLessThanOrEqualTo(cellWidth + 1e-9);
        (image.X + image.Width).Should().BeApproximately(cellWidth, 1e-9, "logos are right-aligned");
    }
}
