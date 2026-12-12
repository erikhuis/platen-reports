using PlatenReports.Model;
using PlatenReports.Pdf.Backend;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using PlatenReports.NCalc;

namespace PlatenReports.Pdf.Tests;

/// <summary>
/// The incumbent QuestPDF renderer's 13 cases, ported unchanged in intent (issue #24 acceptance:
/// they must pass against the new renderer), plus content assertions the incumbent could not
/// make: the paint pass is recorded, so what was drawn is checkable, not only that bytes came out.
/// </summary>
public class PdfReportRendererTests
{
    private static PdfReportRenderer CreateRenderer() => new(
        new NCalcReportConditionEvaluator(),
        NullLogger<PdfReportRenderer>.Instance);

    /// <summary>
    /// Renders through the #2440 context. `logo` becomes the resolved "tenantLogo" asset — the
    /// orchestrator's job in production, so the renderer only ever sees a resolved dictionary.
    /// </summary>
    private static byte[] RenderPdf(
        ReportDocumentModel model, ReportDataContext data, string locale = "en", byte[]? logo = null) =>
        CreateRenderer().Render(model, Context(data, locale, logo));

    private static ReportRenderContext Context(ReportDataContext data, string locale = "en", byte[]? logo = null) =>
        new(data, locale, TimeZoneInfo.Utc,
            logo is { Length: > 0 }
                ? new Dictionary<string, ReportAsset>(StringComparer.OrdinalIgnoreCase) { ["tenantLogo"] = new(logo) }
                : new Dictionary<string, ReportAsset>());

    /// <summary>Renders through the real fonts into a recording writer.</summary>
    private static RecordingWriter Record(ReportDocumentModel model, ReportDataContext data, string locale = "en", byte[]? logo = null)
    {
        using var fonts = new PdfSharpFonts();
        var writer = new RecordingWriter();
        CreateRenderer().RenderTo(model, Context(data, locale, logo), fonts, writer);
        return writer;
    }

    private static List<string> AllText(RecordingWriter writer) =>
        writer.Pages.SelectMany(p => p.Texts).Select(t => t.Text!).ToList();

    private static ReportDataContext SampleData(bool withLines = true) => new(new Dictionary<string, object?>
    {
        ["item"] = new Dictionary<string, object?>
        {
            ["name"] = "Pump 42",
            ["status"] = "Active",
            ["cost"] = 1250.75m,
            ["isCritical"] = true,
            ["lines"] = withLines
                ? new List<object?>
                {
                    new Dictionary<string, object?> { ["code"] = "A-1", ["qty"] = 2m, ["group"] = "Mechanical" },
                    new Dictionary<string, object?> { ["code"] = "B-2", ["qty"] = 3.5m, ["group"] = "Electrical" },
                    new Dictionary<string, object?> { ["code"] = "A-2", ["qty"] = 1m, ["group"] = "Mechanical" },
                }
                : new List<object?>(),
        },
        ["meta"] = new Dictionary<string, object?>
        {
            ["reportTitle"] = "Smoke test",
            ["generatedAt"] = new DateTime(2026, 7, 10, 12, 0, 0, DateTimeKind.Utc),
            ["generatedAtLocal"] = "10-7-2026 14:00",
            ["timeZone"] = "Europe/Amsterdam",
        },
    });

    private const string AllElementTypes = """
    {
      "schemaVersion": 1, "key": "smoke", "version": "1.0.0",
      "title": "Smoke", "dataSource": "test",
      "page": { "size": "A4", "orientation": "portrait", "margin": 24 },
      "pageHeader": { "id": "hdr", "type": "row", "children": [
        { "id": "hdr-title", "type": "text", "weight": 3, "text": "{{ item.name }} report", "style": { "fontSize": 14, "bold": true } },
        { "id": "hdr-logo", "type": "image", "source": "tenantLogo", "weight": 1, "height": 24 }
      ]},
      "body": [
        { "id": "kv", "type": "keyValueGrid", "columns": 2, "pairs": [
          { "id": "kv-name", "label": { "en": "Name" }, "path": "item.name" },
          { "id": "kv-status", "label": "Status", "path": "item.status" },
          { "id": "kv-cost", "label": "Cost", "path": "item.cost", "format": "N2" },
          { "id": "kv-critical", "label": "Critical", "path": "item.isCritical" }
        ]},
        { "id": "divider", "type": "line", "thickness": 0.5, "color": "#888888" },
        { "id": "gap", "type": "spacer", "height": 10 },
        { "id": "visible-when-critical", "type": "text", "text": "CRITICAL ASSET", "visibleIf": "[item.isCritical] = true", "style": { "color": "#B00020", "bold": true } },
        { "id": "hidden-when-active", "type": "text", "text": "SHOULD NOT RENDER", "visibleIf": "[item.status] = 'Retired'" },
        { "id": "lines", "type": "table", "bind": "item.lines", "groupBy": "group",
          "emptyText": { "en": "No lines." },
          "columns": [
            { "id": "col-code", "header": { "en": "Code" }, "path": "code", "weight": 2 },
            { "id": "col-qty", "header": "Qty", "path": "qty", "format": "N2", "align": "right", "weight": 1 },
            { "id": "col-tpl", "header": "Combo", "template": "{{ code }} of {{ item.name }}", "weight": 2 }
          ],
          "groupTotals": [
            { "columnId": "col-code", "aggregate": "count", "label": { "en": "Lines:" } },
            { "columnId": "col-qty", "aggregate": "sum", "format": "N2" }
          ],
          "totals": [ { "columnId": "col-qty", "aggregate": "sum", "format": "N2" } ]
        },
        { "id": "nested", "type": "column", "spacing": 2, "children": [
          { "id": "nested-field", "type": "field", "path": "item.missingField", "emptyText": { "en": "n/a" } }
        ]}
      ],
      "pageFooter": { "id": "ftr", "type": "row", "children": [
        { "id": "ftr-meta", "type": "text", "weight": 2, "text": "{{ meta.reportTitle }}" },
        { "id": "ftr-page", "type": "pageNumber", "weight": 1, "template": "Page {page} of {total}", "style": { "align": "right" } }
      ]}
    }
    """;

    [Fact]
    public void Renders_every_element_type_to_a_pdf()
    {
        var model = ReportDefinitionParser.Parse(AllElementTypes);
        var bytes = RenderPdf(model, SampleData());

        AssertIsPdf(bytes);
    }

    [Fact]
    public void Renders_empty_collections_and_missing_fields_without_failing()
    {
        var model = ReportDefinitionParser.Parse(AllElementTypes);
        var bytes = RenderPdf(model, SampleData(withLines: false));

        AssertIsPdf(bytes);
    }

    [Fact]
    public void Renders_with_completely_empty_data_context()
    {
        var model = ReportDefinitionParser.Parse(AllElementTypes);
        var bytes = RenderPdf(model, ReportDataContext.Empty);

        AssertIsPdf(bytes);
    }

    [Fact]
    public void Definition_without_pageFooter_gets_the_default_print_stamp_footer()
    {
        // No pageFooter in the definition → the renderer emits the default footer
        // (print timestamp + time zone + page counter) instead of nothing.
        var model = ReportDefinitionParser.Parse("""
        {
          "schemaVersion": 1, "key": "smoke", "version": "1.0.0",
          "title": "Smoke", "dataSource": "test",
          "body": [ { "id": "a", "type": "text", "text": "content" } ]
        }
        """);

        AssertIsPdf(RenderPdf(model, SampleData()));
        // Missing meta must not break the fallback footer either.
        AssertIsPdf(RenderPdf(model, ReportDataContext.Empty));
    }

    [Fact]
    public void Renders_containers_with_half_width_pairing_and_nesting()
    {
        // Two visible half cards pair up; the hidden half card must not leave a hole; the odd
        // trailing half card renders alone; nested + untitled containers render as plain cards.
        var model = ReportDefinitionParser.Parse("""
        {
          "schemaVersion": 1, "key": "smoke", "version": "1.0.0",
          "title": "Smoke", "dataSource": "test",
          "body": [
            { "id": "card-a", "type": "container", "width": "half", "title": { "en": "General" },
              "children": [ { "id": "a-text", "type": "field", "path": "item.name" } ] },
            { "id": "card-hidden", "type": "container", "width": "half", "title": "Hidden",
              "visibleIf": "[item.status] = 'Retired'",
              "children": [ { "id": "h-text", "type": "text", "text": "never" } ] },
            { "id": "card-b", "type": "container", "width": "half", "title": "Details",
              "children": [ { "id": "b-text", "type": "field", "path": "item.status" } ] },
            { "id": "card-odd", "type": "container", "width": "half", "title": "Odd one out",
              "children": [ { "id": "o-text", "type": "text", "text": "half width, empty right slot" } ] },
            { "id": "card-full", "type": "container",
              "children": [
                { "id": "f-text", "type": "text", "text": "untitled full card" },
                { "id": "f-nested", "type": "container", "title": "Nested",
                  "children": [ { "id": "n-text", "type": "text", "text": "inner" } ] }
              ] }
          ]
        }
        """);

        var bytes = RenderPdf(model, SampleData());
        AssertIsPdf(bytes);
    }

    [Fact]
    public void Renders_a_markdown_field_and_a_markdown_keyValueGrid_pair_to_a_pdf()
    {
        // Issue #2168 — a markdown field and a markdown keyValueGrid pair render through the
        // ReportMarkdownText emitter without throwing.
        var model = ReportDefinitionParser.Parse("""
        {
          "schemaVersion": 1, "key": "smoke", "version": "1.0.0",
          "title": "Smoke", "dataSource": "test",
          "body": [
            { "id": "md-field", "type": "field", "path": "item.notes", "markdown": true,
              "emptyText": { "en": "No notes." } },
            { "id": "kv", "type": "keyValueGrid", "pairs": [
              { "id": "kv-notes", "label": "Notes", "path": "item.notes", "markdown": true }
            ]}
          ]
        }
        """);

        var data = new ReportDataContext(new Dictionary<string, object?>
        {
            ["item"] = new Dictionary<string, object?>
            {
                ["notes"] = "**Bold** and *italic*.\nLine two.\n\n- one\n- two\n\n[docs](https://example.com/docs)",
            },
        });

        var bytes = RenderPdf(model, data);

        AssertIsPdf(bytes);
    }

    [Fact]
    public void Markdown_field_with_empty_value_still_shows_emptyText()
    {
        var model = ReportDefinitionParser.Parse("""
        {
          "schemaVersion": 1, "key": "smoke", "version": "1.0.0",
          "title": "Smoke", "dataSource": "test",
          "body": [
            { "id": "md-field", "type": "field", "path": "item.missing", "markdown": true,
              "emptyText": { "en": "No notes." } }
          ]
        }
        """);

        var act = () => RenderPdf(model, ReportDataContext.Empty);

        act.Should().NotThrow();
        AssertIsPdf(act());
    }

    [Fact]
    public void Broken_scriban_template_degrades_to_placeholder_not_exception()
    {
        var model = ReportDefinitionParser.Parse("""
        {
          "schemaVersion": 1, "key": "smoke", "version": "1.0.0",
          "title": "Smoke", "dataSource": "test",
          "body": [ { "id": "bad", "type": "text", "text": "{{ item.name | no_such_filter_xyz }}" } ]
        }
        """);

        var act = () => RenderPdf(model, SampleData());
        act.Should().NotThrow();
    }

    // Issue #2151 — 1x1 red pixel PNG, real bytes (not just a magic-byte header) so the
    // renderer's Image() call actually decodes and draws it.
    private const string TenantLogoPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC";

    [Fact]
    public void Renders_the_tenant_logo_in_the_page_header_when_bytes_are_supplied()
    {
        var model = ReportDefinitionParser.Parse(AllElementTypes);
        var logoBytes = Convert.FromBase64String(TenantLogoPngBase64);

        var bytes = RenderPdf(model, SampleData(), logo: logoBytes);

        AssertIsPdf(bytes);
    }

    // Issue #2150 (reopen) — 400x20 grayscale PNG, aspect ratio 20:1. A wide logo in the
    // header's weight-1 cell used to DEMAND width = height x aspect (FitHeight on a fixed
    // Height), overflowing the cell: QuestPDF threw DocumentLayoutException at GeneratePdf
    // time and every print for the tenant 500'd. MaxHeight + FitArea must fit any aspect.
    private const string WideTenantLogoPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAZAAAAAUCAAAAACGgjRqAAAASklEQVR4nO3RMQ0AMAzAsKIrf0i9h2A5bASRMkvK/A7gZUiMITGGxBgSY0iMITGGxBgSY0iMITGGxBgSY0iMITGGxBgSY0iMITEHGoOL+fco+gUAAAAASUVORK5CYII=";

    // 20x400 portrait PNG — the tall counterpart for the no-height branch.
    private const string TallTenantLogoPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAABQAAAGQCAAAAACLtB+rAAAAMElEQVR4nO3IIQEAAAwCMNLRPxIF7m82ufQQKaWUUkoppZRSSimllFJKKaWUUsq/HAQni/mJPCkUAAAAAElFTkSuQmCC";

    [Fact]
    public void Renders_a_very_wide_tenant_logo_without_a_layout_exception()
    {
        var model = ReportDefinitionParser.Parse(AllElementTypes);
        var wideLogo = Convert.FromBase64String(WideTenantLogoPngBase64);

        var act = () => RenderPdf(model, SampleData(), logo: wideLogo);

        var bytes = act.Should().NotThrow(
            "a tenant's logo aspect ratio must never make reports unprintable (#2150)").Subject;
        AssertIsPdf(bytes);
        // The logo must actually land in the document — the renderer swallows image
        // composition errors, so NotThrow alone would stay green if the logo silently
        // stopped rendering (the #2151 feature dying unnoticed).
        var withoutLogo = RenderPdf(model, SampleData(), logo: null);
        bytes.Length.Should().BeGreaterThan(withoutLogo.Length,
            "the rendered PDF must embed the logo image, not just avoid crashing");
    }

    [Fact]
    public void Renders_a_tall_logo_without_a_layout_exception_when_the_definition_omits_height()
    {
        // A tenant overlay can strip/omit the image element's height; unconstrained,
        // FitArea fills the whole available header height and a portrait logo used to
        // overflow into the same DocumentLayoutException (#2150 reopen, review finding).
        // The renderer now applies a default cap when height is absent.
        var noHeight = AllElementTypes.Replace(", \"height\": 24", string.Empty);
        var model = ReportDefinitionParser.Parse(noHeight);
        var tallLogo = Convert.FromBase64String(TallTenantLogoPngBase64);

        var act = () => RenderPdf(model, SampleData(), logo: tallLogo);

        act.Should().NotThrow("a missing height on the logo element must not make reports unprintable (#2150)");
    }

    [Fact]
    public void Corrupt_tenant_logo_bytes_degrade_to_no_image_not_an_exception()
    {
        var model = ReportDefinitionParser.Parse(AllElementTypes);
        var corrupt = new byte[] { 1, 2, 3, 4 };

        var act = () => RenderPdf(model, SampleData(), logo: corrupt);

        act.Should().NotThrow();
    }

    [Fact]
    public void SegmentPageTemplate_preserves_literal_and_token_order()
    {
        ReportNodeBuilder.SegmentPageTemplate("Page {page} of {total}!")
            .Should().Equal("Page ", "{page}", " of ", "{total}", "!");
        ReportNodeBuilder.SegmentPageTemplate("{page}/{total}")
            .Should().Equal("{page}", "/", "{total}");
        ReportNodeBuilder.SegmentPageTemplate("no tokens")
            .Should().Equal("no tokens");
    }

    [Fact]
    public void Every_element_type_draws_its_content_and_visibleIf_hides_what_it_should()
    {
        var text = AllText(Record(ReportDefinitionParser.Parse(AllElementTypes), SampleData()));

        text.Should().Contain("Pump 42 report");
        text.Should().Contain("CRITICAL ASSET");
        text.Should().NotContain("SHOULD NOT RENDER");
        text.Should().Contain(["Name", "Pump 42", "Status", "Active", "1,250.75"]);
        text.Should().Contain("n/a", "a missing field shows its emptyText");
        text.Should().Contain("Smoke test", "the footer template renders");
    }

    [Fact]
    public void Tables_group_sort_subtotal_and_total()
    {
        var text = AllText(Record(ReportDefinitionParser.Parse(AllElementTypes), SampleData()));

        // Groups sort by key: Electrical before Mechanical; rows keep their order inside a group.
        var electrical = text.IndexOf("Electrical");
        var mechanical = text.IndexOf("Mechanical");
        electrical.Should().BeGreaterThan(-1);
        mechanical.Should().BeGreaterThan(electrical);
        text.IndexOf("A-1").Should().BeGreaterThan(mechanical);
        text.IndexOf("A-2").Should().BeGreaterThan(text.IndexOf("A-1"));

        text.Should().Contain("Lines: 2", "Mechanical's count subtotal");
        text.Should().Contain("Lines: 1", "Electrical's count subtotal");
        text.Should().Contain("6.50", "the grand total of 2 + 3.5 + 1");
        text.Should().Contain("A-1 of Pump 42", "a column template reads both the row and the root");
    }

    [Fact]
    public void An_empty_table_shows_its_emptyText()
    {
        AllText(Record(ReportDefinitionParser.Parse(AllElementTypes), SampleData(withLines: false)))
            .Should().Contain("No lines.");
    }

    [Fact]
    public void Page_counter_resolves_with_the_total()
    {
        var writer = Record(ReportDefinitionParser.Parse(AllElementTypes), SampleData());

        string.Concat(writer.Pages[0].Texts.Select(t => t.Text)).Should().Contain("Page 1 of 1");
    }

    [Fact]
    public void Default_footer_carries_title_stamp_and_counter()
    {
        var model = ReportDefinitionParser.Parse("""
        {
          "schemaVersion": 1, "key": "smoke", "version": "1.0.0",
          "title": "Smoke", "dataSource": "test",
          "body": [ { "id": "a", "type": "text", "text": "content" } ]
        }
        """);

        var text = AllText(Record(model, SampleData()));

        text.Should().Contain("Smoke test — 10-7-2026 14:00 (Europe/Amsterdam)");
        string.Concat(text).Should().EndWith("1 / 1");
    }

    [Fact]
    public void Half_cards_pair_side_by_side_skipping_hidden_ones_and_the_odd_one_keeps_half_width()
    {
        var model = ReportDefinitionParser.Parse("""
        {
          "schemaVersion": 1, "key": "smoke", "version": "1.0.0",
          "title": "Smoke", "dataSource": "test",
          "body": [
            { "id": "a", "type": "container", "width": "half", "title": "General", "children": [] },
            { "id": "h", "type": "container", "width": "half", "title": "Hidden", "visibleIf": "[item.status] = 'Retired'", "children": [] },
            { "id": "b", "type": "container", "width": "half", "title": "Details", "children": [] },
            { "id": "c", "type": "container", "width": "half", "title": "Odd", "children": [] }
          ]
        }
        """);

        var texts = Record(model, SampleData()).Pages[0].Texts.ToList();
        var general = texts.Single(t => t.Text == "General");
        var details = texts.Single(t => t.Text == "Details");
        var odd = texts.Single(t => t.Text == "Odd");

        details.Y.Should().Be(general.Y, "the two visible half cards share a row");
        details.X.Should().BeGreaterThan(general.X + 200, "the right card starts past the middle of the page");
        odd.Y.Should().BeGreaterThan(general.Y);
        odd.X.Should().Be(general.X, "the odd card stays in the left half");
        texts.Should().NotContain(t => t.Text == "Hidden");
    }

    [Fact]
    public void Markdown_renders_styles_lists_and_https_links_only()
    {
        var model = ReportDefinitionParser.Parse("""
        {
          "schemaVersion": 1, "key": "smoke", "version": "1.0.0",
          "title": "Smoke", "dataSource": "test",
          "body": [ { "id": "md", "type": "field", "path": "item.notes", "markdown": true } ]
        }
        """);
        var data = new ReportDataContext(new Dictionary<string, object?>
        {
            ["item"] = new Dictionary<string, object?>
            {
                ["notes"] = "**Bold** text\n\n- one\n- two\n\n[docs](https://example.com/docs) [bad](javascript:alert(1))",
            },
        });

        var page = Record(model, data).Pages[0];

        page.Texts.Select(t => t.Text).Should().Contain(["Bold", "•  one", "•  two", "docs"]);
        page.Ops.Where(o => o.Kind == "link").Select(o => o.Text).Should().Equal("https://example.com/docs");
        page.Texts.Should().NotContain(t => t.Text!.Contains("**"));
    }

    [Fact]
    public void A_wide_logo_is_drawn_inside_its_header_cell()
    {
        var page = Record(ReportDefinitionParser.Parse(AllElementTypes), SampleData(), logo: Convert.FromBase64String(WideTenantLogoPngBase64)).Pages[0];

        var image = page.Ops.Single(o => o.Kind == "image");
        image.Height.Should().BeLessThanOrEqualTo(24);
        (image.X + image.Width).Should().BeApproximately(595 - 24, 0.01, "right-aligned to the content edge");
    }

    [Fact]
    public void Five_thousand_row_table_renders_every_row()
    {
        var model = ReportDefinitionParser.Parse("""
        {
          "schemaVersion": 1, "key": "big", "version": "1.0.0",
          "title": "Big", "dataSource": "test",
          "body": [ { "id": "t", "type": "table", "bind": "rows",
            "columns": [ { "id": "n", "header": "N", "path": "n" }, { "id": "d", "header": "Description", "path": "d", "weight": 4 } ],
            "totals": [ { "columnId": "n", "aggregate": "count" } ] } ]
        }
        """);
        var rows = Enumerable.Range(1, 5000)
            .Select(i => (object?)new Dictionary<string, object?> { ["n"] = i, ["d"] = $"Row number {i} with some description text" })
            .ToList();
        var data = new ReportDataContext(new Dictionary<string, object?> { ["rows"] = rows });

        var writer = Record(model, data);

        writer.Pages.Should().HaveCountGreaterThan(50);
        writer.Pages.Should().OnlyContain(p => p.Texts.Any(t => t.Text == "Description"), "the header repeats on every page");
        AllText(writer).Count(t => t.StartsWith("Row number ", StringComparison.Ordinal)).Should().Be(5000);
        AssertIsPdf(RenderPdf(model, data));
    }

    [Fact]
    public void Deeply_nested_containers_render()
    {
        // Built directly: the parser caps JSON depth at 64 (about 30 containers), and the
        // renderer should not rely on that to stay safe.
        ReportElement element = new TextElement { Id = "leaf", Text = new LocalizedText("deep") };
        for (var i = 0; i < 200; i++)
        {
            element = new ContainerElement { Id = $"c{i}", Children = [element] };
        }

        var model = new ReportDocumentModel
        {
            Key = "deep",
            Version = "1.0.0",
            Title = new LocalizedText("Deep"),
            DataSource = "test",
            Body = [element],
        };

        var act = () => RenderPdf(model, ReportDataContext.Empty);

        AssertIsPdf(act.Should().NotThrow().Subject);
    }

    [Fact]
    public void A_card_longer_than_a_page_splits_across_pages_with_its_border_on_each()
    {
        var model = ReportDefinitionParser.Parse("""
        {
          "schemaVersion": 1, "key": "long", "version": "1.0.0", "title": "Long", "dataSource": "test",
          "body": [ { "id": "card", "type": "container", "title": "Notes",
            "children": [ { "id": "f", "type": "field", "path": "notes" } ] } ]
        }
        """);
        var data = new ReportDataContext(new Dictionary<string, object?>
        {
            ["notes"] = string.Join("\n", Enumerable.Range(1, 400).Select(i => $"Line {i}")),
        });

        var writer = Record(model, data);

        writer.Pages.Should().HaveCountGreaterThan(3);
        AllText(writer).Count(t => t.StartsWith("Line ", StringComparison.Ordinal)).Should().Be(400, "nothing is lost at a page break");
        writer.Pages.Should().OnlyContain(p => p.Rects.Count(r => r.Color == Drawing.PdfColor.GreyMedium) >= 4, "the card's border is drawn on every fragment");
    }

    [Fact]
    public void A_spacer_taller_than_the_page_is_clipped_and_the_render_completes()
    {
        var model = ReportDefinitionParser.Parse("""
        {
          "schemaVersion": 1, "key": "tall", "version": "1.0.0", "title": "Tall", "dataSource": "test",
          "body": [ { "id": "before", "type": "text", "text": "before" },
                    { "id": "s", "type": "spacer", "height": 5000 },
                    { "id": "after", "type": "text", "text": "after" } ]
        }
        """);

        var act = () => RenderPdf(model, ReportDataContext.Empty);

        AssertIsPdf(act.Should().NotThrow().Subject);
    }

    [Fact]
    public void A_portrait_logo_in_a_constrained_header_cell_stays_inside_it()
    {
        var noHeight = AllElementTypes.Replace(", \"height\": 24", string.Empty);
        var page = Record(ReportDefinitionParser.Parse(noHeight), SampleData(), logo: Convert.FromBase64String(TallTenantLogoPngBase64)).Pages[0];

        var image = page.Ops.Single(o => o.Kind == "image");
        image.Height.Should().BeApproximately(ReportNodeBuilder.DefaultImageHeightCap, 0.01, "the default cap applies when height is omitted");
        image.Width.Should().BeLessThan(image.Height);
    }

    [Fact]
    public void Letter_landscape_uses_the_incumbent_page_size()
    {
        var geometry = PdfReportRenderer.ResolveGeometry(new ReportPageSetup { Size = "Letter", Orientation = "landscape", Margin = 30 });

        geometry.Should().Be(new Layout.PageGeometry(792, 612, 30));
        PdfReportRenderer.ResolveGeometry(new ReportPageSetup()).Should().Be(new Layout.PageGeometry(595, 842, 24));
    }

    private static void AssertIsPdf(byte[] bytes)
    {
        bytes.Should().NotBeNullOrEmpty();
        System.Text.Encoding.ASCII.GetString(bytes, 0, 4).Should().Be("%PDF");
    }
}
