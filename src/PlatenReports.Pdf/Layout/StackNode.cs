namespace PlatenReports.Pdf.Layout;

/// <summary>
/// Children one below the other with <paramref name="spacing"/> between them, breaking across
/// pages between children or, when a child can split, inside it.
/// </summary>
internal sealed class StackNode(IReadOnlyList<LayoutNode> children, double spacing) : LayoutNode
{
    public IReadOnlyList<LayoutNode> Children { get; } = children;

    public override LayoutResult Layout(double width, double availableHeight)
    {
        var placed = new List<(LayoutResult Result, double Offset)>();
        var used = 0d;

        for (var i = 0; i < Children.Count; i++)
        {
            var gap = placed.Count > 0 ? spacing : 0;
            var room = availableHeight - used - gap;
            if (room < -Epsilon)
            {
                return Split(placed, used, i, replacement: null);
            }

            var result = Children[i].Layout(width, Math.Max(0, room));
            switch (result.Status)
            {
                case LayoutStatus.Wrap:
                    return placed.Count == 0 ? LayoutResult.Wrap : Split(placed, used, i, replacement: null);

                case LayoutStatus.Partial:
                    placed.Add((result, used + gap));
                    used += gap + result.Height;
                    return Split(placed, used, i, replacement: result.Remainder);

                default:
                    // A zero-height child (an absent image, an empty field) takes no gap either,
                    // so it never leaves a visible hole.
                    if (result.Height <= Epsilon)
                    {
                        continue;
                    }

                    placed.Add((result, used + gap));
                    used += gap + result.Height;
                    break;
            }
        }

        return LayoutResult.Full(used, PaintAll(placed));
    }

    private LayoutResult Split(
        List<(LayoutResult Result, double Offset)> placed, double used, int index, LayoutNode? replacement)
    {
        var rest = new List<LayoutNode>(Children.Count - index);
        rest.Add(replacement ?? Children[index]);
        for (var i = index + 1; i < Children.Count; i++)
        {
            rest.Add(Children[i]);
        }

        return LayoutResult.Partial(used, PaintAll(placed), new StackNode(rest, spacing));
    }

    private static Painter PaintAll(List<(LayoutResult Result, double Offset)> placed) => (canvas, context, box) =>
    {
        foreach (var (result, offset) in placed)
        {
            result.Paint(canvas, context, new Box(box.X, box.Y + offset, box.Width, result.Height));
        }
    };
}
