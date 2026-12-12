using PlatenReports.Pdf.Drawing;

namespace PlatenReports.Pdf.Layout;

/// <summary>
/// An image scaled to fit the space offered — both its width and its height — at its own aspect
/// ratio, and right-aligned. It never demands more than it is given, which is what keeps a wide
/// or portrait logo in a narrow header cell from overflowing (the #2150 failure).
/// </summary>
internal sealed class ImageNode(IPdfImage image) : LayoutNode
{
    public override LayoutResult Layout(double width, double availableHeight)
    {
        if (image.PixelWidth <= 0 || image.PixelHeight <= 0 || width <= Epsilon)
        {
            return LayoutResult.Empty;
        }

        if (availableHeight < 1)
        {
            return LayoutResult.Wrap;
        }

        var scale = Math.Min(width / image.PixelWidth, availableHeight / image.PixelHeight);
        var drawWidth = image.PixelWidth * scale;
        var drawHeight = image.PixelHeight * scale;

        return LayoutResult.Full(drawHeight, (canvas, _, box) =>
            canvas.DrawImage(image, box.X + box.Width - drawWidth, box.Y, drawWidth, drawHeight));
    }
}
