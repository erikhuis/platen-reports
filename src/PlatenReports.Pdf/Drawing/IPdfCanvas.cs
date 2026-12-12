namespace PlatenReports.Pdf.Drawing;

/// <summary>
/// Measures text. The seam the layout engine sees instead of a PDF library: everything above
/// <c>Backend/</c> is written against this and <see cref="IPdfCanvas"/>, so the library under it
/// can be replaced without touching layout (issue #24).
/// </summary>
internal interface ITextMeasurer
{
    /// <summary>Advance width of <paramref name="text"/> in points.</summary>
    double MeasureWidth(string text, FontSpec font);

    /// <summary>Ascent and descent of the face at its size.</summary>
    FontVerticalMetrics GetMetrics(FontSpec font);
}

/// <summary>A decoded raster image the canvas can place.</summary>
internal interface IPdfImage
{
    /// <summary>Intrinsic width; only the ratio to <see cref="PixelHeight"/> matters to layout.</summary>
    double PixelWidth { get; }

    /// <summary>Intrinsic height.</summary>
    double PixelHeight { get; }
}

/// <summary>
/// One page's drawing surface. Coordinates are points from the page's top-left corner, y down.
/// </summary>
internal interface IPdfCanvas : ITextMeasurer
{
    void FillRectangle(double x, double y, double width, double height, PdfColor color);

    /// <summary>Draws <paramref name="text"/> with its baseline at <paramref name="baselineY"/>.</summary>
    void DrawText(string text, TextStyle style, double x, double baselineY);

    void DrawImage(IPdfImage image, double x, double y, double width, double height);

    /// <summary>Makes the rectangle a clickable link to <paramref name="url"/>.</summary>
    void AddLink(double x, double y, double width, double height, string url);

    /// <summary>Restricts drawing to the rectangle until the matching <see cref="PopClip"/>.</summary>
    void PushClip(double x, double y, double width, double height);

    void PopClip();
}

/// <summary>A document being written: one canvas per page, then the bytes.</summary>
internal interface IPdfDocumentWriter : IDisposable
{
    /// <summary>Starts a new page; the previous page's canvas is finished and must not be used again.</summary>
    IPdfCanvas AddPage(double width, double height);

    /// <summary>Finishes the document.</summary>
    byte[] Save();
}
