namespace MarkText.Revive.Editor;

/// <summary>Code blocks with lines wider than the column, which scroll to the side on their own.</summary>
internal sealed partial class EditorView
{
    private sealed record SidewaysBar(LeafState State, Rect Track, Rect Thumb, double Most);

    private LeafState? _hoveredBar;
    private SidewaysBar? _draggedBar;
    private (double X, double Scroll) _barDragFrom;

    /// <summary>How far a code block can be scrolled.</summary>
    private double MostSideways(double clipWidth, LeafState state) => Math.Max(0, state.WidestLine - clipWidth + CodePadding);

    /// <summary>The widest line of a code block, as far as its lines have been laid out.</summary>
    private void MeasureWidest(LeafState state, UnitRef reference, double width, double before, double clipWidth)
    {
        if (width >= state.WidestLine) state.WidestLine = width;
        else if (before >= state.WidestLine)
        {
            // The widest line itself got shorter.
            foreach (var unit in LayoutOf(reference.Block).Units)
                if (ReferenceEquals(unit.Leaf, reference.Unit.Leaf) && !ReferenceEquals(unit, reference.Unit) && unit.View is TextUnitLayout { IsDisposed: false } other) width = Math.Max(width, other.Flow.WidestLine);
            state.WidestLine = width;
        }
        state.ScrollX = Math.Min(state.ScrollX, MostSideways(clipWidth, state));
    }

    private void ScrollCode(LeafState state, double target, double most)
    {
        target = Snap(Math.Clamp(target, 0, most));
        if (target == state.ScrollX) return;
        state.ScrollX = target;
        Invalidate();
    }

    private SidewaysBar? SidewaysBarOf(Placed placed)
    {
        if (placed.Unit is not { Kind: UnitKind.Code, IsLastOfLeaf: true }) return null;
        var state = LayoutOf(placed.Block).Leaf(placed.Unit.Leaf);
        var layout = (TextUnitLayout)placed.Layout;
        double most = MostSideways(layout.ClipWidth, state);
        if (most < 1) return null;
        const double Height = ScrollPill.Wide + ScrollPill.Edge + 2;
        double left = ColumnLeft + IndentOf(placed.Unit).Left, right = left + layout.Width;
        if (Palette.LineNumbers) left += LineNumberWidth - CodePadding / 2;
        var track = new Rect(left + 4, placed.Y + layout.Height - Height, Math.Max(1, right - left - 8), Height);
        double length = Math.Min(track.Width, Math.Max(36, track.Width * layout.ClipWidth / (layout.ClipWidth + most)));
        return new SidewaysBar(state, track, track with { X = track.X + (track.Width - length) * Math.Min(1, state.ScrollX / most), Width = length }, most);
    }

    private SidewaysBar? SidewaysBarAt(Point point) =>
        UnitUnder(point) is { } placed && SidewaysBarOf(placed) is { } bar && bar.Track.Contains(point) ? bar : null;

    private void DrawSidewaysBars(DrawingContext dc)
    {
        foreach (var placed in _placed)
        {
            if (SidewaysBarOf(placed) is not { } bar) continue;
            bool isDragged = _draggedBar?.State == bar.State, isHovered = isDragged || _hoveredBar == bar.State;
            dc.PushOpacity(isDragged ? 0.55 : isHovered ? 0.42 : 0.28);
            ScrollPill.Draw(dc, bar.Thumb, isHovered ? ScrollPill.Wide : ScrollPill.Slim, Palette.Brush("editorColor"), Palette.PixelsPerDip);
            dc.Pop();
        }
    }

    private void SetHoveredBar(LeafState? state)
    {
        if (_hoveredBar == state) return;
        _hoveredBar = state;
        Invalidate();
    }

    private bool ClickSidewaysBar(Point point)
    {
        if (SidewaysBarAt(point) is not { } bar) return false;
        if (!bar.Thumb.Contains(point))
        {
            ScrollCode(bar.State, bar.State.ScrollX + bar.Track.Width * (point.X < bar.Thumb.X ? -0.9 : 0.9), bar.Most);
            return true;
        }
        if (CaptureMouse()) (_draggedBar, _barDragFrom) = (bar, (point.X, bar.State.ScrollX));
        Invalidate();
        return true;
    }

    private void DragSidewaysBar(Point point)
    {
        var bar = _draggedBar!;
        double room = bar.Track.Width - bar.Thumb.Width;
        if (room > 0) ScrollCode(bar.State, _barDragFrom.Scroll + (point.X - _barDragFrom.X) * bar.Most / room, bar.Most);
    }

    /// <summary>Scrolls a wide code block so that the caret in it can be seen.</summary>
    private void RevealSideways()
    {
        if (PlacedAt(Session.Caret) is not { Unit.Kind: UnitKind.Code, Layout: TextUnitLayout layout } placed || double.IsInfinity(layout.ClipWidth)) return;
        var state = LayoutOf(placed.Block).Leaf(placed.Unit.Leaf);
        double x = layout.Caret(new Place(placed.ToLocal(Session.Caret), _caretAtLineEnd)).X - layout.Origin.X + state.ScrollX;
        double least = x - layout.ClipWidth + CodePadding, most = MostSideways(layout.ClipWidth, state);
        if (state.ScrollX < least) ScrollCode(state, least, most);
        else if (state.ScrollX > x - CodePadding) ScrollCode(state, x - CodePadding, most);
    }
}
