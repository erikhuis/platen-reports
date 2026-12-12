using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PlatenReports.Pdf.Drawing;

namespace PlatenReports.Pdf.Backend;

/// <summary>Decoded image held for drawing.</summary>
internal sealed class PdfSharpImage(XImage image) : IPdfImage, IDisposable
{
    public XImage Image { get; } = image;

    public double PixelWidth => Image.PixelWidth;

    public double PixelHeight => Image.PixelHeight;

    /// <summary>Decodes JPEG, PNG, BMP or GIF bytes. Throws on anything PDFsharp cannot read.</summary>
    public static PdfSharpImage Load(byte[] content) => new(XImage.FromStream(new MemoryStream(content, writable: false)));

    public void Dispose() => Image.Dispose();
}

/// <summary>Writes the laid-out pages through PDFsharp.</summary>
internal sealed class PdfSharpDocumentWriter(PdfSharpFonts fonts, string? title) : IPdfDocumentWriter
{
    private readonly PdfDocument _document = CreateDocument(title);
    private PdfSharpCanvas? _current;

    private static PdfDocument CreateDocument(string? title)
    {
        var document = new PdfDocument();
        document.Info.Title = title ?? string.Empty;
        document.Info.Creator = "Platen Reports";
        document.Options.CompressContentStreams = true;
        return document;
    }

    public IPdfCanvas AddPage(double width, double height)
    {
        _current?.Dispose();
        var page = _document.AddPage();
        page.Width = XUnit.FromPoint(width);
        page.Height = XUnit.FromPoint(height);
        _current = new PdfSharpCanvas(page, fonts);
        return _current;
    }

    public byte[] Save()
    {
        _current?.Dispose();
        _current = null;

        // PDFsharp refuses to save a document with no pages.
        if (_document.PageCount == 0)
        {
            _document.AddPage();
        }

        using var output = new MemoryStream();
        _document.Save(output, closeStream: false);
        return output.ToArray();
    }

    public void Dispose()
    {
        _current?.Dispose();
        _document.Dispose();
    }
}

/// <summary>One page's <see cref="IPdfCanvas"/> over an <see cref="XGraphics"/>.</summary>
internal sealed class PdfSharpCanvas : IPdfCanvas, IDisposable
{
    private readonly PdfPage _page;
    private readonly PdfSharpFonts _fonts;
    private readonly XGraphics _graphics;
    private readonly Stack<XGraphicsState> _clips = new();

    public PdfSharpCanvas(PdfPage page, PdfSharpFonts fonts)
    {
        _page = page;
        _fonts = fonts;
        _graphics = XGraphics.FromPdfPage(page, XGraphicsUnit.Point);
    }

    public double MeasureWidth(string text, FontSpec font) => _fonts.MeasureWidth(text, font);

    public FontVerticalMetrics GetMetrics(FontSpec font) => _fonts.GetMetrics(font);

    public void FillRectangle(double x, double y, double width, double height, PdfColor color)
    {
        if (width <= 0 || height <= 0 || color.A == 0)
        {
            return;
        }

        _graphics.DrawRectangle(new XSolidBrush(ToX(color)), x, y, width, height);
    }

    public void DrawText(string text, TextStyle style, double x, double baselineY) =>
        _graphics.DrawString(text, _fonts.GetFont(style.Font), new XSolidBrush(ToX(style.Color)), x, baselineY, XStringFormats.BaseLineLeft);

    public void DrawImage(IPdfImage image, double x, double y, double width, double height)
    {
        if (image is PdfSharpImage pdfImage && width > 0 && height > 0)
        {
            _graphics.DrawImage(pdfImage.Image, x, y, width, height);
        }
    }

    public void AddLink(double x, double y, double width, double height, string url)
    {
        // Link annotations live in PDF user space: origin bottom-left, y up.
        var pageHeight = _page.Height.Point;
        _page.AddWebLink(new PdfRectangle(new XRect(x, pageHeight - y - height, width, height)), url);
    }

    public void PushClip(double x, double y, double width, double height)
    {
        _clips.Push(_graphics.Save());
        _graphics.IntersectClip(new XRect(x, y, Math.Max(0, width), Math.Max(0, height)));
    }

    public void PopClip()
    {
        if (_clips.Count > 0)
        {
            _graphics.Restore(_clips.Pop());
        }
    }

    public void Dispose() => _graphics.Dispose();

    private static XColor ToX(PdfColor color) => XColor.FromArgb(color.A, color.R, color.G, color.B);
}
