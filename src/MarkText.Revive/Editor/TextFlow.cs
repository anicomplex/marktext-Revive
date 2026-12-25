using System.Diagnostics;
using System.Windows.Media.TextFormatting;

namespace MarkText.Revive.Editor;

/// <summary>Text the input method is still composing. It is shown at the caret and becomes part of the document when it is committed.</summary>
internal sealed record Composition(string Text, int Caret, IReadOnlyList<(int Start, int Length, bool IsTarget)> Clauses);

internal readonly record struct FlowOptions
{
    public bool Wrap { get; init; }
    public ColumnAlignment Alignment { get; init; }
    public Composition? Composition { get; init; }
    public int CompositionDisplay { get; init; }

    /// <summary>Creates pictures and formulas for object runs.</summary>
    public Func<ProjectionRun, RunProperties, double, InlineVisual?>? Objects { get; init; }
}

/// <summary>A picture or formula inside a line.</summary>
internal abstract class InlineVisual
{
    public abstract double Width { get; }
    public abstract double Height { get; }

    /// <summary>Distance from the top to the baseline.</summary>
    public abstract double Baseline { get; }
    public abstract void Draw(DrawingContext dc, Point origin);

    /// <summary>Whether this one could be drawn in place of the other without anybody noticing.</summary>
    public abstract bool LooksLike(InlineVisual other);
}

/// <summary>
/// Lines of one piece of text. Three coordinates meet here: source indexes, display positions of the projection and
/// visual positions, which also count what only the view adds, such as the padding of inline code.
/// </summary>
internal sealed class TextFlow : IDisposable
{
    /// <param name="FormattedAt">Position at which the line was formatted. An edit above may have moved it since.</param>
    /// <param name="IsCut">The line ends early because there was no time to wrap everything below it again.</param>
    internal sealed record Line(TextLine Text, int Start, int Length, int Break, double Top, double Height, double X, double TextTop, double Baseline, double Ascent, int FormattedAt, bool IsCut)
    {
        private Drawing? _picture;
        private bool _wasDrawn;

        /// <summary>A line that is drawn a second time is likely to be drawn at every key, so its glyphs are kept from then on.</summary>
        public void Draw(DrawingContext dc, Point point)
        {
            if (!_wasDrawn)
            {
                _wasDrawn = true;
                Text.Draw(dc, point, InvertAxes.None);
                return;
            }
            if (_picture is null)
            {
                var picture = new DrawingGroup();
                using (var lines = picture.Open()) Text.Draw(lines, default, InvertAxes.None);
                if (picture.CanFreeze) picture.Freeze();
                _picture = picture;
            }
            var move = new TranslateTransform(point.X, point.Y);
            move.Freeze();
            dc.PushTransform(move);
            dc.DrawDrawing(_picture);
            dc.Pop();
        }

        public int End => Start + Length;
        public int ContentEnd => End - Break;
    }

    private enum InsertionKind : byte { Space, Composition }
    private readonly record struct Insertion(int Display, int Length, InsertionKind Kind);
    /// <summary>A stretch with one look: text with its buffer and properties, or a ready run for everything else.</summary>
    private readonly record struct Piece(int Start, int Length, TextRun? Run, string? Text = null, int Offset = 0, TextRunProperties? Properties = null);
    internal readonly record struct Backdrop(Rect Bounds, Brush Brush, double Radius);

    /// <summary>Longer lines are wrapped even where wrapping is off, because a line cannot be virtualized horizontally.</summary>
    public const int LongestLine = 5000;

    private readonly List<Insertion> _insertions = [];
    private readonly List<Line> _lines = [];
    private readonly FlowOptions _options;
    private readonly List<Piece> _pieces;
    private readonly bool _wraps;

    /// <param name="replaced">Flow with the same palette that this one takes the place of. It gives away the lines that stay the same.</param>
    public TextFlow(Palette palette, Projection projection, TextRole role, double width, FlowOptions options = default, TextFlow? replaced = null)
    {
        Projection = projection;
        Role = role;
        _options = options;
        Style = palette.Style(role);
        Width = width;
        _pieces = Compose(palette, projection, out int length);
        _wraps = options.Wrap || LongestSourceLine() > LongestLine;
        VisualLength = length;
        Format(palette, length, replaced is not null && replaced.Role == role && replaced._wraps == _wraps && replaced.FitsInto(width) ? replaced : null);
        FindBackdrops(palette);
    }

    public Projection Projection { get; }
    public TextRole Role { get; }
    public TextStyle Style { get; }
    public double Width { get; }
    public double Height { get; private set; }
    public double WidestLine { get; private set; }
    public int VisualLength { get; }
    public IReadOnlyList<Line> Lines => _lines;
    public List<Backdrop>? Backdrops { get; private set; }

    /// <summary>Pictures and formulas with their visual position, for hit testing.</summary>
    public List<(int Visual, ProjectionRun Run, InlineVisual Visualization)>? Objects { get; private set; }

    // ---- Composition of runs -----------------------------------------------------------------------------------

    private List<Piece> Compose(Palette palette, Projection projection, out int length)
    {
        var pieces = new List<Piece>(projection.Runs.Length + 2);
        int visual = 0;
        bool composed = _options.Composition is null;
        var runs = projection.Runs;
        for (int i = 0; i < runs.Length; i++)
        {
            var run = runs[i];
            if (run.DisplayLength == 0) continue;
            bool boxed = IsBoxed(run);
            if (boxed && !IsBoxed(Neighbour(i, -1))) Space(run.DisplayStart, isBefore: true);
            var role = Role.Kind is TextRoleKind.Code or TextRoleKind.Source && run.Color is not null ? Role with { Token = run.Color } : Role;
            var properties = palette.Run(role, run.Style, role.Token is null ? InlineColor.Unpack(run.Color).Text : null);
            if (run.Object != InlineObject.None)
            {
                Compositions(run.DisplayStart, properties);
                if (_options.Objects?.Invoke(run, properties, Width) is { } visualization)
                {
                    (Objects ??= []).Add((visual, run, visualization));
                    pieces.Add(new Piece(visual, run.DisplayLength, new ObjectRun(visualization, properties, run.DisplayLength)));
                    visual += run.DisplayLength;
                }
                else Text(run.DisplayStart, run.DisplayEnd, properties);
            }
            else if (!composed && _options.CompositionDisplay < run.DisplayEnd && _options.CompositionDisplay >= run.DisplayStart)
            {
                Text(run.DisplayStart, _options.CompositionDisplay, properties);
                Compositions(_options.CompositionDisplay, properties);
                Text(_options.CompositionDisplay, run.DisplayEnd, properties);
            }
            else Text(run.DisplayStart, run.DisplayEnd, properties);
            if (boxed && !IsBoxed(Neighbour(i, 1))) Space(run.DisplayEnd, isBefore: false);
        }
        Compositions(projection.Display.Length, palette.Run(Role, InlineStyle.None, null));
        length = visual;
        return pieces;

        void Compositions(int at, RunProperties properties)
        {
            if (composed || at < _options.CompositionDisplay) return;
            composed = true;
            string text = _options.Composition!.Text;
            if (text.Length == 0) return;
            _insertions.Add(new Insertion(at, text.Length, InsertionKind.Composition));
            int done = 0;
            foreach (var (start, count, isTarget) in _options.Composition.Clauses.Count > 0 ? _options.Composition.Clauses : [(0, text.Length, false)])
            {
                if (start != done || start + count > text.Length || count <= 0) continue;
                pieces.Add(new Piece(visual, count, null, text, start, new ComposedProperties(properties, isTarget)));
                visual += count;
                done = start + count;
            }
            if (done < text.Length)
            {
                pieces.Add(new Piece(visual, text.Length - done, null, text, done, new ComposedProperties(properties, false)));
                visual += text.Length - done;
            }
        }

        ProjectionRun? Neighbour(int index, int step)
        {
            for (index += step; index >= 0 && index < runs.Length; index += step) if (runs[index].DisplayLength > 0) return runs[index];
            return null;
        }

        void Space(int display, bool isBefore)
        {
            string text = projection.Display;
            bool breaks = isBefore ? display > 0 && MayBreakAfter(text[display - 1]) : display < text.Length && MayBreakBefore(text[display]);
            _insertions.Add(new Insertion(display, 1, InsertionKind.Space));
            pieces.Add(new Piece(visual++, 1, new SpaceRun(Style.Size * 0.28, palette.Run(Role, InlineStyle.Code, null), isBefore && breaks, !isBefore && breaks)));
        }

        void Text(int from, int to, RunProperties properties)
        {
            string display = projection.Display;
            while (from < to)
            {
                int end = display.IndexOf('\n', from, to - from);
                int stop = end < 0 ? to : end;
                while (from < stop && ColorEmoji.Find(display, from, stop, out int emoji, out int count))
                {
                    var color = (properties.ForegroundBrush as SolidColorBrush)?.Color ?? Colors.Black;
                    var glyph = ColorEmoji.Get(display.Substring(emoji, count), properties.FontRenderingEmSize, palette.PixelsPerDip, color);
                    if (glyph is null) count = Math.Max(count, 1);
                    Plain(from, glyph is null ? emoji + count : emoji);
                    if (glyph is not null)
                    {
                        pieces.Add(new Piece(visual, count, new EmojiRun(glyph, display, emoji, count, properties)));
                        visual += count;
                    }
                    from = emoji + count;
                }
                Plain(from, stop);
                if (end >= 0) pieces.Add(new Piece(visual++, 1, new TextEndOfLine(1)));
                from = end < 0 ? to : end + 1;
            }

            void Plain(int start, int stop)
            {
                if (stop <= start) return;
                pieces.Add(new Piece(visual, stop - start, null, display, start, properties));
                visual += stop - start;
            }
        }
    }

    private static bool IsBoxed(ProjectionRun? run) => run is { } r && (r.Style & (InlineStyle.Code | InlineStyle.Keyboard)) != 0 && r.Object == InlineObject.None && (r.Style & InlineStyle.Tag) == 0;

    private sealed class ComposedProperties(RunProperties inner, bool isTarget) : TextRunProperties
    {
        private static readonly TextDecorationCollection s_thin = Create(1), s_thick = Create(2);

        private static TextDecorationCollection Create(double width)
        {
            var decorations = new TextDecorationCollection { new TextDecoration(TextDecorationLocation.Underline, new Pen(Brushes.Gray, width), 1, TextDecorationUnit.FontRecommended, TextDecorationUnit.Pixel) };
            decorations.Freeze();
            return decorations;
        }

        public override Typeface Typeface => inner.Typeface;
        public override double FontRenderingEmSize => inner.FontRenderingEmSize;
        public override double FontHintingEmSize => inner.FontHintingEmSize;
        public override TextDecorationCollection TextDecorations => isTarget ? s_thick : s_thin;
        public override Brush ForegroundBrush => inner.ForegroundBrush;
        public override Brush? BackgroundBrush => null;
        public override System.Globalization.CultureInfo CultureInfo => inner.CultureInfo;
        public override TextEffectCollection? TextEffects => null;
        public override BaselineAlignment BaselineAlignment => inner.BaselineAlignment;
    }

    /// <summary>Whether a line may end between a character and inline code that follows it, as it may before a word.</summary>
    private static bool MayBreakAfter(char c) => char.IsWhiteSpace(c) || c == '-' || IsWide(c) && !"「『（【《〈〔〖［｛“‘".Contains(c);

    /// <summary>Whether a line may end between inline code and the character after it.</summary>
    private static bool MayBreakBefore(char c) => IsWide(c) && !"、。，．：；？！）」』】》〉〕〗］｝”’…—～·ー々ぁぃぅぇぉっゃゅょァィゥェォッャュョ％".Contains(c);

    private static bool IsWide(char c) => c is >= '\u2E80' and < '\uE000' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFFEF';

    private sealed class SpaceRun(double width, RunProperties properties, bool breaksBefore, bool breaksAfter) : TextEmbeddedObject
    {
        public double Width => width;
        public bool BreaksBefore => breaksBefore;
        public bool BreaksAfter => breaksAfter;
        public override LineBreakCondition BreakBefore => breaksBefore ? LineBreakCondition.BreakDesired : LineBreakCondition.BreakRestrained;
        public override LineBreakCondition BreakAfter => breaksAfter ? LineBreakCondition.BreakDesired : LineBreakCondition.BreakRestrained;
        public override bool HasFixedSize => true;
        public override CharacterBufferReference CharacterBufferReference => new(" ", 0);
        public override int Length => 1;
        public override TextRunProperties Properties => properties;
        public override Rect ComputeBoundingBox(bool rightToLeft, bool sideways) => new(0, 0, width, 1);
        public override void Draw(DrawingContext drawingContext, Point origin, bool rightToLeft, bool sideways) { }
        public override TextEmbeddedObjectMetrics Format(double remainingParagraphWidth) => new(width, 1, 1);
    }

    /// <summary>An emoji stands on the line like a letter and does not make it higher.</summary>
    private sealed class EmojiRun(ColorEmoji.Glyph glyph, string text, int offset, int length, RunProperties properties) : TextEmbeddedObject
    {
        public ColorEmoji.Glyph Glyph => glyph;
        public override LineBreakCondition BreakBefore => LineBreakCondition.BreakPossible;
        public override LineBreakCondition BreakAfter => LineBreakCondition.BreakPossible;
        public override bool HasFixedSize => true;
        public override CharacterBufferReference CharacterBufferReference => new(text, offset);
        public override int Length => length;
        public override TextRunProperties Properties => properties;
        public override Rect ComputeBoundingBox(bool rightToLeft, bool sideways) => new(-glyph.Left, -glyph.Ascent, glyph.Width, glyph.Height);
        public override TextEmbeddedObjectMetrics Format(double remainingParagraphWidth) => new(glyph.Advance, 1, 1);

        public override void Draw(DrawingContext drawingContext, Point origin, bool rightToLeft, bool sideways) =>
            drawingContext.DrawImage(glyph.Picture, new Rect(origin.X - glyph.Left, origin.Y - glyph.Ascent, glyph.Width, glyph.Height));
    }

    private sealed class ObjectRun(InlineVisual visual, RunProperties properties, int length) : TextEmbeddedObject
    {
        private readonly string _placeholder = new(Projection.ObjectCharacter, length);
        public InlineVisual Visual => visual;
        public override LineBreakCondition BreakBefore => LineBreakCondition.BreakPossible;
        public override LineBreakCondition BreakAfter => LineBreakCondition.BreakPossible;
        public override bool HasFixedSize => true;
        public override CharacterBufferReference CharacterBufferReference => new(_placeholder, 0);
        public override int Length => length;
        public override TextRunProperties Properties => properties;
        public override Rect ComputeBoundingBox(bool rightToLeft, bool sideways) => new(0, -visual.Baseline, visual.Width, visual.Height);
        public override void Draw(DrawingContext drawingContext, Point origin, bool rightToLeft, bool sideways) => visual.Draw(drawingContext, new Point(origin.X, origin.Y - visual.Baseline));
        public override TextEmbeddedObjectMetrics Format(double remainingParagraphWidth) => new(visual.Width, visual.Height, visual.Baseline);
    }

    // ---- Line breaking -----------------------------------------------------------------------------------------

    private sealed class Source(List<Piece> pieces, int length, TextRunProperties properties) : TextSource
    {
        private int _last;

        public override TextRun GetTextRun(int index)
        {
            if (index >= length) return new TextEndOfParagraph(1, properties);
            if (pieces[_last].Start > index) _last = 0;
            while (pieces[_last].Start + pieces[_last].Length <= index) _last++;
            var piece = pieces[_last];
            int skip = index - piece.Start;
            return piece.Run ?? new TextCharacters(piece.Text, piece.Offset + skip, Part(piece.Text!, piece.Offset + skip, piece.Length - skip), piece.Properties);
        }

        /// <summary>
        /// For every line, WPF examines the whole run that the line starts in. In parts of a few lines the work grows with
        /// the text and not with its square. The cuts are at places where no two characters are drawn as one.
        /// </summary>
        private static int Part(string text, int from, int length)
        {
            const int Most = 256;
            if (length <= 2 * Most) return length;
            for (int at = from + Most; at < from + length; at++)
            {
                char before = text[at - 1], after = text[at];
                if (before == ' ' && char.IsLetterOrDigit(after) || IsHan(before) && IsHan(after)) return at - from;
            }
            return length;
        }

        private static bool IsHan(char c) => c is >= '\u4E00' and <= '\u9FFF';

        public override TextSpan<CultureSpecificCharacterBufferRange> GetPrecedingText(int limit) =>
            new(0, new CultureSpecificCharacterBufferRange(properties.CultureInfo, CharacterBufferRange.Empty));

        public override int GetTextEffectCharacterIndexFromTextSourceCharacterIndex(int index) => index;
    }

    private sealed class Paragraph(TextRunProperties properties, bool wrap, double tab, FlowDirection direction) : TextParagraphProperties
    {
        public override FlowDirection FlowDirection => direction;
        public override TextAlignment TextAlignment => TextAlignment.Left;
        public override double LineHeight => 0;
        public override bool FirstLineInParagraph => false;
        public override TextRunProperties DefaultTextRunProperties => properties;
        public override TextWrapping TextWrapping => wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        public override TextMarkerProperties? TextMarkerProperties => null;
        public override double Indent => 0;
        public override double DefaultIncrementalTab => tab;
    }

    // ---- Lines of the flow before an edit ----------------------------------------------------------------------

    private static bool LooksAlike(TextRun a, TextRun b) => (a, b) switch
    {
        (TextEndOfLine, TextEndOfLine) => true,
        (SpaceRun x, SpaceRun y) => x.Width == y.Width && x.BreaksBefore == y.BreaksBefore && x.BreaksAfter == y.BreaksAfter,
        (EmojiRun x, EmojiRun y) => ReferenceEquals(x.Glyph, y.Glyph),
        (ObjectRun x, ObjectRun y) => x.Visual.LooksLike(y.Visual),
        _ => false,
    };

    /// <summary>How much of two flows is the same, counted from their starts or from their ends.</summary>
    private static int Common(List<Piece> a, List<Piece> b, bool fromEnd)
    {
        int i = 0, j = 0, doneA = 0, doneB = 0, common = 0;
        while (i < a.Count && j < b.Count)
        {
            var (x, y) = fromEnd ? (a[^(i + 1)], b[^(j + 1)]) : (a[i], b[j]);
            int length = Math.Min(x.Length - doneA, y.Length - doneB);
            if (x.Run is null && y.Run is null)
            {
                if (!ReferenceEquals(x.Properties, y.Properties)) break;
                var left = x.Text.AsSpan(x.Offset, x.Length);
                var right = y.Text.AsSpan(y.Offset, y.Length);
                int same;
                if (fromEnd)
                {
                    left = left[..^doneA];
                    right = right[..^doneB];
                    for (same = 0; same < length && left[^(same + 1)] == right[^(same + 1)];) same++;
                }
                else same = left.Slice(doneA, length).CommonPrefixLength(right.Slice(doneB, length));
                common += same;
                if (same < length) break;
            }
            else
            {
                if (x.Run is null || y.Run is null || x.Length != y.Length || !LooksAlike(x.Run, y.Run)) break;
                common += length;
            }
            if ((doneA += length) == x.Length) (i, doneA) = (i + 1, 0);
            if ((doneB += length) == y.Length) (j, doneB) = (j + 1, 0);
        }
        return common;
    }

    /// <summary>Whether the lines are the same at another width: when it has room for them and none was broken for lack of it.</summary>
    private bool FitsInto(double width)
    {
        if (width == Width) return true;
        if (WidestLine > Math.Min(Width, width) - 0.5) return false;
        for (int i = 0; i + 1 < _lines.Count; i++) if (_lines[i].Break == 0) return false;
        return true;
    }

    private double Indent(TextLine line, bool isRightToLeft) => _options.Alignment switch
    {
        ColumnAlignment.Center => Math.Max(0, (Math.Max(Width, 1) - line.Width) / 2),
        ColumnAlignment.Right => Math.Max(0, Math.Max(Width, 1) - line.Width),
        _ when isRightToLeft && _wraps => Math.Max(0, Math.Max(Width, 1) - line.Width),
        _ => 0,
    };

    private void Take(TextFlow from, int index, int shift, double top, Palette palette)
    {
        var line = from._lines[index];
        double baseline = Math.Round((top + line.Ascent) * palette.PixelsPerDip) / palette.PixelsPerDip;
        _lines.Add(line with { Start = line.Start + shift, Top = top, X = Indent(line.Text, palette.Direction == FlowDirection.RightToLeft), Baseline = baseline, TextTop = baseline - line.Text.Baseline });
        WidestLine = Math.Max(WidestLine, line.Text.WidthIncludingTrailingWhitespace);
        from._given.Add(index);
    }

    private readonly HashSet<int> _given = [];

    [ThreadStatic] private static TextFormatter? s_display, s_ideal;

    private static TextFormatter TextFormatterOf(TextFormattingMode mode) =>
        mode == TextFormattingMode.Display ? s_display ??= TextFormatter.Create(mode) : s_ideal ??= TextFormatter.Create(mode);

    private void Format(Palette palette, int length, TextFlow? replaced)
    {
        var properties = palette.Run(Role, InlineStyle.None, null);
        var source = new Source(_pieces, length, properties) { PixelsPerDip = palette.PixelsPerDip };
        bool wrap = _wraps;
        double tab = palette.TabSize * palette.Measure(" ", properties).Total;
        var paragraph = new Paragraph(properties, wrap, tab, palette.Direction);
        // Must not be shared between threads, and pages are laid out on another one than the window.
        var formatter = TextFormatterOf(palette.Formatting);
        var cache = new TextRunCache();
        TextLineBreak? lineBreak = null;
        double width = Math.Max(Width, 1), top = 0, scale = palette.PixelsPerDip;
        int at = 0, shift = 0, next = 0, same = 0, sameTail = 0, extra = 0;
        long began = Stopwatch.GetTimestamp();
        bool endsWithBreak = false, isAbove = true, isSame = false;
        if (replaced is not null)
        {
            same = Common(replaced._pieces, _pieces, fromEnd: false);
            shift = length - replaced.VisualLength;
            isSame = shift == 0 && same == length;
            sameTail = isSame ? length : Math.Min(Common(replaced._pieces, _pieces, fromEnd: true), Math.Min(length, replaced.VisualLength) - same);
        }
        do
        {
            int end = length;
            if (replaced is not null && lineBreak is null)
            {
                var old = replaced._lines;
                if (isAbove)
                {
                    while (next < old.Count && !old[next].IsCut && IsSettled(old, next)) Keep(0);
                    isAbove = false;
                    if (next == old.Count) break;
                }
                else if (at >= length - sameTail)
                {
                    // From here on nothing has changed. The old lines fit again if one of them starts at the same place.
                    while (next < old.Count && old[next].Start + shift < at) next++;
                    bool isLate = ++extra > 2 && Stopwatch.GetElapsedTime(began).TotalMilliseconds > MostTime;
                    if (next > 0 && next < old.Count && old[next].Start + shift == at && old[next - 1].Break > 0 == endsWithBreak && old[next - 1].Text.GetTextLineBreak() is null)
                    {
                        while (next < old.Count && (isLate || !old[next].IsCut)) Keep(shift);
                        if (next == old.Count) break;
                    }
                    else if (isLate && next > 0 && next < old.Count && old[next - 1].Break == 0 && old[next - 1].Text.GetTextLineBreak() is null)
                    {
                        // One changed character can move the ends of all lines below it. When wrapping them takes too long,
                        // a short line leads over to the old ones, and the rest is done step by step later.
                        end = old[next].Start + shift;
                    }
                }
            }
            bool isCut = end < length;
            // NoWrap still trims the measured width, so give such lines all the room they may need.
            var text = formatter.FormatLine(isCut ? new Source(_pieces, end, properties) { PixelsPerDip = scale } : source, at, wrap ? width : 1_000_000, paragraph, lineBreak, isCut ? new TextRunCache() : cache);
            lineBreak = text.GetTextLineBreak();
            int taken = Math.Min(text.Length, end - at);
            endsWithBreak = text.NewlineLength > 0 && at + text.Length <= end;

            // Lines align at the baseline of the main font. Pictures and tall fallback glyphs make a line higher where needed.
            double half = (Style.LineHeight - Style.NaturalHeight) / 2;
            double ascent = Style.Ascent + half, descent = Style.LineHeight - ascent;
            if (Objects is not null && HasObject(at, at + taken))
            {
                ascent = Math.Max(ascent, text.Baseline + 1);
                descent = Math.Max(descent, text.Height - text.Baseline + 1);
            }
            double height = Math.Ceiling((ascent + descent) * scale) / scale;
            double baseline = Math.Round((top + ascent) * scale) / scale;
            double x = Indent(text, palette.Direction == FlowDirection.RightToLeft);
            _lines.Add(new Line(text, at, taken, endsWithBreak ? text.NewlineLength : 0, top, height, x, baseline - text.Baseline, baseline, ascent, at, isCut && at + taken == end));
            WidestLine = Math.Max(WidestLine, text.WidthIncludingTrailingWhitespace);
            top += height;
            at += Math.Max(taken, 1);
        }
        while (at < length || at == length && endsWithBreak);
        Height = top;
        IsUnfinished = _lines.Exists(static l => l.IsCut);

        void Keep(int moved)
        {
            Take(replaced!, next++, moved, top, palette);
            var line = _lines[^1];
            (at, top, endsWithBreak) = (line.End, top + line.Height, line.Break > 0);
        }

        // Whether a word fits at the end of a line is known once the word is, which the line below has at its start.
        bool IsSettled(List<Line> old, int index) =>
            isSame || (old[index].Break > 0 ? old[index].End <= same : index + 1 < old.Count && old[index + 1].End < same && old[index].Text.GetTextLineBreak() is null);
    }

    /// <summary>Time that is spent on lines below a change before their wrapping is put off.</summary>
    internal static double MostTime { get; set; } = 4;

    /// <summary>Some lines are wrapped as they were before an edit. A flow that replaces this one goes on with them.</summary>
    public bool IsUnfinished { get; private set; }

    private int LongestSourceLine()
    {
        string text = Projection.Display;
        if (text.Length <= LongestLine) return text.Length;
        int longest = 0, from = 0;
        for (int at = text.IndexOf('\n'); at >= 0; at = text.IndexOf('\n', from))
        {
            longest = Math.Max(longest, at - from);
            from = at + 1;
        }
        return Math.Max(longest, text.Length - from);
    }

    private bool HasObject(int from, int to)
    {
        foreach (var (visual, _, _) in Objects!) if (visual >= from && visual < to) return true;
        return false;
    }

    private void FindBackdrops(Palette palette)
    {
        foreach (var run in Projection.Runs)
        {
            const InlineStyle Boxed = InlineStyle.Code | InlineStyle.Keyboard, Marked = InlineStyle.Highlight | InlineStyle.Addition | InlineStyle.Deletion;
            string? background = Role.Kind is TextRoleKind.Code or TextRoleKind.Source ? null : InlineColor.Unpack(run.Color).Background;
            if ((run.Style & (Boxed | Marked)) == 0 && background is null || run.DisplayLength == 0) continue;
            bool boxed = IsBoxed(run);
            int from = ToVisual(run.DisplayStart), to = ToVisual(run.DisplayEnd);
            if (boxed)
            {
                // Take in the padding on both sides.
                if (_insertions.Exists(i => i.Display == run.DisplayStart && i.Kind == InsertionKind.Space)) from = ToVisual(run.DisplayStart);
                if (_insertions.Exists(i => i.Display == run.DisplayEnd && i.Kind == InsertionKind.Space)) to++;
            }
            var own = palette.Theme.Style;
            if (boxed && own?.InlineCodeBack is { A: 0 }) continue;
            var brush = boxed ? own?.InlineCodeBack is { } back ? palette.Brush(back) : palette.Brush("codeBlockBgColor") : background is not null ? palette.CssBrush(background) : run.Style.HasFlag(InlineStyle.Highlight) ? palette.Brush(own?.MarkBack ?? new Rgba(255, 212, 0, 90))
                : palette.Brush(run.Style.HasFlag(InlineStyle.Addition) ? new Rgba(46, 160, 67, 50) : new Rgba(248, 81, 73, 40));
            if (brush is null) continue;
            double inset = Style.Size * 0.2;
            foreach (var bounds in VisualRange(from, to, extendNewlines: false))
            {
                var rect = new Rect(bounds.X, bounds.Y + (bounds.Height - Style.NaturalHeight) / 2 + inset / 2, bounds.Width, Math.Max(1, Style.NaturalHeight - inset));
                Backdrops ??= [];
                // Runs of one span with different looks, such as its markers, form a single box.
                if (Backdrops.Count > 0 && Backdrops[^1] is var last && last.Brush == brush && Math.Abs(last.Bounds.Right - rect.X) < 1.5 && Math.Abs(last.Bounds.Y - rect.Y) < 1)
                    Backdrops[^1] = last with { Bounds = Rect.Union(last.Bounds, rect) };
                else Backdrops.Add(new Backdrop(rect, brush, 3));
            }
        }
    }

    // ---- Mapping -----------------------------------------------------------------------------------------------

    private int ToVisual(int display)
    {
        int visual = display;
        foreach (var insertion in _insertions) if (insertion.Display < display) visual += insertion.Length;
        return visual;
    }

    private int ToDisplay(int visual)
    {
        foreach (var insertion in _insertions)
        {
            if (visual <= insertion.Display) break;
            visual = Math.Max(insertion.Display, visual - insertion.Length);
        }
        return Math.Min(visual, Projection.Display.Length);
    }

    private int LineOf(int visual, bool preferEnd)
    {
        int low = 0, high = _lines.Count - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (_lines[middle].Start <= visual) low = middle;
            else high = middle - 1;
        }
        if (preferEnd && low > 0 && _lines[low].Start == visual && _lines[low - 1].Break == 0) low--;
        return low;
    }

    private static double XOf(in Line line, int visual)
    {
        visual = Math.Clamp(visual, line.Start, line.ContentEnd);
        int moved = line.FormattedAt - line.Start;
        var hit = visual == line.ContentEnd && visual > line.Start ? new CharacterHit(visual + moved - 1, 1) : new CharacterHit(visual + moved, 0);
        return line.X + line.Text.GetDistanceFromCharacterHit(hit);
    }

    private int VisualOf(int index)
    {
        int display = Projection.ToDisplay(index);
        int visual = ToVisual(display);
        if (_options.Composition is { } composition && display == _options.CompositionDisplay) visual = ToVisual(display) + SpacesAt(display) + Math.Clamp(composition.Caret, 0, composition.Text.Length);
        return visual;
    }

    private int SpacesAt(int display)
    {
        int count = 0;
        foreach (var insertion in _insertions)
        {
            if (insertion.Kind == InsertionKind.Composition) break;
            if (insertion.Display == display) count += insertion.Length;
        }
        return count;
    }

    /// <summary>Where the caret stands for a source index, relative to the flow.</summary>
    /// <param name="preferLineEnd">At a soft line break, take the end of the upper line instead of the start of the lower one.</param>
    public Rect Caret(int index, bool preferLineEnd = false)
    {
        int visual = VisualOf(index);
        var line = _lines[LineOf(visual, preferLineEnd)];
        double height = Math.Min(line.Height, Style.NaturalHeight);
        return new Rect(XOf(line, visual), line.Baseline - Style.Ascent, 0, height);
    }

    public int LineAt(int index, bool preferLineEnd = false) => LineOf(VisualOf(index), preferLineEnd);

    public int LineAtY(double y)
    {
        int low = 0, high = _lines.Count - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (_lines[middle].Top <= y) low = middle;
            else high = middle - 1;
        }
        return low;
    }

    /// <summary>The source index at a point, and whether it is the end of a softly wrapped line.</summary>
    public (int Index, bool AtLineEnd) HitTest(double x, int lineIndex)
    {
        var line = _lines[lineIndex];
        var hit = line.Text.GetCharacterHitFromDistance(Math.Max(0, x - line.X));
        int visual = Math.Clamp(hit.FirstCharacterIndex - line.FormattedAt + line.Start + hit.TrailingLength, line.Start, line.ContentEnd);
        bool trailing = hit.TrailingLength > 0;
        bool atEnd = visual == line.ContentEnd && line.Break == 0 && lineIndex + 1 < _lines.Count;
        // The space at which a line wraps belongs to the upper line. A caret behind it would show up on the lower one.
        return (Projection.ToSourceAtHit(ToDisplay(visual), trailing), atEnd);
    }

    /// <summary>Start and end of a line as source indexes.</summary>
    public (int Start, int End) LineRange(int lineIndex)
    {
        var line = _lines[lineIndex];
        return (Projection.ToSource(ToDisplay(line.Start)).Low, Projection.ToSource(ToDisplay(line.ContentEnd)).High);
    }

    /// <summary>True when the point is on a character, not in the empty space behind a line.</summary>
    public ProjectionRun? RunAtPoint(Point point)
    {
        if (point.Y < 0 || point.Y >= Height) return null;
        var line = _lines[LineAtY(point.Y)];
        double x = point.X - line.X;
        if (x < 0 || x > line.Text.Width) return null;
        var hit = line.Text.GetCharacterHitFromDistance(x);
        return Projection.RunAt(ToDisplay(hit.FirstCharacterIndex - line.FormattedAt + line.Start));
    }

    /// <summary>Rectangles that cover a range of source indexes.</summary>
    public IEnumerable<Rect> Range(int start, int end, bool extendNewlines) => VisualRange(ToVisual(Projection.ToDisplay(start)), ToVisual(Projection.ToDisplay(end)), extendNewlines);

    /// <summary>Bounds of a range of the text that is shown, whatever source it stands for.</summary>
    public IEnumerable<Rect> DisplayRange(int start, int end) => VisualRange(ToVisual(start), ToVisual(end), false);

    /// <summary>What the spelling checker gets to see, and what it found.</summary>
    public string? SpellText { get; set; }
    public IReadOnlyList<(int Start, int Length)>? Misspelled { get; set; }

    private IEnumerable<Rect> VisualRange(int from, int to, bool extendNewlines)
    {
        for (int i = LineOf(from, false); i < _lines.Count && _lines[i].Start < Math.Max(to, 1); i++)
        {
            var line = _lines[i];
            int first = Math.Max(from, line.Start), last = Math.Min(to, line.ContentEnd);
            if (last > first)
            {
                foreach (var bounds in line.Text.GetTextBounds(first - line.Start + line.FormattedAt, last - first))
                    yield return new Rect(line.X + bounds.Rectangle.X, line.Top, bounds.Rectangle.Width, line.Height);
            }
            if (extendNewlines && to > line.ContentEnd && line.Break > 0) yield return new Rect(XOf(line, line.ContentEnd), line.Top, Style.Size * 0.4, line.Height);
            if (line.Length == 0) yield break;
        }
    }

    public void DrawBackdrops(DrawingContext dc, Point origin)
    {
        if (Backdrops is null) return;
        foreach (var (bounds, brush, radius) in Backdrops) dc.DrawRoundedRectangle(brush, null, Rect.Offset(bounds, origin.X, origin.Y), radius, radius);
    }

    public void Draw(DrawingContext dc, Point origin)
    {
        foreach (var line in _lines) line.Draw(dc, new Point(origin.X + line.X, origin.Y + line.TextTop));
    }

    public void Dispose()
    {
        for (int i = 0; i < _lines.Count; i++) if (!_given.Contains(i)) _lines[i].Text.Dispose();
        _lines.Clear();
        _pieces.Clear();
    }
}
