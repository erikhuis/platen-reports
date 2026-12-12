using PlatenReports.Model;
using PlatenReports.Pdf.Drawing;
using PlatenReports.Pdf.Layout;

namespace PlatenReports.Pdf;

/// <summary>
/// Builds a bound table: header (repeating or not), optional groups with subtotal rows, and a
/// grand-total row. Rules and shading match the incumbent renderer.
/// </summary>
internal sealed class ReportTableBuilder(ReportNodeBuilder owner, TableElement table, IReadOnlyDictionary<string, object?> scope)
{
    private const double CellPaddingVertical = 2;

    public LayoutNode Build()
    {
        var context = owner.Context;
        var root = owner.Root;
        var bound = ReportPathBinder.Resolve(scope, root, table.Bind);
        var items = (bound as IEnumerable<object?>)?.OfType<IReadOnlyDictionary<string, object?>>().ToList() ?? [];

        if (items.Count == 0)
        {
            var emptyText = table.EmptyText?.Resolve(context.Locale) ?? string.Empty;
            return emptyText.Length == 0
                ? EmptyNode.Instance
                : owner.Text(emptyText, owner.BaseStyle.WithItalic().WithColor(PdfColor.GreyDarken1), null);
        }

        if (table.Columns.Count == 0)
        {
            return EmptyNode.Instance;
        }

        var columns = table.Columns
            .Select(c => c.Width is { } width ? new TableColumn(ConstantWidth: width) : new TableColumn(Weight: c.Weight ?? 1))
            .ToList();

        var header = HeaderRow();
        var rows = new List<IReadOnlyList<TableCell>>();
        if (!table.RepeatHeader)
        {
            rows.Add(header);
        }

        if (table.GroupBy is { } groupBy)
        {
            var groups = items
                .GroupBy(item => ReportPathBinder.Format(ReportPathBinder.Resolve(item, root, groupBy), null, owner.Culture, context.TimeZone))
                .OrderBy(g => g.Key, StringComparer.Create(owner.Culture, ignoreCase: true));

            foreach (var group in groups)
            {
                var label = owner.Text(group.Key.Length == 0 ? "—" : group.Key, owner.BaseStyle.WithSemiBold(), null);
                rows.Add([new TableCell(new BackgroundNode(new PaddingNode(label, 2, CellPaddingVertical, 0, CellPaddingVertical), PdfColor.GreyLighten3), table.Columns.Count)]);

                var groupItems = group.ToList();
                rows.AddRange(groupItems.Select(BodyRow));
                if (table.GroupTotals.Count > 0)
                {
                    rows.Add(TotalsRow(groupItems, table.GroupTotals, grand: false));
                }
            }
        }
        else
        {
            rows.AddRange(items.Select(BodyRow));
        }

        if (table.Totals.Count > 0)
        {
            rows.Add(TotalsRow(items, table.Totals, grand: true));
        }

        return new TableNode(columns, table.RepeatHeader ? header : null, rows);
    }

    private IReadOnlyList<TableCell> HeaderRow() => table.Columns
        .Select(column => new TableCell(new BorderNode(
            Padded(owner.Text(column.Header.Resolve(owner.Context.Locale), owner.BaseStyle.WithSemiBold(), column.Align)),
            new Edges(0, 0, 0, 0.8), PdfColor.GreyDarken2)))
        .ToList();

    private IReadOnlyList<TableCell> BodyRow(IReadOnlyDictionary<string, object?> item) => table.Columns
        .Select(column => new TableCell(new BorderNode(
            Padded(owner.Text(CellText(column, item), owner.BaseStyle, column.Align)),
            new Edges(0, 0, 0, 0.4), PdfColor.GreyLighten2)))
        .ToList();

    /// <summary>
    /// Aggregate row shared by group subtotals and the grand total: one cell per column, filled
    /// where a total targets that column's id.
    /// </summary>
    private IReadOnlyList<TableCell> TotalsRow(
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, IReadOnlyList<TableTotalDefinition> totals, bool grand)
    {
        var cells = new List<TableCell>(table.Columns.Count);
        foreach (var column in table.Columns)
        {
            var total = totals.FirstOrDefault(x => x.ColumnId == column.Id);
            LayoutNode content = EmptyNode.Instance;
            if (total is not null)
            {
                var text = total.Aggregate == "count"
                    ? rows.Count.ToString(owner.Culture)
                    : ReportPathBinder.Format(SumColumn(rows, column), total.Format, owner.Culture, owner.Context.TimeZone);
                if (total.Label is not null)
                {
                    text = $"{total.Label.Resolve(owner.Context.Locale)} {text}";
                }

                content = owner.Text(text, owner.BaseStyle.WithSemiBold(), column.Align);
            }

            var cell = Padded(content);
            cells.Add(new TableCell(grand
                ? new BorderNode(cell, new Edges(0, 0.8, 0, 0), PdfColor.GreyDarken2)
                : new BackgroundNode(new BorderNode(cell, new Edges(0, 0, 0, 0.4), PdfColor.GreyLighten2), PdfColor.GreyLighten4)));
        }

        return cells;
    }

    private static PaddingNode Padded(LayoutNode content) => new(content, 0, CellPaddingVertical, 0, CellPaddingVertical);

    private decimal SumColumn(IReadOnlyList<IReadOnlyDictionary<string, object?>> items, TableColumnDefinition column)
    {
        decimal sum = 0;
        foreach (var item in items)
        {
            var value = column.Path is null ? null : ReportPathBinder.Resolve(item, owner.Root, column.Path);
            if (value is null)
            {
                continue;
            }

            try
            {
                sum += Convert.ToDecimal(value, owner.Culture);
            }
            catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException)
            {
                // Non-numeric cell in a summed column: skip rather than fail the report.
            }
        }

        return sum;
    }

    private string CellText(TableColumnDefinition column, IReadOnlyDictionary<string, object?> item)
    {
        if (column.Template is not null)
        {
            return ReportTextRenderer.Render(column.Template.Resolve(owner.Context.Locale), item, owner.Root, owner.Culture, owner.Options);
        }

        var value = ReportPathBinder.Resolve(item, owner.Root, column.Path ?? string.Empty);
        return ReportPathBinder.Format(value, column.Format, owner.Culture, owner.Context.TimeZone);
    }
}
