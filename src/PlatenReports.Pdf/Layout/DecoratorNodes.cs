using PlatenReports.Pdf.Drawing;

namespace PlatenReports.Pdf.Layout;

/// <summary>Insets its child. Applied again on every page the child spans.</summary>
internal sealed class PaddingNode(LayoutNode child, double left, double top, double right, double bottom) : LayoutNode
{
    public LayoutNode Child { get; } = child;

    public override LayoutResult Layout(double width, double availableHeight)
    {
        var vertical = top + bottom;
        if (availableHeight + Epsilon < vertical)
        {
            return LayoutResult.Wrap;
        }

        var inner = Child.Layout(Math.Max(0, width - left - right), availableHeight - vertical);
        if (inner.Status == LayoutStatus.Wrap)
        {
            return LayoutResult.Wrap;
        }

        Painter paint = (canvas, context, box) => inner.Paint(canvas, context, new Box(
            box.X + left, box.Y + top, Math.Max(0, box.Width - left - right), Math.Max(0, box.Height - vertical)));

        var height = inner.Height + vertical;
        return inner.Status == LayoutStatus.Full
            ? LayoutResult.Full(height, paint)
            : LayoutResult.Partial(height, paint, new PaddingNode(inner.Remainder!, left, top, right, bottom));
    }
}

/// <summary>Per-side border widths.</summary>
internal readonly record struct Edges(double Left, double Top, double Right, double Bottom)
{
    public static Edges None { get; } = default;

    public bool IsEmpty => Left <= 0 && Top <= 0 && Right <= 0 && Bottom <= 0;
}

/// <summary>
/// Strokes borders around whatever its child painted, on every page fragment. Borders take no
/// layout space: each is centred on the box edge, so adjoining cells share a line.
/// </summary>
internal sealed class BorderNode(LayoutNode child, Edges widths, PdfColor color) : LayoutNode
{
    public override LayoutResult Layout(double width, double availableHeight)
    {
        var inner = child.Layout(width, availableHeight);
        if (inner.Status == LayoutStatus.Wrap)
        {
            return LayoutResult.Wrap;
        }

        Painter paint = (canvas, context, box) =>
        {
            inner.Paint(canvas, context, box);
            Stroke(canvas, box);
        };

        return inner.Status == LayoutStatus.Full
            ? LayoutResult.Full(inner.Height, paint)
            : LayoutResult.Partial(inner.Height, paint, new BorderNode(inner.Remainder!, widths, color));
    }

    private void Stroke(IPdfCanvas canvas, Box box)
    {
        var (l, t, r, b) = (widths.Left, widths.Top, widths.Right, widths.Bottom);
        if (t > 0)
        {
            canvas.FillRectangle(box.X - (l / 2), box.Y - (t / 2), box.Width + ((l + r) / 2), t, color);
        }

        if (b > 0)
        {
            canvas.FillRectangle(box.X - (l / 2), box.Y + box.Height - (b / 2), box.Width + ((l + r) / 2), b, color);
        }

        if (l > 0)
        {
            canvas.FillRectangle(box.X - (l / 2), box.Y - (t / 2), l, box.Height + ((t + b) / 2), color);
        }

        if (r > 0)
        {
            canvas.FillRectangle(box.X + box.Width - (r / 2), box.Y - (t / 2), r, box.Height + ((t + b) / 2), color);
        }
    }
}

/// <summary>Fills the box behind its child, on every page fragment.</summary>
internal sealed class BackgroundNode(LayoutNode child, PdfColor color) : LayoutNode
{
    public override LayoutResult Layout(double width, double availableHeight)
    {
        var inner = child.Layout(width, availableHeight);
        if (inner.Status == LayoutStatus.Wrap)
        {
            return LayoutResult.Wrap;
        }

        Painter paint = (canvas, context, box) =>
        {
            canvas.FillRectangle(box.X, box.Y, box.Width, box.Height, color);
            inner.Paint(canvas, context, box);
        };

        return inner.Status == LayoutStatus.Full
            ? LayoutResult.Full(inner.Height, paint)
            : LayoutResult.Partial(inner.Height, paint, new BackgroundNode(inner.Remainder!, color));
    }
}

/// <summary>
/// Fixed-height block that cannot split — a spacer. Wraps to the next page rather than being cut.
/// </summary>
internal sealed class FixedHeightNode(double height) : LayoutNode
{
    public override LayoutResult Layout(double width, double availableHeight) =>
        availableHeight + Epsilon < height
            ? LayoutResult.Wrap
            : LayoutResult.Full(height, static (_, _, _) => { });
}

/// <summary>Offers its child at most <paramref name="maxHeight"/> of the available height.</summary>
internal sealed class MaxHeightNode(LayoutNode child, double maxHeight) : LayoutNode
{
    public override LayoutResult Layout(double width, double availableHeight)
    {
        var offered = Math.Min(availableHeight, maxHeight);
        var inner = child.Layout(width, offered);

        // Anything the cap cut off is gone, not deferred: a capped box is one box. Only a page
        // that is shorter than the cap may push it on.
        if (inner.Status == LayoutStatus.Partial && maxHeight <= availableHeight)
        {
            return LayoutResult.Full(inner.Height, ClipTo(inner));
        }

        return inner;
    }

    private static Painter ClipTo(LayoutResult inner) => (canvas, context, box) =>
    {
        canvas.PushClip(box.X, box.Y, box.Width, inner.Height);
        try
        {
            inner.Paint(canvas, context, box);
        }
        finally
        {
            canvas.PopClip();
        }
    };
}

/// <summary>A horizontal rule the full width of the column.</summary>
internal sealed class HorizontalLineNode(double thickness, PdfColor color) : LayoutNode
{
    public override LayoutResult Layout(double width, double availableHeight) =>
        availableHeight + Epsilon < thickness
            ? LayoutResult.Wrap
            : LayoutResult.Full(thickness, (canvas, _, box) => canvas.FillRectangle(box.X, box.Y, box.Width, thickness, color));
}
