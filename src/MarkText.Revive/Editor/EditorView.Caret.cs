using System.Windows.Automation.Peers;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using MarkText.Revive.Core.Search;

namespace MarkText.Revive.Editor;

internal sealed partial class EditorView
{
    [DllImport("user32.dll")]
    private static extern uint GetCaretBlinkTime();

    private readonly DispatcherTimer _blink = new(DispatcherPriority.Background);
    private bool _caretAtLineEnd;
    private bool _showsCaret;
    private double _caretHeight, _caretWidth;
    private double? _desiredX;

    private void InitializeCaret()
    {
        uint time = GetCaretBlinkTime();
        _blink.Interval = TimeSpan.FromMilliseconds(time is 0 or uint.MaxValue ? 1_000_000 : time);
        _blink.Tick += (_, _) => _caretVisual.Opacity = _caretVisual.Opacity > 0 ? 0 : 1;
    }

    /// <summary>Shows the caret and reveals markers without keyboard focus, for screenshots and tests.</summary>
    public void ForceCaret()
    {
        _showsCaret = true;
        Invalidate();
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        RestartBlink();
        FocusInputMethod();
        Invalidate();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        _blink.Stop();
        CancelComposition();
        // A menu or the find bar takes the focus only for a moment. The document keeps its look meanwhile.
        _showsCaret = true;
        PlaceCaret();
    }

    private void RestartBlink()
    {
        _caretVisual.Opacity = 1;
        _blink.Stop();
        if (IsKeyboardFocused) _blink.Start();
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        _caretAtLineEnd = false;
        RestartBlink();
        Invalidate();
        Announce(AutomationEvents.TextPatternOnTextSelectionChanged);
    }

    private Placed? PlacedAt(int offset)
    {
        EnsureValid();
        var unit = Session.Locate(offset);
        foreach (var placed in _placed) if (placed.Block == unit.Block && placed.Index == unit.Index) return placed;
        return null;
    }

    /// <summary>Caret position relative to this element, or null while it is scrolled out of view.</summary>
    public Rect? CaretBounds(int offset, bool atLineEnd = false)
    {
        if (PlacedAt(offset) is not { } placed) return null;
        var rect = placed.Layout.Caret(new Place(placed.ToLocal(offset), atLineEnd));
        return Rect.Offset(rect, ColumnLeft + IndentOf(placed.Unit).Left, placed.Y);
    }

    // ---- Assistive technology ----------------------------------------------------------------------------------

    protected override AutomationPeer OnCreateAutomationPeer() => new EditorAutomationPeer(this);

    private void Announce(AutomationEvents what)
    {
        if (AutomationPeer.ListenerExists(what)) UIElementAutomationPeer.FromElement(this)?.RaiseAutomationEvent(what);
    }

    /// <summary>The line on the screen that holds a position, or null while that is out of view.</summary>
    internal (int Start, int End)? LineAround(int offset)
    {
        EnsureValid();
        if (PlacedAt(offset) is not { } placed) return null;
        var (start, end) = placed.Layout.LineRange(new Place(placed.ToLocal(offset)));
        int shift = offset - placed.ToLocal(offset);
        // What follows the last line of a unit belongs to it, so that lines cover the text without gaps.
        int next = end + shift;
        return offset < start + shift || offset > next ? null : (start + shift, next >= placed.Origin + placed.Unit.End ? NextLine(next) : next);

        int NextLine(int at) => Session.Text.LineOf(at) + 1 < Session.Text.LineCount ? Session.Text.LineStart(Session.Text.LineOf(at) + 1) : Session.Text.Length;
    }

    internal IEnumerable<Rect> BoundsOf(int start, int end)
    {
        EnsureValid();
        foreach (var placed in _placed)
        {
            int from = placed.Origin + placed.Unit.Start, to = placed.Origin + placed.Unit.End;
            if (to < start || from > end) continue;
            double x = ColumnLeft + IndentOf(placed.Unit).Left;
            foreach (var rect in placed.Layout.Range(placed.ToLocal(Math.Max(from, start)), placed.ToLocal(Math.Min(to, end)), false))
            {
                var bounds = Rect.Intersect(Rect.Offset(rect, x, placed.Y), new Rect(RenderSize));
                if (!bounds.IsEmpty) yield return bounds;
            }
        }
    }

    internal void ScrollToOffset(int offset)
    {
        EnsureValid();
        if (CaretBounds(offset) is { } bounds && bounds.Top >= 0 && bounds.Bottom <= ActualHeight) return;
        var unit = Session.Locate(offset);
        if (unit.Index < 0) return;
        StopAnimation();
        SetAnchor((unit.Block, unit.Index), -ActualHeight * 0.3);
        UpdateViewport();
    }

    private void PlaceCaret()
    {
        var bounds = CaretBounds(Session.Caret, _caretAtLineEnd);
        if (bounds is not { } rect || !IsKeyboardFocused && !_showsCaret || !IsKeyboardFocused && !Session.Selection.IsEmpty)
        {
            _caretVisual.Offset = new Vector(-10000, 0);
            return;
        }
        double width = Math.Max(1, Snap(Math.Max(SystemParameters.CaretWidth, 1.25 * Palette.Zoom)));
        if (_caretHeight != rect.Height || _caretWidth != width || _caretBrush != Palette.Brush("editorColor"))
        {
            (_caretHeight, _caretWidth, _caretBrush) = (rect.Height, width, Palette.Brush("editorColor"));
            using var dc = _caretVisual.RenderOpen();
            dc.DrawRectangle(_caretBrush, null, new Rect(0, 0, width, rect.Height));
        }
        _caretVisual.Offset = new Vector(Snap(rect.X), Snap(rect.Y));
        MoveInputMethodWindow(rect);
    }

    private Brush? _caretBrush;

    /// <summary>Where the caret is drawn, for tests.</summary>
    internal Vector CaretPosition => _caretVisual.Offset;
    internal IReadOnlyList<Placed> PlacedUnits => _placed;

    /// <summary>Scrolls just far enough to show the caret with some context around it.</summary>
    public void RevealCaret(bool center = false)
    {
        EnsureValid();
        int caret = Session.Caret;
        var unit = Session.Locate(caret);
        if (unit.Index < 0)
        {
            // Its text is still being parsed.
            _revealAfterParsing = true;
            return;
        }
        if (CaretBounds(caret, _caretAtLineEnd) is not { } bounds)
        {
            StopAnimation();
            SetAnchor((unit.Block, unit.Index), -ActualHeight * 0.4);
            UpdateViewport();
            if (CaretBounds(caret, _caretAtLineEnd) is not { } found) return;
            bounds = found;
        }
        RevealSideways();
        if (center || IsTypewriterMode)
        {
            ScrollBy(bounds.Y + bounds.Height / 2 - ActualHeight / 2);
            EnsureValid();
            return;
        }
        double margin = Math.Min(ActualHeight / 4, Palette.TypographyOf.LineHeight * 1.3);
        if (bounds.Top < margin) ScrollBy(bounds.Top - margin);
        else if (bounds.Bottom > ActualHeight - margin) ScrollBy(bounds.Bottom - ActualHeight + margin);
        else return;
        StopAnimation();
        EnsureValid();
    }

    private bool _revealAfterParsing;
    private void CenterCaret() => RevealCaret(center: true);

    // ---- Selection and search highlights -----------------------------------------------------------------------

    private List<SearchMatch> _matches = [];
    private int _currentMatch = -1;

    public IReadOnlyList<SearchMatch> Matches => _matches;

    public void SetMatches(List<SearchMatch> matches, int current)
    {
        (_matches, _currentMatch) = (matches, current);
        Invalidate();
    }

    private void MapSearch(TextChange change)
    {
        if (_matches.Count == 0) return;
        _matches = TextSearch.Map(_matches, change);
        _currentMatch = -1;
    }

    private void DrawSelection()
    {
        using var dc = _selectionVisual.RenderOpen();
        if (_placed.Count == 0) return;
        if (_matches.Count > 0)
        {
            int top = _placed[0].Origin + _placed[0].Unit.Start, bottom = _placed[^1].Origin + _placed[^1].Unit.End;
            for (int i = Math.Max(0, TextSearch.IndexFrom(_matches, top)); i < _matches.Count && _matches[i].Start <= bottom; i++)
            {
                if (_matches[i].End < top) continue;
                var brush = i == _currentMatch ? Palette.Brush(new Rgba(255, 150, 50, 150)) : Palette.Brush(new Rgba(255, 214, 0, 90));
                Fill(dc, _matches[i].Start, _matches[i].End, brush, false);
            }
        }
        var selection = Session.Selection;
        if (!selection.IsEmpty) Fill(dc, selection.Start, selection.End, Palette.Brush("selectionColor"), true);
    }

    private void Fill(DrawingContext dc, int start, int end, Brush brush, bool extendNewlines)
    {
        foreach (var placed in _placed)
        {
            int from = placed.Origin + placed.Unit.Start, to = placed.Origin + placed.Unit.End;
            if (to < start || from > end) continue;
            double x = ColumnLeft + IndentOf(placed.Unit).Left;
            var layout = placed.Layout;
            foreach (var rect in layout.Range(placed.ToLocal(Math.Max(from, start)), placed.ToLocal(Math.Min(to, end)), extendNewlines))
                dc.DrawRectangle(brush, null, Rect.Offset(rect, x, Snap(placed.Y)));
            // A selected paragraph break shows as a narrow bar, so an empty paragraph is visibly selected too.
            if (extendNewlines && end > to && start <= to && layout is TextUnitLayout text && placed.Unit.IsLastOfLeaf && placed.Unit.Kind is UnitKind.Text or UnitKind.Blank or UnitKind.Source)
            {
                var caret = layout.Caret(new Place(placed.ToLocal(to)));
                var line = text.Flow.Lines[^1];
                dc.DrawRectangle(brush, null, new Rect(x + caret.X, Snap(placed.Y) + line.Top, Palette.FontSize * 0.4, line.Height));
            }
        }
    }

    // ---- Moving the caret --------------------------------------------------------------------------------------

    private void MoveTo(int offset, bool extend, bool atLineEnd = false, bool keepX = false)
    {
        if (!keepX) _desiredX = null;
        Session.MoveTo(offset, extend);
        _caretAtLineEnd = atLineEnd;
        Invalidate();
        RevealCaret();
    }

    private (UnitRef Unit, UnitLayout Layout, Placed Placed) CaretUnit()
    {
        UpdateActive();
        var unit = Session.Locate(Session.Caret);
        var layout = Ensure(unit.Block, unit.Index);
        return (unit, layout, new Placed(unit.Block, unit.Index, unit.Unit, unit.Origin, layout, 0, 0));
    }

    private void MoveVertically(int direction, bool extend)
    {
        EnsureValid();
        if (Session.Locate(Session.Caret).Index < 0) return;
        if (!extend && !Session.Selection.IsEmpty)
        {
            int edge = direction < 0 ? Session.Selection.Start : Session.Selection.End;
            Session.MoveTo(edge);
        }
        var (unit, layout, placed) = CaretUnit();
        var place = new Place(placed.ToLocal(Session.Caret), _caretAtLineEnd);
        double x = _desiredX ??= layout.Caret(place).X + IndentOf(unit.Unit).Left;
        if (layout.MoveLine(place, x - IndentOf(unit.Unit).Left, direction) is { } inside)
        {
            MoveTo(placed.ToDocument(inside.Offset), extend, inside.AtLineEnd, keepX: true);
            return;
        }
        var next = direction > 0 ? Session.NextUnit(unit) : Session.PreviousUnit(unit);
        // On the way down the language of a code block is skipped, on the way up it is reached from the first line.
        if (direction > 0 && next is { Unit.Kind: UnitKind.Fence } fence) next = Session.NextUnit(fence);
        if (next is not { Index: >= 0 } target)
        {
            if (direction > 0 && !extend && Session.ExtendDownwards()) RevealCaret();
            else MoveTo(direction > 0 ? unit.End : unit.Start, extend, keepX: true);
            return;
        }
        var targetLayout = Ensure(target.Block, target.Index);
        var entered = targetLayout.EnterLine(x - IndentOf(target.Unit).Left, direction > 0);
        MoveTo(new Placed(target.Block, target.Index, target.Unit, target.Origin, targetLayout, 0, 0).ToDocument(entered.Offset), extend, entered.AtLineEnd, keepX: true);
    }

    private void MoveToLineEdge(bool toEnd, bool extend)
    {
        EnsureValid();
        if (Session.Locate(Session.Caret).Index < 0) return;
        var (_, layout, placed) = CaretUnit();
        var (start, end) = layout.LineRange(new Place(placed.ToLocal(Session.Caret), _caretAtLineEnd));
        if (!toEnd)
        {
            // In code, Home first goes to the first character that is no space.
            int first = placed.ToDocument(start);
            if (placed.Unit.Kind is UnitKind.Code or UnitKind.Source)
            {
                int text = first;
                while (text < placed.ToDocument(end) && Session.Text[text] is ' ' or '\t') text++;
                if (text != Session.Caret) first = text;
            }
            MoveTo(first, extend);
            return;
        }
        MoveTo(placed.ToDocument(end), extend, atLineEnd: true);
    }

    private void MovePage(int direction, bool extend)
    {
        EnsureValid();
        double distance = Math.Max(Palette.TypographyOf.LineHeight, ActualHeight - 3 * Palette.TypographyOf.LineHeight);
        var bounds = CaretBounds(Session.Caret, _caretAtLineEnd);
        double x = (_desiredX ??= (bounds?.X ?? ColumnLeft) - ColumnLeft) + ColumnLeft, y = bounds is { } b && b.Y > 0 && b.Y < ActualHeight ? b.Y + b.Height / 2 : ActualHeight / 2;
        double before = VerticalOffset;
        ScrollBy(direction * distance);
        EnsureValid();
        bool moved = Math.Abs(VerticalOffset - before) > 1;
        var (offset, atEnd) = HitTest(new Point(x, moved ? y : direction > 0 ? ActualHeight : 0));
        if (!moved) offset = direction > 0 ? Session.Text.Length : 0;
        MoveTo(offset, extend, atEnd, keepX: true);
    }

    /// <summary>The caret position closest to a point.</summary>
    public (int Offset, bool AtLineEnd) HitTest(Point point)
    {
        EnsureValid();
        if (_placed.Count == 0) return (Session.Caret, false);
        var found = _placed[0];
        foreach (var placed in _placed)
        {
            if (placed.Y - placed.GapAbove / 2 > point.Y) break;
            found = placed;
        }
        var place = found.Layout.HitTest(ToUnit(found, point));
        return (found.ToDocument(place.Offset), place.AtLineEnd);
    }

    private Point ToUnit(Placed placed, Point point) => new(point.X - ColumnLeft - IndentOf(placed.Unit).Left, point.Y - placed.Y);

    private Placed? UnitUnder(Point point)
    {
        EnsureValid();
        foreach (var placed in _placed) if (point.Y >= placed.Y && point.Y < placed.Y + placed.Layout.Height) return placed;
        return null;
    }
}
