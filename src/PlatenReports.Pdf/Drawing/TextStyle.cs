namespace PlatenReports.Pdf.Drawing;

/// <summary>The font face a run is set in. One family (the bundled Lato); weight and slant vary.</summary>
internal readonly record struct FontSpec(double Size, bool SemiBold, bool Italic);

/// <summary>Everything that decides how a run of text looks.</summary>
internal readonly record struct TextStyle(FontSpec Font, PdfColor Color)
{
    public static TextStyle Default(double size) => new(new FontSpec(size, false, false), PdfColor.Black);

    public TextStyle WithSize(double size) => this with { Font = Font with { Size = size } };

    public TextStyle WithSemiBold(bool on = true) => this with { Font = Font with { SemiBold = on } };

    public TextStyle WithItalic(bool on = true) => this with { Font = Font with { Italic = on } };

    public TextStyle WithColor(PdfColor color) => this with { Color = color };
}

/// <summary>Vertical metrics of a face at a size, in points. Both values are positive.</summary>
internal readonly record struct FontVerticalMetrics(double Ascent, double Descent)
{
    public double LineHeight => Ascent + Descent;
}
