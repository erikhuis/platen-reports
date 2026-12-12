using System.Globalization;
using System.Net;
using System.Text;
using PlatenReports.Model;

namespace PlatenReports.Samples.Sqlite;

/// <summary>
/// A deliberately small HTML renderer, so the sample runs before <c>PlatenReports.Pdf</c> ships.
/// </summary>
/// <remarks>
/// It exists to show the data path end to end — definition, SQL, data tree, bound output — not
/// to be a layout engine. Rows and columns become flex boxes; tables, key/value grids, text and
/// fields render; images and page numbers are skipped. Swap in the PDF renderer when it lands.
/// </remarks>
internal sealed class SampleHtmlRenderer(IReportConditionEvaluator conditions) : IReportRenderer
{
    public string ContentType => "text/html; charset=utf-8";

    public string FileExtension => "html";

    public byte[] Render(ReportDocumentModel document, ReportRenderContext context)
    {
        var culture = CultureInfo.GetCultureInfo(context.Locale);
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>")
            .Append(Encode(document.Title.Resolve(context.Locale)))
            .Append("</title><style>")
            .Append("body{font:14px system-ui,sans-serif;margin:2rem;max-width:60rem}")
            .Append(".row{display:flex;gap:1rem}.col{display:flex;flex-direction:column;gap:.25rem;flex:1}")
            .Append("table{border-collapse:collapse;width:100%}th,td{border-bottom:1px solid #ddd;padding:.3rem .5rem;text-align:left}")
            .Append("dl{display:grid;grid-template-columns:max-content 1fr;gap:.2rem 1rem}dt{color:#666}")
            .Append("fieldset{border:1px solid #ccc;margin:0 0 1rem}")
            .Append("</style></head><body>");

        var renderer = new Writer(html, context, culture, conditions);
        foreach (var element in document.Body)
        {
            renderer.Element(element, context.Data.Root);
        }

        html.Append("</body></html>");
        return Encoding.UTF8.GetBytes(html.ToString());
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    private sealed class Writer(
        StringBuilder html, ReportRenderContext context, CultureInfo culture, IReportConditionEvaluator conditions)
    {
        private IReadOnlyDictionary<string, object?> Root => context.Data.Root;

        public void Element(ReportElement element, IReadOnlyDictionary<string, object?> scope)
        {
            if (element.VisibleIf is { } condition
                && !conditions.Evaluate(condition, ReportPathBinder.FlattenForConditions(scope)).Visible)
            {
                return;
            }

            switch (element)
            {
                case TextElement text:
                    html.Append("<p>").Append(Encode(Template(text.Text, scope))).Append("</p>");
                    break;
                case FieldElement field:
                    var value = Value(field.Path, field.Format, scope);
                    html.Append("<p>")
                        .Append(Encode(value.Length > 0 ? value : field.EmptyText?.Resolve(context.Locale) ?? string.Empty))
                        .Append("</p>");
                    break;
                case RowElement row:
                    Children("row", row.Children, scope);
                    break;
                case ColumnElement column:
                    Children("col", column.Children, scope);
                    break;
                case ContainerElement container:
                    html.Append("<fieldset>");
                    if (container.Title is { } title)
                    {
                        html.Append("<legend>").Append(Encode(title.Resolve(context.Locale))).Append("</legend>");
                    }

                    Children("col", container.Children, scope);
                    html.Append("</fieldset>");
                    break;
                case KeyValueGridElement grid:
                    html.Append("<dl>");
                    foreach (var pair in grid.Pairs)
                    {
                        var text = pair.Template is { } t ? Template(t, scope) : Value(pair.Path!, pair.Format, scope);
                        html.Append("<dt>").Append(Encode(pair.Label.Resolve(context.Locale))).Append("</dt><dd>")
                            .Append(Encode(text)).Append("</dd>");
                    }

                    html.Append("</dl>");
                    break;
                case TableElement table:
                    Table(table, scope);
                    break;
                case SpacerElement spacer:
                    html.Append("<div style=\"height:").Append(spacer.Height.ToString(CultureInfo.InvariantCulture)).Append("px\"></div>");
                    break;
                case LineElement:
                    html.Append("<hr>");
                    break;
            }
        }

        private void Children(string css, IReadOnlyList<ReportElement> children, IReadOnlyDictionary<string, object?> scope)
        {
            html.Append("<div class=\"").Append(css).Append("\">");
            foreach (var child in children)
            {
                Element(child, scope);
            }

            html.Append("</div>");
        }

        private void Table(TableElement table, IReadOnlyDictionary<string, object?> scope)
        {
            // The binder's contract: a List<object?> of Dictionary<string, object?>. Anything else is empty.
            var rows = ReportPathBinder.Resolve(scope, Root, table.Bind) is List<object?> list
                ? list.OfType<IReadOnlyDictionary<string, object?>>().ToList()
                : [];
            if (rows.Count == 0)
            {
                html.Append("<p><em>").Append(Encode(table.EmptyText?.Resolve(context.Locale) ?? "—")).Append("</em></p>");
                return;
            }

            html.Append("<table><thead><tr>");
            foreach (var column in table.Columns)
            {
                html.Append("<th>").Append(Encode(column.Header.Resolve(context.Locale))).Append("</th>");
            }

            html.Append("</tr></thead><tbody>");
            foreach (var row in rows)
            {
                html.Append("<tr>");
                foreach (var column in table.Columns)
                {
                    var text = column.Template is { } t ? Template(t, row) : Value(column.Path!, column.Format, row);
                    html.Append(column.Align is "right" ? "<td style=\"text-align:right\">" : "<td>")
                        .Append(Encode(text)).Append("</td>");
                }

                html.Append("</tr>");
            }

            html.Append("</tbody></table>");
        }

        private string Value(string path, string? format, IReadOnlyDictionary<string, object?> scope) =>
            ReportPathBinder.Format(ReportPathBinder.Resolve(scope, Root, path), format, culture, context.TimeZone);

        private string Template(LocalizedText template, IReadOnlyDictionary<string, object?> scope) =>
            ReportTextRenderer.Render(template.Resolve(context.Locale), scope, Root, culture);
    }
}

/// <summary>Customisation overlays, kept in memory: a real host stores them in its database.</summary>
internal sealed class InMemoryOverlayStore(TimeProvider? clock = null) : IReportOverlayStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ReportOverlayRecord> _overlays =
        new(StringComparer.OrdinalIgnoreCase);

    public Task<ReportOverlayRecord?> GetAsync(string reportKey, CancellationToken ct = default) =>
        Task.FromResult(_overlays.GetValueOrDefault(reportKey));

    public Task<IReadOnlyList<ReportOverlayRecord>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ReportOverlayRecord>>([.. _overlays.Values]);

    public Task<ReportOverlayRecord> UpsertAsync(
        string reportKey, string overlayJson, string? baseVersion, bool isEnabled, CancellationToken ct = default)
    {
        var record = new ReportOverlayRecord(
            reportKey, overlayJson, baseVersion, isEnabled, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
        _overlays[reportKey] = record;
        return Task.FromResult(record);
    }

    public Task<bool> DeleteAsync(string reportKey, CancellationToken ct = default) =>
        Task.FromResult(_overlays.TryRemove(reportKey, out _));
}

/// <summary>The sample has no logo or other images.</summary>
internal sealed class NoAssets : IReportAssetProvider
{
    public ValueTask<ReportAsset?> GetAsync(string source, CancellationToken ct = default) => ValueTask.FromResult<ReportAsset?>(null);
}
