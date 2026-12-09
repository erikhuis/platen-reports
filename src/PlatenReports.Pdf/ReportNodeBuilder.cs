using System.Globalization;
using Microsoft.Extensions.Logging;
using PlatenReports.Model;
using PlatenReports.Pdf.Backend;
using PlatenReports.Pdf.Drawing;
using PlatenReports.Pdf.Layout;

namespace PlatenReports.Pdf;

/// <summary>
/// Turns a report's element tree into layout nodes, for one render. Templates, bindings,
/// formatting and visibility are all resolved here; the layout engine sees only text, boxes
/// and images.
/// </summary>
internal sealed class ReportNodeBuilder : IDisposable
{
    /// <summary>
    /// Height cap (pt) for an image element whose definition omits <c>height</c>, matching the
    /// 30pt every shipped definition declares. Uncapped, a portrait logo would take the whole
    /// header (#2150 reopen).
    /// </summary>
    internal const double DefaultImageHeightCap = 30;

    private const double RowSpacing = 6;
    private const double DefaultStackSpacing = 4;

    private readonly ReportDocumentModel _document;
    private readonly ReportRenderContext _context;
    private readonly ITextMeasurer _measurer;
    private readonly IReportConditionEvaluator _conditions;
    private readonly ReportingOptions _options;
    private readonly ILogger _logger;
    private readonly CultureInfo _culture;
    private readonly TextStyle _baseStyle;
    private readonly Dictionary<string, PdfSharpImage?> _images = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, object?>? _rootFlat;

    public ReportNodeBuilder(
        ReportDocumentModel document,
        ReportRenderContext context,
        ITextMeasurer measurer,
        IReportConditionEvaluator conditions,
        ReportingOptions options,
        ILogger logger)
    {
        _document = document;
        _context = context;
        _measurer = measurer;
        _conditions = conditions;
        _options = options;
        _logger = logger;
        _culture = ReportCulture.Resolve(context.Locale);
        _baseStyle = TextStyle.Default(document.DefaultStyle?.FontSize ?? 9);
        Root = context.Data.Root;
    }

    public IReadOnlyDictionary<string, object?> Root { get; }

    private string Locale => _context.Locale;

    /// <summary>One element, or <see cref="EmptyNode"/> when hidden or when building it failed.</summary>
    public LayoutNode Element(ReportElement element, IReadOnlyDictionary<string, object?> scope) =>
        IsVisible(element, scope) ? Build(element, scope) : EmptyNode.Instance;

    /// <summary>
    /// A vertical sequence, pairing consecutive half-width containers two to a row — the print
    /// form of the two-column card grid. Visibility is decided first, so a hidden half card
    /// leaves no hole; an odd trailing half card keeps half width beside an empty slot; paired
    /// cards stretch to the row so neighbours are equal height.
    /// </summary>
    public IReadOnlyList<LayoutNode> Sequence(IReadOnlyList<ReportElement> elements, IReadOnlyDictionary<string, object?> scope)
    {
        var visible = elements.Where(e => IsVisible(e, scope)).ToList();
        var nodes = new List<LayoutNode>(visible.Count);

        var index = 0;
        while (index < visible.Count)
        {
            if (!IsHalf(visible[index]))
            {
                nodes.Add(Build(visible[index], scope));
                index++;
                continue;
            }

            var run = new List<ReportElement>();
            while (index < visible.Count && IsHalf(visible[index]))
            {
                run.Add(visible[index]);
                index++;
            }

            for (var pair = 0; pair < run.Count; pair += 2)
            {
                var left = Build(run[pair], scope);
                var right = pair + 1 < run.Count ? Build(run[pair + 1], scope) : EmptyNode.Instance;
                nodes.Add(new RowNode([new RowItem(left, Stretch: true), new RowItem(right, Stretch: true)], RowSpacing));
            }
        }

        return nodes;

        static bool IsHalf(ReportElement e) => e is ContainerElement { WidthMode: "half" };
    }

    /// <summary>
    /// The footer used when a definition has none: when and where it was printed on the left,
    /// the page counter on the right, under a hairline.
    /// </summary>
    public LayoutNode DefaultFooter()
    {
        var generatedAtLocal = ReportPathBinder.Resolve(Root, "meta.generatedAtLocal") as string;
        var timeZone = ReportPathBinder.Resolve(Root, "meta.timeZone") as string;
        var title = ReportPathBinder.Resolve(Root, "meta.reportTitle") as string;

        var stamp = string.IsNullOrEmpty(generatedAtLocal)
            ? string.Empty
            : string.IsNullOrEmpty(timeZone) ? generatedAtLocal : $"{generatedAtLocal} ({timeZone})";
        var left = string.IsNullOrEmpty(title) ? stamp : $"{title} — {stamp}";

        var small = _baseStyle.WithSize(7);
        var counter = new TextNode(
            [TextRun.Counter(TextRunKind.PageNumber, small), new TextRun(" / ", small), TextRun.Counter(TextRunKind.TotalPages, small)],
            small, TextAlign.Right, _measurer);

        var row = new RowNode([new RowItem(TextNode.Plain(left, small, TextAlign.Left, _measurer), Weight: 2), new RowItem(counter, Weight: 1)], 0);
        return new PaddingNode(new BorderNode(row, new Edges(0, 0.5, 0, 0), PdfColor.Black), 0, 4, 0, 0);
    }

    private LayoutNode Build(ReportElement element, IReadOnlyDictionary<string, object?> scope)
    {
        try
        {
            return ApplyBoxStyle(BuildContent(element, scope), element.Style);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Report {ReportKey}: element '{ElementId}' could not be built; it was left out.", _document.Key, element.Id);
            return EmptyNode.Instance;
        }
    }

    private LayoutNode BuildContent(ReportElement element, IReadOnlyDictionary<string, object?> scope)
    {
        switch (element)
        {
            case TextElement text:
                return Text(RenderTemplate(text.Text, scope), element.Style);

            case FieldElement field:
                {
                    var value = ReportPathBinder.Resolve(scope, Root, field.Path);
                    var formatted = ReportPathBinder.Format(value, field.Format, _culture, _context.TimeZone);
                    var isEmpty = formatted.Length == 0;
                    if (isEmpty && field.EmptyText is not null)
                    {
                        formatted = field.EmptyText.Resolve(Locale);
                    }

                    return field.Markdown && !isEmpty
                        ? Markdown(formatted, element.Style, field.Id)
                        : Text(formatted, element.Style);
                }

            case RowElement row:
                return new RowNode(
                    row.Children.Select(child => child.Width is { } fixedWidth
                        ? new RowItem(Element(child, scope), ConstantWidth: fixedWidth)
                        : new RowItem(Element(child, scope), Weight: child.Weight ?? 1)).ToList(),
                    RowSpacing);

            case ColumnElement column:
                return new StackNode(Sequence(column.Children, scope), column.Spacing ?? DefaultStackSpacing);

            case ContainerElement container:
                return Card(container, scope);

            case TableElement table:
                return new ReportTableBuilder(this, table, scope).Build();

            case KeyValueGridElement grid:
                return KeyValueGrid(grid, scope);

            case SpacerElement spacer:
                return new FixedHeightNode(Math.Max(0, spacer.Height));

            case LineElement line:
                return new HorizontalLineNode(Math.Max(0, line.Thickness), PdfColor.TryParse(line.Color, out var color) ? color : PdfColor.Black);

            case ImageElement image:
                return Image(image);

            case PageNumberElement pageNumber:
                return PageNumber(pageNumber);

            default:
                return EmptyNode.Instance;
        }
    }

    /// <summary>The card: hairline border, optional shaded title band, padded content.</summary>
    private LayoutNode Card(ContainerElement element, IReadOnlyDictionary<string, object?> scope)
    {
        var parts = new List<LayoutNode>(2);
        var title = element.Title?.Resolve(Locale);
        if (!string.IsNullOrEmpty(title))
        {
            var band = TextNode.Plain(title, _baseStyle.WithSize(9.5).WithSemiBold(), TextAlign.Left, _measurer);
            parts.Add(new BackgroundNode(new PaddingNode(band, 6, 3, 6, 3), PdfColor.GreyLighten3));
        }

        var content = new StackNode(Sequence(element.Children, scope), element.Spacing ?? DefaultStackSpacing);
        parts.Add(new PaddingNode(content, 6, 6, 6, 6));

        return new BorderNode(new StackNode(parts, 0), new Edges(0.6, 0.6, 0.6, 0.6), PdfColor.GreyMedium);
    }

    private LayoutNode KeyValueGrid(KeyValueGridElement grid, IReadOnlyDictionary<string, object?> scope)
    {
        var perRow = Math.Max(1, grid.Columns);
        var columns = new List<TableColumn>(perRow * 2);
        for (var i = 0; i < perRow; i++)
        {
            columns.Add(new TableColumn(Weight: 1));   // label
            columns.Add(new TableColumn(Weight: 1.6)); // value
        }

        var labelStyle = _baseStyle.WithSemiBold().WithColor(PdfColor.GreyDarken2);
        var cells = new List<TableCell>(grid.Pairs.Count * 2);
        foreach (var pair in grid.Pairs)
        {
            var label = TextNode.Plain(pair.Label.Resolve(Locale), labelStyle, TextAlign.Left, _measurer);
            cells.Add(new TableCell(new PaddingNode(label, 0, 1.5, 0, 1.5)));

            string value;
            if (pair.Template is not null)
            {
                value = ReportTextRenderer.Render(pair.Template.Resolve(Locale), scope, Root, _culture, _options);
            }
            else
            {
                var bound = ReportPathBinder.Resolve(scope, Root, pair.Path ?? string.Empty);
                value = ReportPathBinder.Format(bound, pair.Format, _culture, _context.TimeZone);
            }

            var valueNode = pair.Markdown && value.Length > 0
                ? Markdown(value, null, pair.Id)
                : TextNode.Plain(value.Length == 0 ? "—" : value, _baseStyle, TextAlign.Left, _measurer);
            cells.Add(new TableCell(new PaddingNode(valueNode, 0, 1.5, 0, 1.5)));
        }

        var rows = cells.Chunk(columns.Count).Select(r => (IReadOnlyList<TableCell>)r).ToList();
        return new TableNode(columns, null, rows);
    }

    private LayoutNode Image(ImageElement image)
    {
        if (!_context.Assets.TryGetValue(image.Source, out var asset))
        {
            return EmptyNode.Instance;
        }

        if (!_images.TryGetValue(image.Source, out var loaded))
        {
            try
            {
                loaded = PdfSharpImage.Load(asset.Content);
            }
            catch (Exception ex)
            {
                // A corrupt uploaded logo must not break every printout.
                _logger.LogWarning(ex, "Report {ReportKey}: image asset '{Source}' could not be rendered.", _document.Key, image.Source);
                loaded = null;
            }

            _images[image.Source] = loaded;
        }

        return loaded is null
            ? EmptyNode.Instance
            : new MaxHeightNode(new ImageNode(loaded), Math.Max(1, image.Height ?? DefaultImageHeightCap));
    }

    private LayoutNode PageNumber(PageNumberElement element)
    {
        var style = _baseStyle;
        if (element.Style is { } s)
        {
            if (s.FontSize is { } size)
            {
                style = style.WithSize(size);
            }

            if (s.Bold == true)
            {
                style = style.WithSemiBold();
            }

            if (PdfColor.TryParse(s.Color, out var color))
            {
                style = style.WithColor(color);
            }
        }

        var runs = SegmentPageTemplate(element.Template)
            .Select(segment => segment switch
            {
                "{page}" => TextRun.Counter(TextRunKind.PageNumber, style),
                "{total}" => TextRun.Counter(TextRunKind.TotalPages, style),
                _ => new TextRun(segment, style),
            })
            .ToList();

        return new TextNode(runs, style, AlignOf(element.Style?.Align), _measurer);
    }

    /// <summary>Splits "Page {page} / {total}" into literal segments and counter tokens, in order.</summary>
    internal static IEnumerable<string> SegmentPageTemplate(string template)
    {
        var tokens = new[] { "{page}", "{total}" };
        var position = 0;
        while (position < template.Length)
        {
            var nextIndex = -1;
            string? nextToken = null;
            foreach (var token in tokens)
            {
                var index = template.IndexOf(token, position, StringComparison.Ordinal);
                if (index >= 0 && (nextIndex < 0 || index < nextIndex))
                {
                    nextIndex = index;
                    nextToken = token;
                }
            }

            if (nextToken is null)
            {
                yield return template[position..];
                yield break;
            }

            if (nextIndex > position)
            {
                yield return template[position..nextIndex];
            }

            yield return nextToken;
            position = nextIndex + nextToken.Length;
        }
    }

    /// <summary>Plain text in an element's style.</summary>
    internal TextNode Text(string content, ReportStyle? style) =>
        TextNode.Plain(content, StyleFor(style), AlignOf(style?.Align), _measurer);

    /// <summary>Plain text in a given style, for table chrome.</summary>
    internal TextNode Text(string content, TextStyle style, string? align) =>
        TextNode.Plain(content, style, AlignOf(align), _measurer);

    internal TextStyle BaseStyle => _baseStyle;

    internal CultureInfo Culture => _culture;

    internal ReportRenderContext Context => _context;

    internal ReportingOptions Options => _options;

    /// <summary>
    /// Markdown-lite content. Degrade-never-throw: a parse failure falls back to the same plain
    /// text path as non-markdown content.
    /// </summary>
    private LayoutNode Markdown(string content, ReportStyle? style, string elementId)
    {
        var baseStyle = StyleFor(style);
        try
        {
            var runs = ReportMarkdownText.ToSpans(content)
                .Select(span =>
                {
                    var spanStyle = baseStyle;
                    if (span.Bold)
                    {
                        spanStyle = spanStyle.WithSemiBold();
                    }

                    if (span.Italic)
                    {
                        spanStyle = spanStyle.WithItalic();
                    }

                    return new TextRun(span.Text, spanStyle, span.Kind == ReportMarkdownText.MarkdownSpanKind.Hyperlink ? span.Url : null);
                })
                .ToList();
            return new TextNode(runs, baseStyle, AlignOf(style?.Align), _measurer);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Report {ReportKey}: markdown render failed for element '{ElementId}'; falling back to plain text.",
                _document.Key, elementId);
            return Text(content, style);
        }
    }

    internal bool IsVisible(ReportElement element, IReadOnlyDictionary<string, object?> scope)
    {
        if (string.IsNullOrWhiteSpace(element.VisibleIf))
        {
            return true;
        }

        try
        {
            _rootFlat ??= ReportPathBinder.FlattenForConditions(Root);
            var flat = new Dictionary<string, object?>(_rootFlat);
            if (!ReferenceEquals(scope, Root))
            {
                foreach (var kvp in ReportPathBinder.FlattenForConditions(scope))
                {
                    flat[kvp.Key] = kvp.Value;
                }
            }

            var result = _conditions.Evaluate(element.VisibleIf, flat);
            if (result.Error is not null)
            {
                _logger.LogWarning(
                    "Report {ReportKey}: visibleIf on element '{ElementId}' failed ({Error}); element hidden.",
                    _document.Key, element.Id, result.Error);
            }

            return result.Visible;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Report {ReportKey}: visibleIf on element '{ElementId}' threw; element hidden.", _document.Key, element.Id);
            return false;
        }
    }

    private string RenderTemplate(LocalizedText text, IReadOnlyDictionary<string, object?> scope) =>
        ReportTextRenderer.Render(text.Resolve(Locale), scope, Root, _culture, _options);

    private TextStyle StyleFor(ReportStyle? style)
    {
        var result = _baseStyle;
        if (style is null)
        {
            return result;
        }

        if (style.FontSize is { } size)
        {
            result = result.WithSize(size);
        }

        if (style.Bold == true)
        {
            result = result.WithSemiBold();
        }

        if (style.Italic == true)
        {
            result = result.WithItalic();
        }

        if (PdfColor.TryParse(style.Color, out var color))
        {
            result = result.WithColor(color);
        }

        return result;
    }

    internal static TextAlign AlignOf(string? align) => align switch
    {
        "center" => TextAlign.Center,
        "right" => TextAlign.Right,
        _ => TextAlign.Left,
    };

    /// <summary>
    /// Padding outside, then border, then background — the order the incumbent applied them in,
    /// which decides whether a border sits inside or outside the padding.
    /// </summary>
    private static LayoutNode ApplyBoxStyle(LayoutNode content, ReportStyle? style)
    {
        if (style is null)
        {
            return content;
        }

        var node = content;
        if (PdfColor.TryParse(style.BackgroundColor, out var background))
        {
            node = new BackgroundNode(node, background);
        }

        var borders = new Edges(
            Math.Max(0, style.BorderLeft ?? 0), Math.Max(0, style.BorderTop ?? 0),
            Math.Max(0, style.BorderRight ?? 0), Math.Max(0, style.BorderBottom ?? 0));
        if (!borders.IsEmpty)
        {
            node = new BorderNode(node, borders, PdfColor.TryParse(style.BorderColor, out var borderColor) ? borderColor : PdfColor.Black);
        }

        var all = Math.Max(0, style.Padding ?? 0);
        var (left, top, right, bottom) = (
            all + Math.Max(0, style.PaddingLeft ?? 0), all + Math.Max(0, style.PaddingTop ?? 0),
            all + Math.Max(0, style.PaddingRight ?? 0), all + Math.Max(0, style.PaddingBottom ?? 0));
        if (left > 0 || top > 0 || right > 0 || bottom > 0)
        {
            node = new PaddingNode(node, left, top, right, bottom);
        }

        return node;
    }

    public void Dispose()
    {
        foreach (var image in _images.Values)
        {
            image?.Dispose();
        }
    }
}
