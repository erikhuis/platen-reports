using Microsoft.Extensions.Logging;
using PlatenReports.Pdf.Drawing;

namespace PlatenReports.Pdf.Layout;

/// <summary>Page geometry in points.</summary>
internal readonly record struct PageGeometry(double Width, double Height, double Margin)
{
    public double ContentWidth => Math.Max(0, Width - (2 * Margin));

    public double ContentHeight => Math.Max(0, Height - (2 * Margin));
}

/// <summary>One laid-out page, ready for the paint pass.</summary>
internal sealed record LaidOutPage(LayoutResult? Header, double HeaderHeight, LayoutResult Body, double BodyHeight, LayoutResult? Footer, double FooterHeight);

/// <summary>
/// Pass one of two: flows the body through pages under a repeating header and footer. Pass two
/// (<see cref="PageLayout.Paint"/>) knows the page total, so <c>{total}</c> resolves exactly.
/// </summary>
/// <remarks>
/// <para>This method <b>never throws for content reasons</b> and always terminates. Content that
/// cannot fit even on an empty page is placed anyway, clipped to the page, with a warning —
/// the incumbent threw a layout exception there, outside every per-element guard, and turned a
/// single oversized logo into a 500 for every print (#2150 reopen).</para>
/// </remarks>
internal sealed class PageLayout(PageGeometry geometry, LayoutNode? header, LayoutNode body, LayoutNode? footer, ILogger logger, string reportKey)
{
    /// <summary>Hard stop — a runaway layout is a bug, but it must end as a document, not a hang.</summary>
    public const int MaxPages = 20_000;

    public PageGeometry Geometry => geometry;

    public IReadOnlyList<LaidOutPage> Paginate()
    {
        var pages = new List<LaidOutPage>();
        LayoutNode? remaining = body;
        var stalled = 0;

        while (remaining is not null)
        {
            var (headerResult, headerHeight) = LayoutBand(header, "header");
            var (footerResult, footerHeight) = LayoutBand(footer, "footer");
            var available = Math.Max(0, geometry.ContentHeight - headerHeight - footerHeight);

            var result = remaining.Layout(geometry.ContentWidth, available);
            var bodyHeight = result.Height;

            if (result.Status == LayoutStatus.Wrap || (result.Status == LayoutStatus.Partial && result.Height <= LayoutNode.Epsilon && ++stalled > 2))
            {
                // Nothing fits on an empty page. Place it whole, clipped, and move on.
                logger.LogWarning(
                    "Report {ReportKey}: content taller than a page on page {Page}; it was clipped.",
                    reportKey, pages.Count + 1);
                result = remaining.Layout(geometry.ContentWidth, double.PositiveInfinity);
                bodyHeight = available;
                remaining = null;
            }
            else
            {
                if (result.Height > LayoutNode.Epsilon)
                {
                    stalled = 0;
                }

                remaining = result.Remainder;
            }

            pages.Add(new LaidOutPage(headerResult, headerHeight, result, bodyHeight, footerResult, footerHeight));

            if (pages.Count >= MaxPages && remaining is not null)
            {
                logger.LogWarning("Report {ReportKey}: stopped at {MaxPages} pages; the rest was not rendered.", reportKey, MaxPages);
                break;
            }
        }

        return pages;
    }

    /// <summary>
    /// A header or footer is laid out whole on every page. One taller than half the content
    /// area is clipped to that, so the body always keeps room to make progress.
    /// </summary>
    private (LayoutResult? Result, double Height) LayoutBand(LayoutNode? band, string name)
    {
        if (band is null)
        {
            return (null, 0);
        }

        var cap = geometry.ContentHeight / 2;
        var result = band.Layout(geometry.ContentWidth, cap);
        if (result.Status == LayoutStatus.Full)
        {
            return (result, result.Height);
        }

        logger.LogWarning("Report {ReportKey}: page {Band} is taller than half a page; it was clipped.", reportKey, name);
        return (band.Layout(geometry.ContentWidth, double.PositiveInfinity), cap);
    }

    /// <summary>Pass two: paints every page, now that the total is known.</summary>
    public static void Paint(IReadOnlyList<LaidOutPage> pages, PageGeometry geometry, IPdfDocumentWriter writer)
    {
        for (var index = 0; index < pages.Count; index++)
        {
            var page = pages[index];
            var canvas = writer.AddPage(geometry.Width, geometry.Height);
            var context = new PaintContext(index + 1, pages.Count);
            var x = geometry.Margin;
            var width = geometry.ContentWidth;

            PaintClipped(canvas, context, page.Header, new Box(x, geometry.Margin, width, page.HeaderHeight));
            PaintClipped(canvas, context, page.Body, new Box(x, geometry.Margin + page.HeaderHeight, width, page.BodyHeight));
            PaintClipped(canvas, context, page.Footer,
                new Box(x, geometry.Height - geometry.Margin - page.FooterHeight, width, page.FooterHeight));
        }
    }

    private static void PaintClipped(IPdfCanvas canvas, PaintContext context, LayoutResult? result, Box box)
    {
        if (result is null || box.Height <= 0)
        {
            return;
        }

        // A little slack either side, so a border centred on the band edge is not shaved off.
        const double Slack = 2;
        canvas.PushClip(box.X - Slack, box.Y - Slack, box.Width + (2 * Slack), box.Height + (2 * Slack));
        try
        {
            result.Paint(canvas, context, box);
        }
        finally
        {
            canvas.PopClip();
        }
    }
}
