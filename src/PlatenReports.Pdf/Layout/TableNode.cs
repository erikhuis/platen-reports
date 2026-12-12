namespace PlatenReports.Pdf.Layout;

/// <summary>A table column: a fixed width in points, or a share of what is left by weight.</summary>
internal sealed record TableColumn(double? ConstantWidth = null, double Weight = 1);

/// <summary>One cell; <paramref name="ColumnSpan"/> columns wide.</summary>
internal sealed record TableCell(LayoutNode Node, int ColumnSpan = 1);

/// <summary>
/// Rows of cells on shared columns, with an optional header repeated at the top of every page
/// the table spans.
/// </summary>
/// <remarks>
/// <para><b>Rows break as units.</b> A row that does not fit moves to the next page whole. Only a
/// row that is the first on its page and still does not fit splits inside its cells — the
/// alternative is a row taller than a page that can never be placed.</para>
/// <para>Cells in a row paint at the row's height, so a cell border or background spans the row.</para>
/// <para>A header never strands: if no body row fits beneath it, the whole table moves on.</para>
/// </remarks>
internal sealed class TableNode : LayoutNode
{
    private readonly IReadOnlyList<TableColumn> _columns;
    private readonly IReadOnlyList<TableCell>? _header;
    private readonly IReadOnlyList<IReadOnlyList<TableCell>> _rows;
    private readonly int _start;
    private readonly LayoutNode? _pending;

    public TableNode(
        IReadOnlyList<TableColumn> columns,
        IReadOnlyList<TableCell>? repeatingHeader,
        IReadOnlyList<IReadOnlyList<TableCell>> rows)
        : this(columns, repeatingHeader, rows, 0, null)
    {
    }

    private TableNode(
        IReadOnlyList<TableColumn> columns,
        IReadOnlyList<TableCell>? header,
        IReadOnlyList<IReadOnlyList<TableCell>> rows,
        int start,
        LayoutNode? pending)
    {
        _columns = columns;
        _header = header;
        _rows = rows;
        _start = start;
        _pending = pending;
    }

    public override LayoutResult Layout(double width, double availableHeight)
    {
        if (_columns.Count == 0 || (_start >= _rows.Count && _pending is null))
        {
            return LayoutResult.Empty;
        }

        var columnWidths = RowNode.ResolveWidths(
            _columns.Select(c => new RowItem(EmptyNode.Instance, c.ConstantWidth, c.Weight)).ToList(), width, spacing: 0);

        var placed = new List<(LayoutResult Result, double Offset)>();
        var used = 0d;

        if (_header is not null)
        {
            var header = BuildRow(_header, columnWidths).Layout(width, availableHeight);
            if (header.Status != LayoutStatus.Full)
            {
                return LayoutResult.Wrap;
            }

            placed.Add((header, 0));
            used = header.Height;
        }

        var bodyPlaced = 0;
        for (var index = _start; index < _rows.Count; index++)
        {
            var row = index == _start && _pending is not null ? _pending : BuildRow(_rows[index], columnWidths);
            var result = row.Layout(width, Math.Max(0, availableHeight - used));

            var accept = result.Status == LayoutStatus.Full
                || (result.Status == LayoutStatus.Partial && bodyPlaced == 0);
            if (!accept)
            {
                return bodyPlaced == 0
                    ? LayoutResult.Wrap
                    : LayoutResult.Partial(used, PaintAll(placed), With(index, pending: index == _start ? _pending : null));
            }

            placed.Add((result, used));
            used += result.Height;
            bodyPlaced++;

            if (result.Status == LayoutStatus.Partial)
            {
                return LayoutResult.Partial(used, PaintAll(placed), With(index, result.Remainder));
            }
        }

        return LayoutResult.Full(used, PaintAll(placed));
    }

    private TableNode With(int start, LayoutNode? pending) => new(_columns, _header, _rows, start, pending);

    /// <summary>A row is a <see cref="RowNode"/> of fixed-width, stretched cells.</summary>
    private static RowNode BuildRow(IReadOnlyList<TableCell> cells, double[] columnWidths)
    {
        var items = new List<RowItem>(cells.Count);
        var column = 0;
        foreach (var cell in cells)
        {
            var span = Math.Clamp(cell.ColumnSpan, 1, Math.Max(1, columnWidths.Length - column));
            var cellWidth = 0d;
            for (var i = column; i < column + span && i < columnWidths.Length; i++)
            {
                cellWidth += columnWidths[i];
            }

            items.Add(new RowItem(cell.Node, ConstantWidth: cellWidth, Stretch: true));
            column += span;
        }

        return new RowNode(items, spacing: 0);
    }

    private static Painter PaintAll(List<(LayoutResult Result, double Offset)> placed) => (canvas, context, box) =>
    {
        foreach (var (result, offset) in placed)
        {
            result.Paint(canvas, context, new Box(box.X, box.Y + offset, box.Width, result.Height));
        }
    };
}
