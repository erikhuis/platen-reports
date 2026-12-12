using System.Globalization;
using PlatenReports.Pdf.Drawing;

namespace PlatenReports.Pdf.Layout;

/// <summary>What a run holds: literal text, or a page counter resolved in the paint pass.</summary>
internal enum TextRunKind
{
    Text,
    PageNumber,
    TotalPages,
}

/// <summary>Horizontal alignment of each line within the column.</summary>
internal enum TextAlign
{
    Left,
    Center,
    Right,
}

/// <summary>A run of uniformly styled text, optionally a hyperlink.</summary>
internal sealed record TextRun(string Text, TextStyle Style, string? Url = null, TextRunKind Kind = TextRunKind.Text)
{
    public static TextRun Counter(TextRunKind kind, TextStyle style) => new(string.Empty, style, null, kind);
}

/// <summary>
/// A paragraph of styled runs, wrapped to the column and split across pages between lines.
/// </summary>
/// <remarks>
/// Lines break at spaces; a word wider than the whole column breaks between characters rather
/// than overflowing it. <c>\n</c> is a hard break, and an empty line keeps the height of its
/// style, so markdown's paragraph gap (<c>\n\n</c>) prints as a blank line.
/// </remarks>
internal sealed class TextNode : LayoutNode
{
    /// <summary>Stand-in measured for a page counter before the page total is known.</summary>
    internal const string CounterPlaceholder = "00";

    private readonly TextBlock _block;
    private readonly int _startLine;

    public TextNode(IReadOnlyList<TextRun> runs, TextStyle baseStyle, TextAlign align, ITextMeasurer measurer)
        : this(new TextBlock(runs, baseStyle, align, measurer), 0)
    {
    }

    private TextNode(TextBlock block, int startLine)
    {
        _block = block;
        _startLine = startLine;
    }

    /// <summary>Convenience for a single plain run.</summary>
    public static TextNode Plain(string text, TextStyle style, TextAlign align, ITextMeasurer measurer) =>
        new([new TextRun(text, style)], style, align, measurer);

    public override LayoutResult Layout(double width, double availableHeight)
    {
        var lines = _block.GetLines(width);
        if (_startLine >= lines.Count)
        {
            return LayoutResult.Empty;
        }

        var used = 0d;
        var end = _startLine;
        while (end < lines.Count && used + lines[end].Height <= availableHeight + Epsilon)
        {
            used += lines[end].Height;
            end++;
        }

        if (end == _startLine)
        {
            return LayoutResult.Wrap;
        }

        var first = _startLine;
        var last = end;
        Painter paint = (canvas, context, box) =>
        {
            var y = box.Y;
            for (var i = first; i < last; i++)
            {
                _block.PaintLine(canvas, context, lines[i], box.X, y, box.Width);
                y += lines[i].Height;
            }
        };

        return end == lines.Count
            ? LayoutResult.Full(used, paint)
            : LayoutResult.Partial(used, paint, new TextNode(_block, end));
    }

    /// <summary>The wrapped lines for a width — exposed for tests.</summary>
    internal IReadOnlyList<TextLine> LinesFor(double width) => _block.GetLines(width);

    internal sealed record TextSegment(string Text, TextStyle Style, string? Url, TextRunKind Kind, double Width);

    internal sealed record TextLine(IReadOnlyList<TextSegment> Segments, double Width, double Ascent, double Descent)
    {
        public double Height => Ascent + Descent;
    }

    /// <summary>The paragraph's content plus a cache of its wrapping, shared by every remainder.</summary>
    private sealed class TextBlock(IReadOnlyList<TextRun> runs, TextStyle baseStyle, TextAlign align, ITextMeasurer measurer)
    {
        private double _cachedWidth = double.NaN;
        private IReadOnlyList<TextLine> _cachedLines = [];

        public IReadOnlyList<TextLine> GetLines(double width)
        {
            if (width.Equals(_cachedWidth))
            {
                return _cachedLines;
            }

            _cachedLines = new LineBreaker(measurer, width, baseStyle).Break(runs);
            _cachedWidth = width;
            return _cachedLines;
        }

        public void PaintLine(IPdfCanvas canvas, PaintContext context, TextLine line, double x, double y, double width)
        {
            var resolved = new (string Text, double Width)[line.Segments.Count];
            var lineWidth = 0d;
            for (var i = 0; i < line.Segments.Count; i++)
            {
                var segment = line.Segments[i];
                var text = segment.Kind switch
                {
                    TextRunKind.PageNumber => context.PageNumber.ToString(CultureInfo.InvariantCulture),
                    TextRunKind.TotalPages => context.TotalPages.ToString(CultureInfo.InvariantCulture),
                    _ => segment.Text,
                };
                var segmentWidth = segment.Kind == TextRunKind.Text ? segment.Width : canvas.MeasureWidth(text, segment.Style.Font);
                resolved[i] = (text, segmentWidth);
                lineWidth += segmentWidth;
            }

            var cursor = align switch
            {
                TextAlign.Center => x + ((width - lineWidth) / 2),
                TextAlign.Right => x + width - lineWidth,
                _ => x,
            };
            var baseline = y + line.Ascent;

            for (var i = 0; i < line.Segments.Count; i++)
            {
                var segment = line.Segments[i];
                if (resolved[i].Text.Length > 0)
                {
                    canvas.DrawText(resolved[i].Text, segment.Style, cursor, baseline);
                }

                if (segment.Url is not null && resolved[i].Width > 0)
                {
                    canvas.AddLink(cursor, y, resolved[i].Width, line.Height, segment.Url);
                }

                cursor += resolved[i].Width;
            }
        }
    }

    /// <summary>Greedy line breaking over the runs of one paragraph.</summary>
    private sealed class LineBreaker(ITextMeasurer measurer, double maxWidth, TextStyle baseStyle)
    {
        private readonly List<TextLine> _lines = [];
        private readonly List<Piece> _line = [];
        private readonly List<Piece> _word = [];
        private readonly List<Piece> _spaces = [];
        private double _lineWidth;

        private readonly record struct Piece(string Text, TextStyle Style, string? Url, TextRunKind Kind, double Width);

        public IReadOnlyList<TextLine> Break(IReadOnlyList<TextRun> runs)
        {
            foreach (var run in runs)
            {
                if (run.Kind != TextRunKind.Text)
                {
                    _word.Add(new Piece(string.Empty, run.Style, run.Url, run.Kind, Measure(CounterPlaceholder, run.Style)));
                    continue;
                }

                Tokenize(run);
            }

            FlushWord();
            if (_line.Count > 0)
            {
                EndLine(baseStyle);
            }

            return _lines;
        }

        private void Tokenize(TextRun run)
        {
            var text = run.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            var start = 0;
            for (var i = 0; i <= text.Length; i++)
            {
                if (i < text.Length && IsBreakAfter(text, i))
                {
                    // A soft break (after '/' or '-'): the word so far may end a line, with no
                    // space to drop.
                    var head = text[start..(i + 1)];
                    _word.Add(new Piece(head, run.Style, run.Url, TextRunKind.Text, Measure(head, run.Style)));
                    FlushWord();
                    start = i + 1;
                    continue;
                }

                var boundary = i == text.Length || text[i] is ' ' or '\t' or '\n';
                if (!boundary)
                {
                    continue;
                }

                if (i > start)
                {
                    var word = text[start..i];
                    _word.Add(new Piece(word, run.Style, run.Url, TextRunKind.Text, Measure(word, run.Style)));
                }

                if (i < text.Length)
                {
                    FlushWord();
                    if (text[i] == '\n')
                    {
                        _spaces.Clear();
                        EndLine(run.Style);
                    }
                    else if (_line.Count > 0)
                    {
                        _spaces.Add(new Piece(" ", run.Style, run.Url, TextRunKind.Text, Measure(" ", run.Style)));
                    }
                }

                start = i + 1;
            }
        }

        /// <summary>
        /// The two break opportunities inside a word that matter in print, after the Unicode line
        /// breaking rules: after a slash before a letter or digit (URLs and paths), and after a
        /// hyphen between letters or digits. Without them a URL is one unbreakable word.
        /// </summary>
        private static bool IsBreakAfter(string text, int i)
        {
            if (i == 0 || i + 1 >= text.Length || !char.IsLetterOrDigit(text[i + 1]))
            {
                return false;
            }

            return text[i] == '/' || (text[i] == '-' && char.IsLetterOrDigit(text[i - 1]));
        }

        private void FlushWord()
        {
            if (_word.Count == 0)
            {
                return;
            }

            var wordWidth = _word.Sum(p => p.Width);
            var spaceWidth = _spaces.Sum(p => p.Width);

            if (_line.Count > 0 && _lineWidth + spaceWidth + wordWidth > maxWidth + Epsilon)
            {
                _spaces.Clear();
                EndLine(baseStyle);
                spaceWidth = 0;
            }

            if (_line.Count == 0 && wordWidth > maxWidth + Epsilon)
            {
                BreakLongWord();
            }
            else
            {
                Append(_spaces);
                Append(_word);
            }

            _spaces.Clear();
            _word.Clear();
        }

        /// <summary>A word wider than the column breaks between characters, never mid-surrogate.</summary>
        private void BreakLongWord()
        {
            foreach (var piece in _word)
            {
                if (piece.Kind != TextRunKind.Text)
                {
                    PlaceGlyphCluster(piece);
                    continue;
                }

                var enumerator = StringInfo.GetTextElementEnumerator(piece.Text);
                while (enumerator.MoveNext())
                {
                    var cluster = (string)enumerator.Current;
                    PlaceGlyphCluster(piece with { Text = cluster, Width = Measure(cluster, piece.Style) });
                }
            }
        }

        private void PlaceGlyphCluster(Piece piece)
        {
            if (_line.Count > 0 && _lineWidth + piece.Width > maxWidth + Epsilon)
            {
                EndLine(baseStyle);
            }

            _line.Add(piece);
            _lineWidth += piece.Width;
        }

        private void Append(List<Piece> pieces)
        {
            foreach (var piece in pieces)
            {
                _line.Add(piece);
                _lineWidth += piece.Width;
            }
        }

        private void EndLine(TextStyle emptyLineStyle)
        {
            var segments = new List<TextSegment>();
            var ascent = 0d;
            var descent = 0d;

            foreach (var piece in _line)
            {
                var metrics = measurer.GetMetrics(piece.Style.Font);
                ascent = Math.Max(ascent, metrics.Ascent);
                descent = Math.Max(descent, metrics.Descent);

                // Merge neighbours that look the same, so a line is one text operation per style
                // rather than one per word.
                if (segments.Count > 0 && piece.Kind == TextRunKind.Text
                    && segments[^1] is { Kind: TextRunKind.Text } previous
                    && previous.Style == piece.Style && previous.Url == piece.Url)
                {
                    var merged = previous.Text + piece.Text;
                    segments[^1] = previous with { Text = merged, Width = Measure(merged, piece.Style) };
                }
                else
                {
                    segments.Add(new TextSegment(piece.Text, piece.Style, piece.Url, piece.Kind, piece.Width));
                }
            }

            if (segments.Count == 0)
            {
                var metrics = measurer.GetMetrics(emptyLineStyle.Font);
                (ascent, descent) = (metrics.Ascent, metrics.Descent);
            }

            _lines.Add(new TextLine(segments, segments.Sum(s => s.Width), ascent, descent));
            _line.Clear();
            _lineWidth = 0;
        }

        private double Measure(string text, TextStyle style) => measurer.MeasureWidth(text, style.Font);
    }
}
