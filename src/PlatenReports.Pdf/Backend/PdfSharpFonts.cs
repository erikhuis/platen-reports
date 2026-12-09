using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PlatenReports.Pdf.Drawing;

namespace PlatenReports.Pdf.Backend;

/// <summary>
/// Font cache and text measurement over PDFsharp. One per render: PDFsharp graphics objects are
/// not thread-safe, and a render is single-threaded.
/// </summary>
internal sealed class PdfSharpFonts : ITextMeasurer, IDisposable
{
    private readonly XGraphics _measure = XGraphics.CreateMeasureContext(new XSize(1000, 1000), XGraphicsUnit.Point, XPageDirection.Downwards);
    private readonly Dictionary<FontSpec, XFont> _fonts = [];
    private readonly Dictionary<FontSpec, FontVerticalMetrics> _metrics = [];
    private readonly Dictionary<(string, FontSpec), double> _widths = [];

    public PdfSharpFonts() => BundledFontResolver.EnsureInstalled();

    public XFont GetFont(FontSpec spec)
    {
        if (!_fonts.TryGetValue(spec, out var font))
        {
            var style = (spec.SemiBold ? XFontStyleEx.Bold : XFontStyleEx.Regular) | (spec.Italic ? XFontStyleEx.Italic : XFontStyleEx.Regular);
            font = new XFont(BundledFontResolver.FamilyName, Math.Max(0.1, spec.Size), style,
                new XPdfFontOptions(PdfFontEncoding.Unicode));
            _fonts[spec] = font;
        }

        return font;
    }

    public double MeasureWidth(string text, FontSpec font)
    {
        if (text.Length == 0)
        {
            return 0;
        }

        var key = (text, font);
        if (!_widths.TryGetValue(key, out var width))
        {
            width = _measure.MeasureString(text, GetFont(font)).Width;

            // Words repeat endlessly in a long table; whole cell texts mostly do not. Bound the
            // cache so a 5,000-row report does not hold every distinct string it ever measured.
            if (_widths.Count < 50_000)
            {
                _widths[key] = width;
            }
        }

        return width;
    }

    public FontVerticalMetrics GetMetrics(FontSpec font)
    {
        if (!_metrics.TryGetValue(font, out var metrics))
        {
            var xfont = GetFont(font);
            var m = xfont.Metrics;
            var scale = xfont.Size / m.UnitsPerEm;
            metrics = new FontVerticalMetrics(Math.Abs(m.Ascent) * scale, Math.Abs(m.Descent) * scale);
            _metrics[font] = metrics;
        }

        return metrics;
    }

    public void Dispose() => _measure.Dispose();
}
