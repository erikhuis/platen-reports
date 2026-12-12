using PlatenReports.Pdf.Drawing;

namespace PlatenReports.Pdf.Layout;

/// <summary>The rectangle a node was given to paint into. Points, page coordinates, y down.</summary>
internal readonly record struct Box(double X, double Y, double Width, double Height);

/// <summary>What is known only once every page has been laid out — the second pass.</summary>
internal readonly record struct PaintContext(int PageNumber, int TotalPages);

/// <summary>Paints one laid-out fragment into the box its parent allotted.</summary>
/// <remarks>
/// The box can be taller than the fragment's measured height: a stretched row item (the
/// equal-height card pair) or a table cell is painted at the height of its row.
/// </remarks>
internal delegate void Painter(IPdfCanvas canvas, PaintContext context, Box box);

/// <summary>How much of a node fitted in the space offered.</summary>
internal enum LayoutStatus
{
    /// <summary>All of it fitted.</summary>
    Full,

    /// <summary>Some of it fitted; <see cref="LayoutResult.Remainder"/> continues on the next page.</summary>
    Partial,

    /// <summary>None of it fitted; retry the whole node on the next page.</summary>
    Wrap,
}

/// <summary>The outcome of laying a node out in a given space.</summary>
internal sealed class LayoutResult
{
    private static readonly Painter _noPaint = static (_, _, _) => { };

    private LayoutResult(LayoutStatus status, double height, Painter paint, LayoutNode? remainder)
    {
        Status = status;
        Height = height;
        Paint = paint;
        Remainder = remainder;
    }

    public static LayoutResult Wrap { get; } = new(LayoutStatus.Wrap, 0, _noPaint, null);

    public LayoutStatus Status { get; }

    /// <summary>Height consumed by what fitted, in points.</summary>
    public double Height { get; }

    public Painter Paint { get; }

    /// <summary>What is left to lay out on the next page; set only for <see cref="LayoutStatus.Partial"/>.</summary>
    public LayoutNode? Remainder { get; }

    public static LayoutResult Full(double height, Painter paint) => new(LayoutStatus.Full, height, paint, null);

    public static LayoutResult Empty { get; } = new(LayoutStatus.Full, 0, _noPaint, null);

    public static LayoutResult Partial(double height, Painter paint, LayoutNode remainder) =>
        new(LayoutStatus.Partial, height, paint, remainder);
}

/// <summary>
/// A piece of laid-out-able content. Nodes are immutable: laying one out never changes it, and a
/// page break hands back a fresh <see cref="LayoutResult.Remainder"/> node rather than advancing
/// a cursor. That keeps the two passes (layout, then paint with the page total) independent.
/// </summary>
internal abstract class LayoutNode
{
    /// <summary>Tolerance for floating-point comparisons of lengths, in points.</summary>
    public const double Epsilon = 1e-4;

    /// <summary>Lays the node out in a column <paramref name="width"/> wide with
    /// <paramref name="availableHeight"/> left on the page (possibly infinite).</summary>
    public abstract LayoutResult Layout(double width, double availableHeight);
}

/// <summary>Takes no space and draws nothing — an absent image, an empty row slot.</summary>
internal sealed class EmptyNode : LayoutNode
{
    public static EmptyNode Instance { get; } = new();

    private EmptyNode()
    {
    }

    public override LayoutResult Layout(double width, double availableHeight) => LayoutResult.Empty;
}
