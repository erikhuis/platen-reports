using PlatenReports.Pdf.Drawing;
using PlatenReports.Pdf.Layout;

namespace PlatenReports.Pdf.Tests;

/// <summary>
/// Monospace stand-in: every character is half the font size wide; ascent 0.8 em, descent 0.2
/// em, so a 10pt line is exactly 10pt tall. Makes layout arithmetic checkable by hand.
/// </summary>
internal class FakeMeasurer : ITextMeasurer
{
    public double MeasureWidth(string text, FontSpec font) => text.Length * font.Size / 2;

    public FontVerticalMetrics GetMetrics(FontSpec font) => new(font.Size * 0.8, font.Size * 0.2);
}

internal sealed record DrawOp(string Kind, double X, double Y, double Width, double Height, string? Text = null, PdfColor? Color = null);

/// <summary>Records what was drawn, in order.</summary>
internal sealed class RecordingCanvas : FakeMeasurer, IPdfCanvas
{
    public List<DrawOp> Ops { get; } = [];

    public IEnumerable<DrawOp> Texts => Ops.Where(o => o.Kind == "text");

    public IEnumerable<DrawOp> Rects => Ops.Where(o => o.Kind == "rect");

    public void FillRectangle(double x, double y, double width, double height, PdfColor color) =>
        Ops.Add(new DrawOp("rect", x, y, width, height, Color: color));

    public void DrawText(string text, TextStyle style, double x, double baselineY) =>
        Ops.Add(new DrawOp("text", x, baselineY, MeasureWidth(text, style.Font), 0, text));

    public void DrawImage(IPdfImage image, double x, double y, double width, double height) =>
        Ops.Add(new DrawOp("image", x, y, width, height));

    public void AddLink(double x, double y, double width, double height, string url) =>
        Ops.Add(new DrawOp("link", x, y, width, height, url));

    public void PushClip(double x, double y, double width, double height) => Ops.Add(new DrawOp("clip", x, y, width, height));

    public void PopClip() => Ops.Add(new DrawOp("unclip", 0, 0, 0, 0));
}

internal sealed class FakeImage(double width, double height) : IPdfImage
{
    public double PixelWidth => width;

    public double PixelHeight => height;
}

/// <summary>Collects pages as recording canvases.</summary>
internal sealed class RecordingWriter : IPdfDocumentWriter
{
    public List<RecordingCanvas> Pages { get; } = [];

    public IPdfCanvas AddPage(double width, double height)
    {
        var canvas = new RecordingCanvas();
        Pages.Add(canvas);
        return canvas;
    }

    public byte[] Save() => [];

    public void Dispose()
    {
    }
}

internal static class T
{
    public static readonly FakeMeasurer Measurer = new();

    public static readonly TextStyle Style10 = TextStyle.Default(10);

    public static TextNode Text(string text, TextAlign align = TextAlign.Left, double size = 10) =>
        TextNode.Plain(text, TextStyle.Default(size), align, Measurer);

    public static void Paint(LayoutResult result, RecordingCanvas canvas, double width, double x = 0, double y = 0, int page = 1, int total = 1) =>
        result.Paint(canvas, new PaintContext(page, total), new Box(x, y, width, result.Height));
}
