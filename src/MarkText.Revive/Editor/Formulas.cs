using System.Globalization;
using MarkText.Revive.Core.Mathematics;

namespace MarkText.Revive.Editor;

/// <summary>Draws formulas with the Latin Modern Math font that comes with the program.</summary>
internal static class FormulaRenderer
{
    private const int MostKept = 2000;
    private static readonly Dictionary<(string Source, bool IsDisplay, int FirstNumber, string? References), Rendered> s_cache = [];
    private static readonly Lazy<GlyphTypeface> s_font = new(static () => new GlyphTypeface(new Uri(Path.Combine(AppContext.BaseDirectory, "Fonts", "latinmodern-math.otf"))));
    private static readonly Typeface s_text = new(Fonts.Family("Open Sans", "Open Sans", false), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    /// <summary>KaTeX sets formulas this much larger than the text around them, so their letters look equally large.</summary>
    public const double Scale = 1.21;

    /// <param name="Reference">The label of a formula that only refers to another one.</param>
    public sealed record Rendered(string? Error, MathBox? Body, List<(MathBox Box, double Y)> Tags, string? Reference = null);

    /// <param name="labels">What references point to, for a formula that has some.</param>
    public static Rendered Get(string source, bool isDisplay, int firstNumber, EquationLabels? labels = null)
    {
        string? references = labels?.KeyOf(EquationLabels.ReferencesIn(source));
        // Pages are laid out on a thread of their own.
        lock (s_cache) if (s_cache.TryGetValue((source, isDisplay, firstNumber, references), out var known)) return known;
        Rendered rendered;
        var formula = Formula.Parse(source, isDisplay);
        if (labels is not null) formula.Resolve(labels);
        if (formula.Error is not null) rendered = new Rendered(formula.Error, null, []);
        else
        {
            var (body, tags) = formula.Layout(Measure, firstNumber);
            rendered = new Rendered(null, body, tags, isDisplay ? null : formula.OnlyReference);
        }
        lock (s_cache)
        {
            // Formulas are small, so forgetting all of them now and then is simpler than keeping track of their use.
            if (s_cache.Count >= MostKept) s_cache.Clear();
            return s_cache[(source, isDisplay, firstNumber, references)] = rendered;
        }
    }

    private static FormattedText Text(string text, double size, bool isBold, bool isItalic, Brush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(s_text.FontFamily, isItalic ? FontStyles.Italic : FontStyles.Normal, isBold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal), size, brush, 1);

    private static (double, double, double) Measure(string text, bool isBold, bool isItalic)
    {
        const double Size = 100;
        var formatted = Text(text, Size, isBold, isItalic, Brushes.Black);
        return (formatted.WidthIncludingTrailingWhitespace / Size, formatted.Baseline * 0.85 / Size, (formatted.Height - formatted.Baseline) * 0.85 / Size);
    }

    /// <param name="origin">Left end of the baseline.</param>
    public static void Draw(DrawingContext dc, MathBox box, Point origin, double size, Brush brush, Func<string, Brush?> color)
    {
        var canvas = new Canvas(dc, origin, size, brush, color);
        box.Draw(canvas);
        canvas.Flush();
    }

    private sealed class Canvas(DrawingContext dc, Point origin, double em, Brush brush, Func<string, Brush?> color) : IMathCanvas
    {
        private readonly List<ushort> _glyphs = [];
        private readonly List<Point> _offsets = [];
        private double _size;
        private string? _color;

        private Brush BrushOf(string? name) => name is null ? brush : color(name) ?? brush;

        public void Glyph(ushort glyph, double x, double y, double size, string? name)
        {
            if (size != _size || name != _color) Flush();
            (_size, _color) = (size, name);
            _glyphs.Add(glyph);
            _offsets.Add(new Point(x * em, -y * em));
        }

        public void Flush()
        {
            if (_glyphs.Count == 0) return;
            var run = new GlyphRun(s_font.Value, 0, false, _size * em, 1, [.. _glyphs], origin, new double[_glyphs.Count], [.. _offsets], null, null, null, null, null);
            dc.DrawGlyphRun(BrushOf(_color), run);
            _glyphs.Clear();
            _offsets.Clear();
        }

        public void Text(string text, double x, double y, double size, bool isBold, bool isItalic, string? name)
        {
            var formatted = FormulaRenderer.Text(text, size * em, isBold, isItalic, BrushOf(name));
            dc.DrawText(formatted, new Point(origin.X + x * em, origin.Y + y * em - formatted.Baseline));
        }

        public void Rectangle(double x, double y, double width, double height, string? name)
        {
            // Thin lines must not fade away between two pixels.
            double thinnest = 0.8;
            if (height * em < thinnest && height > 0) (y, height) = (y - (thinnest / em - height) / 2, thinnest / em);
            if (width * em < thinnest && width > 0) width = thinnest / em;
            Flush();
            dc.DrawRectangle(BrushOf(name), null, new Rect(origin.X + x * em, origin.Y + y * em, width * em, height * em));
        }

        public void Line(double x1, double y1, double x2, double y2, double thickness, string? name) =>
            dc.DrawLine(new Pen(BrushOf(name), Math.Max(0.8, thickness * em)), new Point(origin.X + x1 * em, origin.Y + y1 * em), new Point(origin.X + x2 * em, origin.Y + y2 * em));
    }
}

/// <summary>A formula in a line of text, or on a line of its own in display style.</summary>
internal sealed class FormulaVisual : InlineVisual
{
    private readonly FormulaRenderer.Rendered _formula;
    private readonly FormattedText? _error;
    private readonly Brush _brush;
    private readonly Func<string, Brush?> _color;
    private readonly double _size, _left, _tagWidth;

    public override bool LooksLike(InlineVisual other) =>
        other is FormulaVisual formula && ReferenceEquals(formula._formula, _formula) && ReferenceEquals(formula._brush, _brush) && (formula._size, formula._left, formula.Width, formula.Height) == (_size, _left, Width, Height);

    public FormulaVisual(Palette palette, string source, bool isDisplay, double textSize, Brush brush, double maxWidth, string invalid, int? firstNumber = null, EquationLabels? labels = null)
    {
        FirstNumber = firstNumber;
        HasReferences = labels is not null;
        _formula = FormulaRenderer.Get(source, isDisplay, firstNumber ?? 1, labels);
        Reference = _formula.Reference is { } label && labels!.Has(label) ? label : null;
        _brush = Reference is null ? brush : palette.Brush("linkColor");
        _color = palette.CssBrush;
        if (_formula.Body is not { } body)
        {
            _error = new FormattedText($"<{invalid}>", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(palette.CodeFont, FontStyles.Italic, FontWeights.Normal, FontStretches.Normal), 14 * palette.Zoom, palette.Brush("deleteColor"), null, palette.Formatting, palette.PixelsPerDip);
            ErrorText = _formula.Error;
            (Width, Height, Baseline) = (_error.WidthIncludingTrailingWhitespace, _error.Height, _error.Baseline);
            return;
        }
        _size = textSize * FormulaRenderer.Scale;
        _tagWidth = _formula.Tags.Count > 0 ? _formula.Tags.Max(static t => t.Box.Width) + 1 : 0;
        // Too wide for the column: smaller is more useful than cut off.
        double width = (body.Width + _tagWidth) * _size;
        if (width > maxWidth) _size *= maxWidth / width;
        double padding = isDisplay ? textSize * 0.3 : 0;
        (Height, Baseline) = ((body.Height + body.Depth) * _size + padding * 2, body.Height * _size + padding);
        Width = isDisplay ? maxWidth : body.Width * _size;
        _left = isDisplay ? (maxWidth - body.Width * _size) / 2 : 0;
        if (_tagWidth > 0) _left = Math.Max(0, Math.Min(_left, maxWidth - (body.Width + _tagWidth) * _size));
    }

    public string? ErrorText { get; }

    /// <summary>Number of its first equation, if it has numbers. Formulas above can change it.</summary>
    public int? FirstNumber { get; }

    /// <summary>Shows numbers of other formulas.</summary>
    public bool HasReferences { get; }

    /// <summary>The label of the formula that this one is a link to.</summary>
    public string? Reference { get; }
    public override double Width { get; }
    public override double Height { get; }
    public override double Baseline { get; }

    public override void Draw(DrawingContext dc, Point origin)
    {
        if (_error is not null)
        {
            dc.DrawText(_error, origin);
            return;
        }
        FormulaRenderer.Draw(dc, _formula.Body!, new Point(origin.X + _left, origin.Y + Baseline), _size, _brush, _color);
        foreach (var (tag, y) in _formula.Tags) FormulaRenderer.Draw(dc, tag, new Point(origin.X + Width - tag.Width * _size, origin.Y + Baseline + y * _size), _size, _brush, _color);
    }
}
