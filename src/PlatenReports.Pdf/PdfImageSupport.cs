using PlatenReports.Pdf.Backend;

namespace PlatenReports.Pdf;

/// <summary>
/// Answers whether <see cref="PdfReportRenderer"/> can draw an image, using the same decoder
/// the renderer uses.
/// </summary>
/// <remarks>
/// <para>The renderer never fails a print for an unreadable image: it draws nothing and logs a
/// warning. A host that accepts image uploads (a tenant logo, say) calls this at upload time,
/// so a file the renderer would silently drop is refused while the user is still there.</para>
/// <para>Format support is PDFsharp 6.2.4's: JPEG (greyscale and RGB, baseline and
/// progressive), PNG (8-bit greyscale, RGB, RGBA and palette, interlaced included), BMP and
/// GIF. CMYK JPEGs and 16-bit PNGs are refused. Magic-byte sniffing and size limits stay the
/// host's job.</para>
/// </remarks>
public static class PdfImageSupport
{
    /// <summary>Whether the renderer can decode <paramref name="content"/>.</summary>
    /// <param name="content">The raw image bytes.</param>
    /// <returns><see langword="true"/> when the image decodes; <see langword="false"/> for empty, corrupt or unsupported bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    public static bool CanDecode(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length == 0)
        {
            return false;
        }

        try
        {
            using var image = PdfSharpImage.Load(content);
            return image.PixelWidth > 0 && image.PixelHeight > 0;
        }
        catch (Exception)
        {
            // Any decoder failure means the renderer would draw nothing; that is the whole answer.
            return false;
        }
    }
}
