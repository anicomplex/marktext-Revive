using System.Windows.Threading;

namespace MarkText.Revive.Editor;

/// <summary>What was clicked, for the shell to act on.</summary>
internal sealed record EditorTarget(ProjectionRun Run, int Start, int End, Rect Bounds);

internal sealed partial class EditorView
{
    public event Action<string>? LinkOpened;
    public event Action<EditorTarget>? ImageClicked;
    public event Action<Point>? ContextMenuRequested;

    /// <summary>Raised before a key is handled here, so that an open popup can take it.</summary>
    public event KeyEventHandler? KeyIntercepted;
    public event Action? Edited;

    /// <summary>Runs an editing command and keeps the caret in view.</summary>
    public void Execute(Action<EditorSession> command)
    {
        CompleteComposition();
        _desiredX = null;
        int version = Session.Document.Version;
        command(Session);
        Invalidate();
        RevealCaret();
        RestartBlink();
        if (version != Session.Document.Version) Edited?.Invoke();
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Handled || string.IsNullOrEmpty(e.Text) || e.Text[0] < ' ' || e.Text[0] == '\u007F') return;
        e.Handled = true;
        Execute(s => s.TypeText(e.Text));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        KeyIntercepted?.Invoke(this, e);
        if (e.Handled) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        bool shift = modifiers.HasFlag(ModifierKeys.Shift), control = modifiers.HasFlag(ModifierKeys.Control);
        if (modifiers.HasFlag(ModifierKeys.Alt)) return;
        e.Handled = HandleKey(key, control, shift);
    }

    public bool HandleKey(Key key, bool control, bool shift)
    {
        switch (key)
        {
            case Key.Left or Key.Right:
                Execute(s => s.MoveHorizontally((key == Key.Left) == (Palette.Direction == FlowDirection.LeftToRight) ? -1 : 1, control, shift));
                return true;
            case Key.Up or Key.Down when !control:
                MoveVertically(key == Key.Up ? -1 : 1, shift);
                return true;
            case Key.Up or Key.Down:
                ScrollBy((key == Key.Up ? -1 : 1) * Palette.TypographyOf.LineHeight);
                return true;
            case Key.Home:
                if (control) MoveTo(0, shift);
                else MoveToLineEdge(false, shift);
                return true;
            case Key.End:
                if (control) MoveTo(Session.Text.Length, shift);
                else MoveToLineEdge(true, shift);
                return true;
            case Key.PageUp or Key.PageDown when !control:
                MovePage(key == Key.PageUp ? -1 : 1, shift);
                return true;
            case Key.Back:
                Execute(s => s.Backspace(control));
                return true;
            case Key.Delete when !shift:
                Execute(s => s.Delete(control));
                return true;
            case Key.Enter:
                Execute(s =>
                {
                    if (control) s.ControlEnter();
                    else if (shift) s.ShiftEnter();
                    else s.Enter();
                });
                return true;
            case Key.Tab when !control:
                Execute(s => s.Tab(shift));
                return true;
            case Key.OemOpenBrackets when control && shift:
                return Session.ToggleFoldAtCaret();
            case Key.Escape when !Session.Selection.IsEmpty:
                MoveTo(Session.Caret, false);
                return true;
        }
        return false;
    }

    // ---- Mouse -------------------------------------------------------------------------------------------------

    private enum DragUnit { Character, Word, Block }

    private DragUnit _dragUnit;
    private (int Start, int End) _dragOrigin;
    private readonly DispatcherTimer _autoScroll = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private bool _isDragging;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        CompleteComposition();
        StopAnimation();
        var point = e.GetPosition(this);
        e.Handled = true;
        if (ClickSidewaysBar(point) || ClickDecoration(point)) return;
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (e.ClickCount == 1 && !shift && TargetAt(point) is { } target)
        {
            if (target.Run.Object == InlineObject.Image)
            {
                if (UnblockImage(target.Run)) return;
                if (control && target.Run.Node is { Kind: InlineKind.Html, Url: { Length: > 0 } around })
                {
                    LinkOpened?.Invoke(around);
                    return;
                }
                if (target.End > target.Start)
                {
                    Session.Select(target.Start, target.End);
                    ImageClicked?.Invoke(target);
                    return;
                }
            }
            if ((control || IsContents(point)) && target.Run.Node?.Url is { Length: > 0 } url && target.Run.Style.HasFlag(InlineStyle.Link))
            {
                LinkOpened?.Invoke(url);
                return;
            }
            if (control && ReferenceAt(point) is { } equation)
            {
                Jump(equation);
                return;
            }
        }
        var (offset, atEnd) = HitTest(point);
        _desiredX = null;
        if (e.ClickCount >= 3)
        {
            _dragUnit = DragUnit.Block;
            _dragOrigin = Session.LeafRange(Session.Locate(offset));
            Session.Select(_dragOrigin.Start, _dragOrigin.End);
        }
        else if (e.ClickCount == 2)
        {
            _dragUnit = DragUnit.Word;
            _dragOrigin = Session.WordAt(offset);
            Session.Select(_dragOrigin.Start, _dragOrigin.End);
        }
        else
        {
            _dragUnit = DragUnit.Character;
            Session.MoveTo(offset, shift);
            _dragOrigin = (Session.Selection.Anchor, Session.Selection.Anchor);
            _caretAtLineEnd = atEnd;
        }
        _isDragging = CaptureMouse();
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var point = e.GetPosition(this);
        if (_draggedBar is not null)
        {
            DragSidewaysBar(point);
            return;
        }
        if (!_isDragging)
        {
            UpdateHover(point);
            return;
        }
        DragTo(point);
        RevealSideways();
        bool outside = point.Y < 0 || point.Y > ActualHeight;
        if (outside && !_autoScroll.IsEnabled)
        {
            _autoScroll.Tick += AutoScroll;
            _autoScroll.Start();
        }
        else if (!outside) StopAutoScroll();
    }

    private void DragTo(Point point)
    {
        var (offset, atEnd) = HitTest(point);
        var (start, end) = _dragOrigin;
        if (_dragUnit != DragUnit.Character)
        {
            var (from, to) = _dragUnit == DragUnit.Word ? Session.WordAt(offset) : Session.LeafRange(Session.Locate(offset));
            if (offset < start) Session.Select(end, from);
            else Session.Select(start, Math.Max(end, to));
            return;
        }
        Session.Select(start, offset);
        _caretAtLineEnd = atEnd;
    }

    private void AutoScroll(object? sender, EventArgs e)
    {
        var point = Mouse.GetPosition(this);
        double outside = point.Y < 0 ? point.Y : Math.Max(0, point.Y - ActualHeight);
        ScrollBy(Math.Clamp(outside * 0.3, -60, 60));
        DragTo(new Point(point.X, Math.Clamp(point.Y, 0, ActualHeight - 1)));
    }

    private void StopAutoScroll()
    {
        if (!_autoScroll.IsEnabled) return;
        _autoScroll.Stop();
        _autoScroll.Tick -= AutoScroll;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_isDragging || _draggedBar is not null) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _isDragging = false;
        if (_draggedBar is not null)
        {
            _draggedBar = null;
            SetHoveredBar(null);
        }
        StopAutoScroll();
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        Focus();
        var (offset, atEnd) = HitTest(e.GetPosition(this));
        if (offset >= Session.Selection.Start && offset <= Session.Selection.End && !Session.Selection.IsEmpty) return;
        Session.MoveTo(offset);
        _caretAtLineEnd = atEnd;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        e.Handled = true;
        ContextMenuRequested?.Invoke(e.GetPosition(this));
    }

    /// <summary>The link, picture or formula under a point with its range in the document.</summary>
    public EditorTarget? TargetAt(Point point)
    {
        if (UnitUnder(point) is not { } placed || placed.Layout.RunAt(ToUnit(placed, point)) is not { } hit || hit.Run.Node is null) return null;
        int start = placed.ToDocument(hit.Offset);
        if (placed.Unit.Kind == UnitKind.Preview) return new EditorTarget(hit.Run, start, start, Rect.Offset(hit.Bounds, ColumnLeft + IndentOf(placed.Unit).Left, placed.Y));
        return new EditorTarget(hit.Run, start, start + hit.Run.Length, Rect.Offset(hit.Bounds, ColumnLeft + IndentOf(placed.Unit).Left, placed.Y));
    }

    /// <summary>Whether a list of contents is there, whose lines need no key to be followed.</summary>
    public bool IsContents(Point point) => UnitUnder(point) is { Unit: { Kind: UnitKind.Preview, Leaf.Kind: BlockKind.Paragraph } };

    private bool ClickDecoration(Point point)
    {
        if (UnitUnder(point) is not { } placed) return false;
        if (IsOnFoldMark(point, placed))
        {
            Session.ToggleFold(placed.Block, placed.Unit.Leaf);
            return true;
        }
        double x = 0;
        for (int i = 0; i < placed.Unit.Containers.Length; i++)
        {
            var container = placed.Unit.Containers[i];
            if (container.Kind is BlockKind.BlockQuote or BlockKind.List) x += 30 * Palette.Unit;
            if (container.Kind == BlockKind.FootnoteDefinition) x += 16 * Palette.Unit;
            if (container is not { Kind: BlockKind.ListItem, Task: not TaskState.None } || i < placed.Unit.Containers.Length - placed.Unit.OpensContainers) continue;
            var box = CheckBoxBounds(x, FirstBaseline(placed.Layout));
            box.Offset(ColumnLeft, placed.Y);
            box.Inflate(4, 4);
            if (!box.Contains(point)) continue;
            if (!Session.IsReadOnly)
            {
                Session.ToggleTask(placed.Origin, container);
                Invalidate();
                Edited?.Invoke();
            }
            return true;
        }
        return ClickOverlay(point);
    }

    private bool IsOnFoldMark(Point point, Placed placed)
    {
        if (!IsFoldable(placed)) return false;
        var bounds = FoldMarkBounds(placed.Unit, placed.Layout);
        bounds.Offset(ColumnLeft, placed.Y);
        return bounds.Contains(point);
    }

    private void SetHoveredHeading(Block? block)
    {
        if (ReferenceEquals(block, _hoveredHeading)) return;
        _hoveredHeading = block;
        Invalidate();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetHoveredHeading(null);
        if (_draggedBar is null) SetHoveredBar(null);
    }

    private void UpdateHover(Point point)
    {
        var bar = SidewaysBarAt(point);
        SetHoveredBar(bar?.State);
        if (bar is not null)
        {
            Cursor = Cursors.Arrow;
            ToolTip = null;
            return;
        }
        if (!Session.SourceMode && UnitUnder(point) is { } under && IsFoldable(under))
        {
            var heading = under.Unit.Leaf;
            SetHoveredHeading(heading);
            if (IsOnFoldMark(point, under))
            {
                Cursor = Cursors.Hand;
                ToolTip = Services.Text(Session.IsFolded(under.Block, heading) ? "Unfold this section" : "Fold this section");
                return;
            }
        }
        else SetHoveredHeading(null);
        bool control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var target = TargetAt(point);
        bool isLink = target?.Run.Style.HasFlag(InlineStyle.Link) == true;
        Cursor = target?.Run.Object == InlineObject.Image || isLink && (control || IsContents(point)) || control && ReferenceAt(point) is not null ? Cursors.Hand : Cursors.IBeam;
        string? tip = isLink && target!.Run.Node!.Url is { Length: > 0 } url ? url : null;
        if (!Equals(ToolTip, tip)) ToolTip = tip;
    }

    // ---- Scrolling ---------------------------------------------------------------------------------------------

    private double _pending;
    private TimeSpan _lastFrame;
    private bool _isAnimating;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        e.Handled = true;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            ZoomRequested?.Invoke(Math.Sign(e.Delta));
            return;
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && ScrollSideways(e.GetPosition(this), -e.Delta)) return;
        int lines = SystemParameters.WheelScrollLines;
        double distance = -e.Delta / 120.0 * (lines < 0 ? ActualHeight * 0.9 : lines * 33.3);
        // Touchpads send many small steps that already move smoothly. Wheel notches are eased.
        if (e.Delta % 120 != 0 || !Palette.SmoothScrolling || !SystemParameters.ClientAreaAnimation)
        {
            ScrollBy(distance);
            Scrolled?.Invoke();
        }
        else Animate(distance);
    }

    public event Action<int>? ZoomRequested;

    private void Animate(double distance)
    {
        if (_pending * distance < 0) _pending = 0;
        _pending += distance;
        if (_isAnimating) return;
        _isAnimating = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame) return;
        double elapsed = _lastFrame == TimeSpan.Zero ? 16 : Math.Min(50, (now - _lastFrame).TotalMilliseconds);
        _lastFrame = now;
        double step = _pending * (1 - Math.Exp(-elapsed / 50));
        if (Math.Abs(_pending) < 0.75) step = _pending;
        _pending -= step;
        var anchor = _anchor;
        ScrollBy(step);
        EnsureValid();
        Scrolled?.Invoke();
        if (_pending == 0 || anchor == _anchor) StopAnimation();
    }

    private void StopAnimation()
    {
        _pending = 0;
        if (!_isAnimating) return;
        _isAnimating = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    /// <summary>Raised when the reader scrolls while the caret stays where it is.</summary>
    public event Action? Scrolled;

    /// <summary>Where the scroll bar was dragged to.</summary>
    public void DragScrollTo(double offset)
    {
        ScrollTo(offset);
        Scrolled?.Invoke();
    }

    /// <summary>Scrolls a wide code block to the side.</summary>
    public bool ScrollSideways(Point point, double distance)
    {
        if (UnitUnder(point) is not { Unit.Kind: UnitKind.Code } placed) return false;
        var state = LayoutOf(placed.Block).Leaf(placed.Unit.Leaf);
        double most = MostSideways(((TextUnitLayout)placed.Layout).ClipWidth, state);
        if (most < 1) return false;
        ScrollCode(state, state.ScrollX + distance, most);
        return true;
    }
}
