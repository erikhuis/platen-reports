using System.Globalization;

namespace PlatenReports.Pdf.Drawing;

/// <summary>An sRGB colour with alpha. The layout engine's colour, independent of any PDF library.</summary>
internal readonly record struct PdfColor(byte A, byte R, byte G, byte B)
{
    public static readonly PdfColor Black = FromRgb(0x000000);
    public static readonly PdfColor White = FromRgb(0xFFFFFF);

    // The Material greys the incumbent renderer used by name.
    public static readonly PdfColor GreyLighten4 = FromRgb(0xF5F5F5);
    public static readonly PdfColor GreyLighten3 = FromRgb(0xEEEEEE);
    public static readonly PdfColor GreyLighten2 = FromRgb(0xE0E0E0);
    public static readonly PdfColor GreyMedium = FromRgb(0x9E9E9E);
    public static readonly PdfColor GreyDarken1 = FromRgb(0x757575);
    public static readonly PdfColor GreyDarken2 = FromRgb(0x616161);

    public static PdfColor FromRgb(int rgb) =>
        new(0xFF, (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

    /// <summary>
    /// Parses <c>#RGB</c>, <c>#ARGB</c>, <c>#RRGGBB</c> or <c>#AARRGGBB</c>, with or without the
    /// leading <c>#</c>. Anything else is rejected rather than guessed — definition and overlay
    /// authors write these, and a bad colour must degrade to the default, never throw.
    /// </summary>
    public static bool TryParse(string? hex, out PdfColor color)
    {
        color = Black;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        var s = hex.Trim();
        if (s.StartsWith('#'))
        {
            s = s[1..];
        }

        if (s.Length is 3 or 4)
        {
            s = string.Concat(s.Select(c => new string(c, 2)));
        }

        if (s.Length == 6)
        {
            s = "FF" + s;
        }

        if (s.Length != 8 || !uint.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var argb))
        {
            return false;
        }

        color = new PdfColor((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        return true;
    }
}
