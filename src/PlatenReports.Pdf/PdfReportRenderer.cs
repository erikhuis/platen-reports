using Microsoft.Extensions.Logging;
using PlatenReports.Model;
using PlatenReports.Pdf.Backend;
using PlatenReports.Pdf.Drawing;
using PlatenReports.Pdf.Layout;

namespace PlatenReports.Pdf;

/// <summary>
/// Renders a report definition to PDF with Platen's own layout engine over PDFsharp 6.2.4 (MIT).
/// </summary>
/// <remarks>
/// <para>Walks the element tree into layout nodes, flows them through pages, then paints with
/// the page total known. Output mirrors the renderer it replaces: same box order, same card
/// chrome, same table rules, same default footer.</para>
/// <para><b>Never throws for content reasons.</b> A bad template renders a placeholder; a
/// failing <c>visibleIf</c> hides its element; a corrupt image draws nothing; an element whose
/// construction fails is dropped and logged; and content too large for a page is clipped
/// rather than failing the document. Exceptions that do escape are bugs.</para>
/// <para>Thread-safe: every render builds its own state. Register it as a singleton.</para>
/// </remarks>
public sealed class PdfReportRenderer : IReportRenderer
{
    private readonly IReportConditionEvaluator _conditions;
    private readonly ILogger<PdfReportRenderer> _logger;
    private readonly ReportingOptions _options;

    /// <summary>Creates the renderer.</summary>
    /// <param name="conditions">Evaluates <c>visibleIf</c>.</param>
    /// <param name="logger">Receives per-element degradation warnings.</param>
    /// <param name="options">Template sandbox limits; null uses <see cref="ReportingOptions.Default"/>.</param>
    public PdfReportRenderer(
        IReportConditionEvaluator conditions,
        ILogger<PdfReportRenderer> logger,
        ReportingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(logger);
        _conditions = conditions;
        _logger = logger;
        _options = options ?? ReportingOptions.Default;
    }

    /// <inheritdoc />
    public string ContentType => "application/pdf";

    /// <inheritdoc />
    public string FileExtension => "pdf";

    /// <inheritdoc />
    public byte[] Render(ReportDocumentModel document, ReportRenderContext context)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(context);

        using var fonts = new PdfSharpFonts();
        using var writer = new PdfSharpDocumentWriter(fonts, document.Title.Resolve(context.Locale));
        RenderTo(document, context, fonts, writer);
        return writer.Save();
    }

    /// <summary>Lays out and paints into any writer — the seam the renderer's own tests use.</summary>
    internal void RenderTo(ReportDocumentModel document, ReportRenderContext context, ITextMeasurer measurer, IPdfDocumentWriter writer)
    {
        using var builder = new ReportNodeBuilder(document, context, measurer, _conditions, _options, _logger);

        var header = document.PageHeader is null ? null : builder.Element(document.PageHeader, builder.Root);
        var body = new PaddingNode(new StackNode(builder.Sequence(document.Body, builder.Root), 6), 0, 6, 0, 6);
        var footer = document.PageFooter is null ? builder.DefaultFooter() : builder.Element(document.PageFooter, builder.Root);

        var geometry = ResolveGeometry(document.Page);
        var pages = new PageLayout(geometry, header, body, footer, _logger, document.Key).Paginate();
        PageLayout.Paint(pages, geometry, writer);
    }

    /// <summary>A4 or Letter, portrait or landscape — the same sizes the incumbent printed.</summary>
    internal static PageGeometry ResolveGeometry(ReportPageSetup page)
    {
        var (width, height) = page.Size.Equals("letter", StringComparison.OrdinalIgnoreCase)
            ? (612d, 792d)
            : (595.4d, 842d);
        if (page.Orientation.Equals("landscape", StringComparison.OrdinalIgnoreCase))
        {
            (width, height) = (height, width);
        }

        return new PageGeometry(width, height, Math.Clamp(page.Margin, 0, Math.Min(width, height) / 4));
    }
}
