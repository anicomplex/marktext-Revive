using MarkText.Revive.Core.Highlighting;

namespace MarkText.Revive.Editor;

/// <summary>A place in a unit: a source offset and, at a soft line break, which of the two lines is meant.</summary>
internal readonly record struct Place(int Offset, bool AtLineEnd = false);

/// <summary>
/// The measured form of one <see cref="EditorUnit"/>. Offsets are relative to the start the unit had when it was built,
/// so a layout stays valid when text before it changes. Points are relative to the content box of the unit.
/// </summary>
internal abstract class UnitLayout : IDisposable
{
    public int Version { get; init; }
    public double Width { get; init; }
    public int BuiltStart { get; init; }
    public int LinksVersion { get; init; }

    public TextRole Role { get; init; }

    /// <summary>Set for units that look different while the caret is inside them, or anywhere in their leaf block.</summary>
    public bool? ForCaretInside { get; init; }
    public bool? ForActiveLeaf { get; init; }
    public Composition? Composition { get; init; }

    /// <summary>Set when something it shows, such as a picture, has changed.</summary>
    public bool IsStale { get; set; }
    public bool IsDisposed { get; private set; }

    /// <summary>Set while text far below an edit still waits to be wrapped again.</summary>
    public virtual bool IsUnfinished => false;

    public double Height { get; protected set; }

    public UnitVisual? Visual { get; set; }

    /// <summary>Place in the list of layouts that may be given up, and how much this one weighs there.</summary>
    public LinkedListNode<UnitLayout>? Measured { get; set; }
    public virtual int Size => 100;

    public virtual bool DependsOnLinks => false;

    /// <summary>Whether the layout still fits after the caret moved, relative to the unit's current start, or -1 when it is elsewhere.</summary>
    public virtual bool IsProjectedFor(int caretA, int caretB) => true;

    public virtual void DrawBack(DrawingContext dc) { }
    public abstract void Draw(DrawingContext dc);
    public abstract Rect Caret(Place place);
    public abstract Place HitTest(Point point);
    public abstract IEnumerable<Rect> Range(int start, int end, bool extendNewlines);

    /// <summary>One line up or down, or null when that leaves the unit.</summary>
    public virtual Place? MoveLine(Place place, double x, int direction) => null;

    public virtual Place EnterLine(double x, bool fromTop) => HitTest(new Point(x, fromTop ? 0 : Height - 0.5));
    public abstract (int Start, int End) LineRange(Place place);

    /// <summary>The run under the mouse, for links, pictures and formulas.</summary>
    public virtual (ProjectionRun Run, Rect Bounds, int Offset, TextFlow Flow)? RunAt(Point point) => null;
    public virtual IEnumerable<(TextFlow Flow, Point Origin)> Flows => [];
    public virtual void Dispose() => IsDisposed = true;
}

/// <summary>The drawn form of a unit: backgrounds below the selection, text above it.</summary>
internal sealed class UnitVisual
{
    public DrawingVisual Back { get; } = new();
    public DrawingVisual Front { get; } = new();
    public int DecorationKey { get; set; }
    public bool IsDrawn { get; set; }
    public double Opacity { get; set; } = 1;
}

/// <summary>A paragraph, heading, blank line, source line, or a run of code lines.</summary>
internal sealed class TextUnitLayout : UnitLayout
{
    private readonly TextFlow _flow;
    private readonly UnitText _text;
    private readonly Point _origin;
    private readonly long _revealKey;
    private readonly double _bottom;

    /// <param name="origin">Where the text starts inside the unit, for padding.</param>
    public TextUnitLayout(TextFlow flow, UnitText text, Point origin = default, double bottom = 0)
    {
        _flow = flow;
        _text = text;
        _origin = origin;
        _bottom = bottom;
        _revealKey = flow.Projection.Revealed;
        Height = origin.Y + flow.Height + bottom;
        DependsOnLinks = text.Text.Contains('[');
    }

    public override bool IsUnfinished => _flow.IsUnfinished;
    public TextFlow Flow => _flow;
    public Point Origin => _origin;
    public override int Size => 100 + _text.Text.Length;

    /// <summary>How far long code lines are scrolled to the side.</summary>
    public Func<double>? ScrollX { get; init; }
    public double ClipWidth { get; init; } = double.PositiveInfinity;
    public LineState? StartState { get; init; }
    public string? Language { get; init; }

    private double Shift => ScrollX?.Invoke() ?? 0;

    public override bool DependsOnLinks { get; }

    public override bool IsProjectedFor(int caretA, int caretB) =>
        _flow.Projection.RevealKey(caretA < 0 ? -1 : _text.FromSource(caretA), caretB < 0 ? -1 : _text.FromSource(caretB)) == _revealKey;

    public override void DrawBack(DrawingContext dc) => _flow.DrawBackdrops(dc, _origin);

    public override void Draw(DrawingContext dc)
    {
        if (double.IsInfinity(ClipWidth))
        {
            _flow.Draw(dc, _origin);
            return;
        }
        dc.PushClip(new RectangleGeometry(new Rect(_origin.X, 0, Math.Max(0, ClipWidth), Height)));
        _flow.Draw(dc, new Point(_origin.X - Shift, _origin.Y));
        dc.Pop();
    }

    public override Rect Caret(Place place) => Rect.Offset(_flow.Caret(_text.FromSource(place.Offset), place.AtLineEnd), _origin.X - Shift, _origin.Y);

    public override Place HitTest(Point point) => At(point.X, _flow.LineAtY(point.Y - _origin.Y));

    private Place At(double x, int line)
    {
        var (index, atEnd) = _flow.HitTest(x - _origin.X + Shift, line);
        return new Place(_text.ToSource(index), atEnd);
    }

    public override IEnumerable<Rect> Range(int start, int end, bool extendNewlines)
    {
        foreach (var rect in _flow.Range(_text.FromSource(start), _text.FromSource(end), extendNewlines))
        {
            var moved = Rect.Offset(rect, _origin.X - Shift, _origin.Y);
            if (!double.IsInfinity(ClipWidth)) moved = Rect.Intersect(moved, new Rect(_origin.X, 0, Math.Max(0, ClipWidth), Height));
            if (!moved.IsEmpty) yield return moved;
        }
    }

    public override Place? MoveLine(Place place, double x, int direction)
    {
        int line = _flow.LineAt(_text.FromSource(place.Offset), place.AtLineEnd) + direction;
        return line < 0 || line >= _flow.Lines.Count ? null : At(x, line);
    }

    public override Place EnterLine(double x, bool fromTop) => At(x, fromTop ? 0 : _flow.Lines.Count - 1);

    public override (int Start, int End) LineRange(Place place)
    {
        var (start, end) = _flow.LineRange(_flow.LineAt(_text.FromSource(place.Offset), place.AtLineEnd));
        return (_text.ToSource(start), _text.ToSource(end));
    }

    public override (ProjectionRun Run, Rect Bounds, int Offset, TextFlow Flow)? RunAt(Point point)
    {
        var local = new Point(point.X - _origin.X + Shift, point.Y - _origin.Y);
        if (_flow.RunAtPoint(local) is not { } run) return null;
        var bounds = _flow.Range(run.Start, run.End, false).FirstOrDefault();
        return (run, bounds.IsEmpty ? bounds : Rect.Offset(bounds, _origin.X - Shift, _origin.Y), _text.ToSource(run.Start), _flow);
    }

    public override IEnumerable<(TextFlow Flow, Point Origin)> Flows => [(_flow, _origin)];
    public override void Dispose()
    {
        base.Dispose();
        _flow.Dispose();
    }
}

/// <summary>A row of a table. Its cells share the column widths of the whole table.</summary>
internal sealed class TableRowLayout : UnitLayout
{
    private readonly record struct Cell(TextFlow Flow, UnitText Text, Segment Source, double X, double Width);

    private readonly List<Cell> _cells = [];
    private readonly Palette _palette;
    private readonly int _row;
    private readonly bool _isLast;
    public const double PaddingX = 13, PaddingY = 6;

    /// <param name="row">Number of the row, the header being the first with a zero.</param>
    public TableRowLayout(Palette palette, int row, bool isLast)
    {
        _palette = palette;
        _row = row;
        _isLast = isLast;
    }

    public double TableWidth { get; private set; }
    public required double[] Columns { get; init; }
    public required ColumnAlignment[] Alignments { get; init; }
    public override bool IsUnfinished => _cells.Exists(static c => c.Flow.IsUnfinished);
    public TextFlow? FlowAt(int column) => column < _cells.Count ? _cells[column].Flow : null;

    public void Add(TextFlow flow, UnitText text, Segment source)
    {
        double x = TableWidth, width = Columns[_cells.Count];
        _cells.Add(new Cell(flow, text, source, x, width));
        TableWidth += width;
        Height = Math.Max(Height, flow.Height + 2 * PaddingY * _palette.Unit);
    }

    public void Finish()
    {
        for (int i = _cells.Count; i < Columns.Length; i++) TableWidth += Columns[i];
        Height = Math.Ceiling(Math.Max(Height, _palette.TypographyOf.LineHeight + 2 * PaddingY * _palette.Unit) * _palette.PixelsPerDip) / _palette.PixelsPerDip;
    }

    public override bool DependsOnLinks => _cells.Exists(static c => c.Text.Text.Contains('['));

    public override bool IsProjectedFor(int caretA, int caretB)
    {
        foreach (var cell in _cells)
            if (cell.Flow.Projection.RevealKey(In(cell, caretA), In(cell, caretB)) != cell.Flow.Projection.Revealed) return false;
        return true;

        static int In(Cell cell, int caret) => caret < cell.Source.Start || caret > cell.Source.End ? -1 : cell.Text.FromSource(caret);
    }

    private Point OriginOf(Cell cell) => new(cell.X + PaddingX * _palette.Unit, PaddingY * _palette.Unit);

    public override void DrawBack(DrawingContext dc)
    {
        double line = 1 / _palette.PixelsPerDip * Math.Max(1, Math.Round(_palette.PixelsPerDip));
        var brush = _palette.Brush("tableBorderColor");
        if (_palette.Theme.Style is { } style && (_row == 0 ? style.TableHeaderBack : _row % 2 == 0 ? style.TableEvenBack : null) is { A: > 0 } back) dc.DrawRectangle(_palette.Brush(back), null, new Rect(0, 0, TableWidth, Height));
        dc.DrawRectangle(brush, null, new Rect(0, 0, TableWidth + line, line));
        if (_isLast) dc.DrawRectangle(brush, null, new Rect(0, Height, TableWidth + line, line));
        double x = 0;
        dc.DrawRectangle(brush, null, new Rect(0, 0, line, Height));
        foreach (double width in Columns) dc.DrawRectangle(brush, null, new Rect(x += width, 0, line, Height));
        foreach (var cell in _cells) cell.Flow.DrawBackdrops(dc, OriginOf(cell));
    }

    public override void Draw(DrawingContext dc)
    {
        foreach (var cell in _cells) cell.Flow.Draw(dc, OriginOf(cell));
    }

    private int CellAt(int offset)
    {
        for (int i = 0; i + 1 < _cells.Count; i++) if (offset < _cells[i + 1].Source.Start) return i;
        return _cells.Count - 1;
    }

    private int CellAtX(double x)
    {
        for (int i = 0; i < _cells.Count - 1; i++) if (x < _cells[i].X + _cells[i].Width) return i;
        return _cells.Count - 1;
    }

    public (int Column, Rect Bounds) CellBounds(int offset)
    {
        int index = CellAt(offset);
        return (index, new Rect(_cells[index].X, 0, _cells[index].Width, Height));
    }

    public override Rect Caret(Place place)
    {
        var cell = _cells[CellAt(place.Offset)];
        var origin = OriginOf(cell);
        return Rect.Offset(cell.Flow.Caret(cell.Text.FromSource(place.Offset), place.AtLineEnd), origin.X, origin.Y);
    }

    public override Place HitTest(Point point)
    {
        var cell = _cells[CellAtX(point.X)];
        return At(cell, point.X, cell.Flow.LineAtY(point.Y - OriginOf(cell).Y));
    }

    private Place At(Cell cell, double x, int line)
    {
        var (index, atEnd) = cell.Flow.HitTest(x - OriginOf(cell).X, line);
        return new Place(cell.Text.ToSource(index), atEnd);
    }

    public override IEnumerable<Rect> Range(int start, int end, bool extendNewlines)
    {
        foreach (var cell in _cells)
        {
            int from = Math.Max(start, cell.Source.Start), to = Math.Min(end, cell.Source.End);
            // A selection over several cells marks them as a whole.
            if (start < cell.Source.Start && end > cell.Source.End || start <= cell.Source.Start && end >= cell.Source.End && (start < cell.Source.Start || end > cell.Source.End))
            {
                yield return new Rect(cell.X, 0, cell.Width, Height);
                continue;
            }
            if (from >= to) continue;
            var origin = OriginOf(cell);
            foreach (var rect in cell.Flow.Range(cell.Text.FromSource(from), cell.Text.FromSource(to), false)) yield return Rect.Offset(rect, origin.X, origin.Y);
        }
    }

    public override Place? MoveLine(Place place, double x, int direction)
    {
        var cell = _cells[CellAt(place.Offset)];
        int line = cell.Flow.LineAt(cell.Text.FromSource(place.Offset), place.AtLineEnd) + direction;
        return line < 0 || line >= cell.Flow.Lines.Count ? null : At(cell, x, line);
    }

    public override Place EnterLine(double x, bool fromTop)
    {
        var cell = _cells[CellAtX(x)];
        return At(cell, x, fromTop ? 0 : cell.Flow.Lines.Count - 1);
    }

    public override (int Start, int End) LineRange(Place place)
    {
        var cell = _cells[CellAt(place.Offset)];
        var (start, end) = cell.Flow.LineRange(cell.Flow.LineAt(cell.Text.FromSource(place.Offset), place.AtLineEnd));
        return (cell.Text.ToSource(start), cell.Text.ToSource(end));
    }

    public override (ProjectionRun Run, Rect Bounds, int Offset, TextFlow Flow)? RunAt(Point point)
    {
        if (point.X < 0 || point.X > TableWidth) return null;
        var cell = _cells[CellAtX(point.X)];
        var origin = OriginOf(cell);
        if (cell.Flow.RunAtPoint(new Point(point.X - origin.X, point.Y - origin.Y)) is not { } run) return null;
        return (run, Rect.Offset(cell.Flow.Range(run.Start, run.End, false).FirstOrDefault(), origin.X, origin.Y), cell.Text.ToSource(run.Start), cell.Flow);
    }

    public override IEnumerable<(TextFlow Flow, Point Origin)> Flows => _cells.Select(c => (c.Flow, OriginOf(c)));

    public override void Dispose()
    {
        base.Dispose();
        foreach (var cell in _cells) cell.Flow.Dispose();
    }
}

/// <summary>A unit without text: a rule, a rendered diagram, formula or HTML block.</summary>
internal sealed class DrawnLayout : UnitLayout
{
    private readonly Action<DrawingContext> _draw;
    private readonly int _offset;

    public DrawnLayout(double height, int offset, Action<DrawingContext> draw)
    {
        Height = height;
        _offset = offset;
        _draw = draw;
    }

    /// <summary>What was rendered, compared to notice a finished picture or diagram.</summary>
    public object? Content { get; init; }

    public override void Draw(DrawingContext dc) => _draw(dc);
    public override Rect Caret(Place place) => new(0, 0, 0, Math.Min(Height, 24));
    public override Place HitTest(Point point) => new(_offset);
    public override IEnumerable<Rect> Range(int start, int end, bool extendNewlines) => start <= _offset && end > _offset ? [new Rect(0, 0, Width, Height)] : [];
    public override (int Start, int End) LineRange(Place place) => (_offset, _offset);
    public override IEnumerable<(TextFlow Flow, Point Origin)> Flows => Content is Preview preview ? preview.Flows : [];

    public override (ProjectionRun Run, Rect Bounds, int Offset, TextFlow Flow)? RunAt(Point point)
    {
        foreach (var (flow, origin) in Flows)
            if (flow.RunAtPoint(new Point(point.X - origin.X, point.Y - origin.Y)) is { } run)
                return (run, Rect.Offset(flow.Range(run.Start, run.End, false).FirstOrDefault(), origin.X, origin.Y), _offset, flow);
        return null;
    }

    public override void Dispose()
    {
        base.Dispose();
        (Content as IDisposable)?.Dispose();
    }
}
