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
}

/// <summary>
/// Lines of one piece of text. Three coordinates meet here: source indexes, display positions of the projection and
/// visual positions, which also count what only the view adds, such as the padding of inline code.
/// </summary>
internal sealed class TextFlow : IDisposable
{
    internal readonly record struct Line(TextLine Text, int Start, int Length, int Break, double Top, double Height, double X, double TextTop, double Baseline)
    {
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

    private static readonly TextFormatter s_display = TextFormatter.Create(TextFormattingMode.Display);
    private static readonly TextFormatter s_ideal = TextFormatter.Create(TextFormattingMode.Ideal);

    private readonly List<Insertion> _insertions = [];
    private readonly List<Line> _lines = [];
    private readonly FlowOptions _options;

    public TextFlow(Palette palette, Projection projection, TextRole role, double width, FlowOptions options = default)
    {
        Projection = projection;
        Role = role;
        _options = options;
        Style = palette.Style(role);
        Width = width;
        var pieces = Compose(palette, projection, out int length);
        VisualLength = length;
        Format(palette, pieces, length);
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
            if (boxed && !IsBoxed(Neighbour(i, -1))) Space(run.DisplayStart);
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
            if (boxed && !IsBoxed(Neighbour(i, 1))) Space(run.DisplayEnd);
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

        void Space(int display)
        {
            _insertions.Add(new Insertion(display, 1, InsertionKind.Space));
            pieces.Add(new Piece(visual++, 1, new SpaceRun(Style.Size * 0.28, palette.Run(Role, InlineStyle.Code, null))));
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

    private sealed class SpaceRun(double width, RunProperties properties) : TextEmbeddedObject
    {
        public override LineBreakCondition BreakBefore => LineBreakCondition.BreakRestrained;
        public override LineBreakCondition BreakAfter => LineBreakCondition.BreakRestrained;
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
            return piece.Run ?? new TextCharacters(piece.Text, piece.Offset + skip, piece.Length - skip, piece.Properties);
        }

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

    private void Format(Palette palette, List<Piece> pieces, int length)
    {
        var properties = palette.Run(Role, InlineStyle.None, null);
        var source = new Source(pieces, length, properties) { PixelsPerDip = palette.PixelsPerDip };
        bool wrap = _options.Wrap || LongestSourceLine() > LongestLine;
        double tab = palette.TabSize * palette.Measure(" ", properties).Total;
        var paragraph = new Paragraph(properties, wrap, tab, palette.Direction);
        var formatter = palette.Formatting == TextFormattingMode.Display ? s_display : s_ideal;
        var cache = new TextRunCache();
        TextLineBreak? lineBreak = null;
        double width = Math.Max(Width, 1), top = 0, scale = palette.PixelsPerDip;
        int at = 0;
        bool endsWithBreak;
        do
        {
            // NoWrap still trims the measured width, so give such lines all the room they may need.
            var text = formatter.FormatLine(source, at, wrap ? width : 1_000_000, paragraph, lineBreak, cache);
            lineBreak = text.GetTextLineBreak();
            int breakLength = at + text.Length > length ? at + text.Length - length : text.NewlineLength;
            int taken = Math.Min(text.Length, length - at);
            endsWithBreak = text.NewlineLength > 0 && at + text.Length <= length;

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
            double x = _options.Alignment switch
            {
                ColumnAlignment.Center => Math.Max(0, (width - text.Width) / 2),
                ColumnAlignment.Right => Math.Max(0, width - text.Width),
                _ when palette.Direction == FlowDirection.RightToLeft && wrap => Math.Max(0, width - text.Width),
                _ => 0,
            };
            _lines.Add(new Line(text, at, taken, endsWithBreak ? text.NewlineLength : 0, top, height, x, baseline - text.Baseline, baseline));
            WidestLine = Math.Max(WidestLine, text.WidthIncludingTrailingWhitespace);
            top += height;
            at += Math.Max(taken, 1);
        }
        while (at < length || at == length && endsWithBreak);
        Height = top;
    }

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
            var brush = boxed ? palette.Brush("codeBgColor") : background is not null ? palette.CssBrush(background) : run.Style.HasFlag(InlineStyle.Highlight) ? palette.Brush(new Rgba(255, 212, 0, 90))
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
        var hit = visual == line.ContentEnd && visual > line.Start ? new CharacterHit(visual - 1, 1) : new CharacterHit(visual, 0);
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
        int visual = Math.Clamp(hit.FirstCharacterIndex + hit.TrailingLength, line.Start, line.ContentEnd);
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
        return Projection.RunAt(ToDisplay(hit.FirstCharacterIndex));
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
                foreach (var bounds in line.Text.GetTextBounds(first, last - first))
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
        foreach (var line in _lines) line.Text.Draw(dc, new Point(origin.X + line.X, origin.Y + line.TextTop), InvertAxes.None);
    }

    public void Dispose()
    {
        foreach (var line in _lines) line.Text.Dispose();
        _lines.Clear();
    }
}
