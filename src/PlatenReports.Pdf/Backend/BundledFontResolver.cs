using System.Collections.Concurrent;
using PdfSharp.Fonts;

namespace PlatenReports.Pdf.Backend;

/// <summary>
/// Serves the bundled Lato faces to PDFsharp, so rendering never depends on the fonts installed
/// on the host — a Linux container usually has none PDFsharp can use.
/// </summary>
/// <remarks>
/// PDFsharp's resolver is process-global and may be set only once, before first use. A host
/// that already installed its own keeps it: this resolver then chains to it for every family
/// but <see cref="FamilyName"/>, and is installed in its place. If the host installs one
/// later, PDFsharp's own one-shot rule applies and the host's call fails, which is the
/// earliest and loudest place for that conflict to surface.
/// </remarks>
internal sealed class BundledFontResolver : IFontResolver
{
    /// <summary>A family name no host is likely to use for anything else.</summary>
    public const string FamilyName = "Platen Lato";

    private static readonly Lock _installLock = new();
    private static bool _installed;

    private static readonly ConcurrentDictionary<string, byte[]> _faces = new(StringComparer.Ordinal);

    private readonly IFontResolver? _next;

    private BundledFontResolver(IFontResolver? next) => _next = next;

    /// <summary>Installs the resolver once per process. Safe to call from every render.</summary>
    public static void EnsureInstalled()
    {
        if (Volatile.Read(ref _installed))
        {
            return;
        }

        lock (_installLock)
        {
            if (_installed)
            {
                return;
            }

            var existing = GlobalFontSettings.FontResolver;
            if (existing is not BundledFontResolver)
            {
                GlobalFontSettings.FontResolver = new BundledFontResolver(existing);
            }

            Volatile.Write(ref _installed, true);
        }
    }

    /// <inheritdoc />
    public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
    {
        if (!string.Equals(familyName, FamilyName, StringComparison.OrdinalIgnoreCase))
        {
            return _next?.ResolveTypeface(familyName, isBold, isItalic);
        }

        // The incumbent printed emphasis in Lato Semibold, not Bold; keep that weight.
        var face = (isBold, isItalic) switch
        {
            (true, true) => "Lato-SemiboldItalic",
            (true, false) => "Lato-Semibold",
            (false, true) => "Lato-Italic",
            _ => "Lato-Regular",
        };
        return new FontResolverInfo(face);
    }

    /// <inheritdoc />
    public byte[]? GetFont(string faceName)
    {
        if (!faceName.StartsWith("Lato-", StringComparison.Ordinal))
        {
            return _next?.GetFont(faceName);
        }

        return _faces.GetOrAdd(faceName, static name =>
        {
            using var stream = typeof(BundledFontResolver).Assembly.GetManifestResourceStream($"PlatenReports.Pdf.Fonts.{name}.ttf")
                ?? throw new InvalidOperationException($"Bundled font '{name}' is missing from the assembly.");
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        });
    }
}
