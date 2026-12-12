using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using PdfSharp.Pdf.IO;
using PlatenReports.Pdf.Backend;
using PlatenReports.Pdf.Drawing;
using PlatenReports.Pdf.Layout;
using Xunit;

namespace PlatenReports.Pdf.Tests;

public class PdfSharpBackendTests
{
    private static byte[] Render(Func<ITextMeasurer, LayoutNode> body, PageGeometry? geometry = null)
    {
        using var fonts = new PdfSharpFonts();
        var page = geometry ?? new PageGeometry(595.28, 841.89, 24);
        var style = TextStyle.Default(9);
        var footer = new TextNode(
            [TextRun.Counter(TextRunKind.PageNumber, style), new TextRun(" / ", style), TextRun.Counter(TextRunKind.TotalPages, style)],
            style, TextAlign.Right, fonts);
        var layout = new PageLayout(page, null, body(fonts), footer, NullLogger.Instance, "test");
        using var writer = new PdfSharpDocumentWriter(fonts, "Test");
        PageLayout.Paint(layout.Paginate(), page, writer);
        return writer.Save();
    }

    [Fact]
    public void Writes_a_readable_pdf_with_the_pages_the_layout_produced()
    {
        var bytes = Render(fonts => new StackNode(
            Enumerable.Range(1, 200).Select(i => (LayoutNode)TextNode.Plain($"Line {i} — ëïø", TextStyle.Default(9), TextAlign.Left, fonts)).ToList(),
            spacing: 2));

        Encoding.ASCII.GetString(bytes, 0, 5).Should().Be("%PDF-");
        using var document = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import);
        document.PageCount.Should().BeGreaterThan(1);
    }

    [Fact]
    public void Embeds_the_bundled_font_rather_than_relying_on_the_host()
    {
        var bytes = Render(fonts => TextNode.Plain("Hello", TextStyle.Default(9).WithSemiBold(), TextAlign.Left, fonts));

        var pdf = Encoding.Latin1.GetString(bytes);
        pdf.Should().Contain("+Lato#20Semi", "the face is embedded as a subset (the ABCDEF+ prefix)");
        pdf.Should().Contain("/FontFile2", "the TrueType program travels with the document");
    }

    [Fact]
    public void Lato_metrics_come_through_the_seam()
    {
        using var fonts = new PdfSharpFonts();

        var metrics = fonts.GetMetrics(new FontSpec(10, false, false));
        metrics.LineHeight.Should().BeInRange(11, 13, "Lato's line is about 1.2 em");
        fonts.MeasureWidth("WWW", new FontSpec(10, false, false))
            .Should().BeGreaterThan(fonts.MeasureWidth("iii", new FontSpec(10, false, false)));
        fonts.MeasureWidth("abc", new FontSpec(10, true, false))
            .Should().BeGreaterThan(fonts.MeasureWidth("abc", new FontSpec(10, false, false)), "semibold is wider");
    }

    [Fact]
    public void An_empty_document_is_still_a_valid_one_page_pdf()
    {
        var bytes = Render(_ => new StackNode([], 6));

        using var document = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import);
        document.PageCount.Should().Be(1);
    }
}
