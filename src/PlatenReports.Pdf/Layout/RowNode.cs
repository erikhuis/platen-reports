namespace PlatenReports.Pdf.Layout;

/// <summary>One cell of a <see cref="RowNode"/>.</summary>
/// <param name="Node">The content.</param>
/// <param name="ConstantWidth">A fixed width in points; when null the item shares the rest by <paramref name="Weight"/>.</param>
/// <param name="Weight">Relative share of the width left after constant items and spacing.</param>
/// <param name="Stretch">Paint at the row's full height, so neighbouring cards line up.</param>
internal sealed record RowItem(LayoutNode Node, double? ConstantWidth = null, double Weight = 1, bool Stretch = false);

/// <summary>
/// Items side by side. Constant items take their width; the rest is divided by weight. The row
/// is as tall as its tallest item. It splits across pages only when an item splits; items that
/// finished on this page leave an empty slot on the next.
/// </summary>
internal sealed class RowNode(IReadOnlyList<RowItem> items, double spacing) : LayoutNode
{
    public IReadOnlyList<RowItem> Items { get; } = items;

    public static double[] ResolveWidths(IReadOnlyList<RowItem> items, double width, double spacing)
    {
        var widths = new double[items.Count];
        var constant = 0d;
        var weights = 0d;
        foreach (var item in items)
        {
            if (item.ConstantWidth is { } fixedWidth)
            {
                constant += Math.Max(0, fixedWidth);
            }
            else
            {
                weights += Math.Max(0, item.Weight);
            }
        }

        var share = Math.Max(0, width - constant - (spacing * Math.Max(0, items.Count - 1)));
        for (var i = 0; i < items.Count; i++)
        {
            widths[i] = items[i].ConstantWidth is { } fixedWidth
                ? Math.Max(0, fixedWidth)
                : weights > 0 ? share * Math.Max(0, items[i].Weight) / weights : 0;
        }

        return widths;
    }

    public override LayoutResult Layout(double width, double availableHeight)
    {
        if (Items.Count == 0)
        {
            return LayoutResult.Empty;
        }

        var widths = ResolveWidths(Items, width, spacing);
        var results = new LayoutResult[Items.Count];
        var height = 0d;
        var partial = false;

        for (var i = 0; i < Items.Count; i++)
        {
            var result = Items[i].Node.Layout(widths[i], availableHeight);
            if (result.Status == LayoutStatus.Wrap)
            {
                return LayoutResult.Wrap;
            }

            partial |= result.Status == LayoutStatus.Partial;
            height = Math.Max(height, result.Height);
            results[i] = result;
        }

        var rowHeight = height;
        Painter paint = (canvas, context, box) =>
        {
            var x = box.X;
            for (var i = 0; i < results.Length; i++)
            {
                var itemHeight = Items[i].Stretch ? Math.Max(rowHeight, box.Height) : results[i].Height;
                results[i].Paint(canvas, context, new Box(x, box.Y, widths[i], itemHeight));
                x += widths[i] + spacing;
            }
        };

        if (!partial)
        {
            return LayoutResult.Full(height, paint);
        }

        var rest = new RowItem[Items.Count];
        for (var i = 0; i < Items.Count; i++)
        {
            rest[i] = Items[i] with { Node = results[i].Remainder ?? EmptyNode.Instance };
        }

        return LayoutResult.Partial(height, paint, new RowNode(rest, spacing));
    }
}
