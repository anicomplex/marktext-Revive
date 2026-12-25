using System.Diagnostics;
using System.Windows.Automation.Peers;
using System.Windows.Threading;
using MarkText.Revive.Core.Highlighting;

namespace MarkText.Revive.Editor;

/// <summary>
/// The editing surface. It draws only the units inside the viewport, as retained visuals: scrolling moves them, an edit
/// replaces the one that changed. All text and structure lives in the <see cref="EditorSession"/>.
/// </summary>
internal sealed partial class EditorView : FrameworkElement
{
    /// <summary>A unit on screen. <paramref name="Y"/> is the top of its content relative to the viewport.</summary>
    internal readonly record struct Placed(int Block, int Index, EditorUnit Unit, int Origin, UnitLayout Layout, double Y, double GapAbove)
    {
        public int ToLocal(int offset) => offset - Origin - Unit.Start + Layout.BuiltStart;
        public int ToDocument(int local) => local - Layout.BuiltStart + Unit.Start + Origin;
    }

    private readonly ContainerVisual _backs = new(), _fronts = new();
    private readonly DrawingVisual _selectionVisual = new(), _caretVisual = new(), _overlayVisual = new();
    private readonly Visual[] _layers;
    private readonly BlockMap _map = new();
    private readonly List<Placed> _placed = [];
    private readonly HashSet<UnitVisual> _shown = [];

    /// <summary>Topmost visible unit by its text offset, and how far its content is scrolled out at the top.</summary>
    private (int Offset, double Delta) _anchor = (0, double.MinValue);
    private int _version;
    private bool _isValid;
    private double _averageAdvance = 0.6;

    public EditorView(EditorSession session, Palette palette)
    {
        _layers = [_backs, _selectionVisual, _fronts, _caretVisual, _overlayVisual];
        foreach (var layer in _layers) AddVisualChild(layer);
        Session = session;
        Palette = palette;
        Focusable = true;
        ClipToBounds = true;
        FocusVisualStyle = null;
        Cursor = Cursors.IBeam;
        InitializeCaret();
        InitializeInputMethod();
        session.SelectionChanged += OnSelectionChanged;
        session.Markdown.BlocksChanged += OnBlocksChanged;
        session.FoldingChanged += (_, _) => RefreshFolding();
        session.Document.Changed += OnTextChanged;
        ResetMap();
    }

    public EditorSession Session { get; }
    public Palette Palette { get; private set; }

    /// <summary>Raised after the visible range or the length of the document changed.</summary>
    public event Action? ScrollChanged;

    protected override int VisualChildrenCount => _layers.Length;
    protected override Visual GetVisualChild(int index) => _layers[index];

    public void SetPalette(Palette palette)
    {
        Palette = palette;
        Reset();
    }

    /// <summary>Drops every layout, after a change of fonts, colors, width or mode.</summary>
    public void Reset()
    {
        _version++;
        while (_measured.Last is { } last) Forget(last.Value);
        ResetMap();
        InvalidateVisual();
        Invalidate();
    }

    public bool IsFocusMode { get; private set; }
    public bool IsTypewriterMode { get; private set; }

    public void SetFocusMode(bool value)
    {
        IsFocusMode = value;
        Invalidate();
    }

    public void SetTypewriterMode(bool value)
    {
        IsTypewriterMode = value;
        Invalidate();
        if (value) CenterCaret();
    }

    // ---- Geometry ----------------------------------------------------------------------------------------------

    public double ColumnLeft { get; private set; }
    public double ColumnWidth { get; private set; }
    private double TopPadding => IsTypewriterMode ? ActualHeight / 2 - Palette.TypographyOf.LineHeight : (Session.Markdown.Blocks[0].Kind == BlockKind.Heading ? 36 : 28) * Palette.Unit;
    private double BottomPadding => IsTypewriterMode ? ActualHeight / 2 : Math.Min(ActualHeight * 0.4, 100 * Palette.Unit);

    private double Snap(double value) => Math.Round(value * Palette.PixelsPerDip) / Palette.PixelsPerDip;

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 600 : availableSize.Height);

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        double before = ColumnWidth;
        UpdateColumn();
        if (before != ColumnWidth) Reset();
        else Invalidate();
        // The window shows its new size with this very frame, so the text must not follow one frame later.
        if (info.PreviousSize.Width > 0) EnsureValid();
    }

    private void UpdateColumn()
    {
        double available = Math.Max(120, ActualWidth - 2 * Math.Min(74, ActualWidth * 0.08));
        double wanted = Session.SourceMode ? available : Palette.ColumnWidth < 0 ? available * -Palette.ColumnWidth : Palette.ColumnWidth - 124 * Palette.Zoom;
        ColumnWidth = Snap(Math.Max(100, Math.Min(available, wanted)));
        if (Session.SourceMode && Palette.SourceLineNumbers) ColumnWidth = Math.Max(100, ColumnWidth - 24);
        ColumnLeft = Snap(Math.Max(0, (ActualWidth - ColumnWidth) / 2));
        if (Session.SourceMode && Palette.SourceLineNumbers) ColumnLeft += 12;
    }

    protected override void OnRender(DrawingContext drawingContext) =>
        drawingContext.DrawRectangle(Palette.Brush(Palette.Theme.Background), null, new Rect(RenderSize));

    /// <summary>Space that the quotes and lists around a unit take from the left and right.</summary>
    private (double Left, double Right) IndentOf(EditorUnit unit)
    {
        double left = 0, right = 0;
        foreach (var container in unit.Containers)
        {
            switch (container.Kind)
            {
                case BlockKind.BlockQuote: left += 30; right += 30; break;
                case BlockKind.List: left += 30; break;
                case BlockKind.FootnoteDefinition: left += 16; right += 16; break;
            }
        }
        return (Snap(left * Palette.Unit), Snap(right * Palette.Unit));
    }

    // ---- Block map ---------------------------------------------------------------------------------------------

    private void ResetMap()
    {
        var blocks = Session.Markdown.Blocks;
        SampleAdvance();
        _map.Splice(0, _map.Count, blocks.Count);
        for (int i = 0; i < blocks.Count; i++)
        {
            blocks[i].ViewState = null;
            Estimate(i);
        }
    }

    private void SampleAdvance()
    {
        string sample = Session.Text.ToString(0, Math.Min(2000, Session.Text.Length));
        int wide = sample.Count(static c => c >= '\u2E80');
        _averageAdvance = sample.Length == 0 ? 0.6 : (wide + (sample.Length - wide) * 0.55) / sample.Length;
    }

    private void Estimate(int index)
    {
        if (Session.IsHidden(index))
        {
            _map.Set(index, 0, 0, 0);
            return;
        }
        var block = Session.Markdown.Blocks[index];
        double line = Session.SourceMode ? Palette.Style(new TextRole(TextRoleKind.Source)).LineHeight : Palette.TypographyOf.LineHeight;
        double perLine = Math.Max(1, ColumnWidth / (Palette.FontSize * _averageAdvance));
        double lines = Session.SourceMode ? Math.Max(1, block.LineBreaks) : Math.Max(1, Math.Max(block.Length / perLine, block.LineBreaks));
        double height = block.Kind switch
        {
            BlockKind.Blank when !Session.SourceMode => 0,
            BlockKind.Heading when !Session.SourceMode => line * 1.4,
            BlockKind.Table when !Session.SourceMode => Math.Max(1, block.LineBreaks - 1) * (line + 12),
            _ => lines * line,
        };
        double margin = Session.SourceMode ? 0 : (block.Kind == BlockKind.Heading ? 16 : 8) * Palette.Unit;
        _map.Set(index, height, margin, margin);
    }

    /// <summary>Layout of a block that matches its current units, creating it with estimated heights.</summary>
    private BlockLayout LayoutOf(int index)
    {
        var top = Session.Markdown.Blocks[index];
        var units = Session.UnitsOf(index);
        if (top.ViewState is not BlockLayout layout || layout.Version != _version || !ReferenceEquals(layout.Units, units))
        {
            var old = top.ViewState as BlockLayout;
            layout = new BlockLayout(units, _version);
            if (old is not null) foreach (var pair in old.Leaves) layout.Leaves[pair.Key] = pair.Value;
            for (int i = 0; i < units.Length; i++)
            {
                layout.Visible[i] = IsUnitVisible(units[i], index);
                layout.Heights[i] = units[i].View is UnitLayout known && known.Version == _version && !known.IsDisposed ? known.Height : EstimateUnit(units[i]);
            }
            top.ViewState = layout;
        }
        if (layout.IsDirty)
        {
            layout.Update(Palette.Unit);
            _map.Set(index, layout.Height, layout.MarginTop, layout.MarginBottom);
        }
        return layout;
    }

    private double EstimateUnit(EditorUnit unit)
    {
        double line = Palette.TypographyOf.LineHeight, code = Palette.Style(new TextRole(TextRoleKind.Code)).LineHeight;
        double width = Math.Max(50, ColumnWidth - IndentOf(unit).Left);
        return unit.Kind switch
        {
            UnitKind.Text => line * Math.Ceiling(Math.Max(1, (unit.End - unit.Start) * Palette.FontSize * _averageAdvance / width)),
            UnitKind.Code => (unit.LineTo - unit.LineFrom) * code,
            UnitKind.Source => code * Math.Ceiling(Math.Max(1, (unit.End - unit.Start) * Palette.CodeSize * _averageAdvance / width)),
            UnitKind.TableRow => line + 12 * Palette.Unit,
            UnitKind.Fence => code,
            UnitKind.Preview => 120,
            _ => line,
        };
    }

    private Block? _activeLeaf;
    private int _activeBlock = -1;
    private int _activeBlank = -1;

    /// <summary>Applies what is folded to all blocks. Only needed while something is folded, or when that changes.</summary>
    private void RefreshFolding()
    {
        for (int i = 0; i < Session.Markdown.Blocks.Count; i++)
        {
            if (Session.Markdown.Blocks[i].ViewState is not BlockLayout layout || layout.Version != _version) Estimate(i);
            else
            {
                RefreshVisibility(i);
                LayoutOf(i);
            }
        }
        Invalidate();
    }

    /// <summary>Whether a unit takes part in the layout. Sources of previews and spare blank lines only show up around the caret.</summary>
    private bool IsUnitVisible(EditorUnit unit, int block)
    {
        // Paper has no use for the language of code, for definitions of links and for blank lines.
        if (Session.IsHidden(block) || unit.IsHidden) return false;
        if (Palette.IsPage && (unit.Kind is UnitKind.Fence or UnitKind.Blank || unit.Leaf.Kind == BlockKind.LinkDefinition)) return false;
        switch (unit.Kind)
        {
            case UnitKind.Blank:
                return unit.IsShown || Session.Markdown.StartOf(block) + unit.Start == _activeBlank;
            case UnitKind.Preview when unit.Leaf.Kind == BlockKind.HtmlBlock:
                return RendersHtml && !ReferenceEquals(unit.Leaf, _activeLeaf);
            case UnitKind.Code when unit.Leaf.Kind == BlockKind.HtmlBlock && !RendersHtml:
                return true;
            case UnitKind.Text when unit.Leaf.Kind != BlockKind.Paragraph:
                return true;
            case UnitKind.Text or UnitKind.Code or UnitKind.Fence when HasPreview(unit.Leaf, block):
                return ReferenceEquals(unit.Leaf, _activeLeaf);
            default:
                return true;
        }
    }

    private bool RendersHtml => Session.ProjectionOptions.RenderHtml;

    private bool HasPreview(Block leaf, int block) =>
        leaf.Kind is BlockKind.MathBlock or BlockKind.HtmlBlock || leaf.Kind is BlockKind.CodeBlock or BlockKind.Paragraph && UnitBuilder.HasPreview(leaf, Session.Text, Session.Markdown.StartOf(block));

    private void UpdateActive()
    {
        var unit = Session.Locate(Session.Caret);
        int blank = unit.Unit.Kind == UnitKind.Blank ? unit.Start : -1;
        if (ReferenceEquals(unit.Unit.Leaf, _activeLeaf) && blank == _activeBlank && unit.Block == _activeBlock) return;
        int before = _activeBlock;
        (_activeLeaf, _activeBlock, _activeBlank) = (unit.Unit.Leaf, unit.Block, blank);
        if (before >= 0 && before < Session.Markdown.Blocks.Count) RefreshVisibility(before);
        if (unit.Block != before) RefreshVisibility(unit.Block);
    }

    private void RefreshVisibility(int block)
    {
        if (Session.Markdown.Blocks[block].ViewState is not BlockLayout layout || !ReferenceEquals(layout.Units, Session.UnitsOf(block))) return;
        for (int i = 0; i < layout.Units.Length; i++)
        {
            bool visible = IsUnitVisible(layout.Units[i], block);
            if (layout.Visible[i] == visible) continue;
            layout.Visible[i] = visible;
            layout.IsDirty = true;
        }
    }

    private void OnBlocksChanged(object? sender, BlocksChangedEventArgs e)
    {
        _map.Splice(e.Index, e.Removed.Count, e.Added.Count);
        CarryLeaves(e);
        for (int i = 0; i < e.Added.Count; i++) Estimate(e.Index + i);
        ForgetRemoved(e);
        UpdateNumbers(e);
        UpdateContents(e);
        _activeBlock = -1;
        _activeLeaf = null;
        if (Session.HasFolds) RefreshFolding();
        Invalidate();
        if (!_revealAfterParsing || Session.Markdown.IsParsing) return;
        _revealAfterParsing = false;
        Dispatcher.InvokeAsync(() => RevealCaret(), DispatcherPriority.Render);
    }

    /// <summary>Frees the layouts of blocks that are gone. The session has already handed on those that are still of use.</summary>
    private void ForgetRemoved(BlocksChangedEventArgs e)
    {
        var kept = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var top in e.Added)
        {
            if (top.Units is not { } known) continue;
            foreach (var unit in known.Units)
            {
                if (unit.View is not null) kept.Add(unit.View);
                if (unit.Replaced is not null) kept.Add(unit.Replaced);
            }
        }
        foreach (var top in e.Removed)
        {
            if (top.Units is not { } known) continue;
            foreach (var unit in known.Units)
            {
                if (unit.View is UnitLayout view && !kept.Contains(view)) Forget(view);
                if (unit.Replaced is UnitLayout replaced && !kept.Contains(replaced)) Forget(replaced);
            }
        }
    }

    private void OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        _anchor = (Math.Min(e.Change.Map(_anchor.Offset, false), e.After.Length), _anchor.Delta);
        MapSearch(e.Change);
        _caretAtLineEnd = false;
        Invalidate();
        Announce(AutomationEvents.TextPatternOnTextChanged);
    }

    /// <summary>Hands scroll positions, highlighter states and previews on to the blocks that replace edited ones.</summary>
    private void CarryLeaves(BlocksChangedEventArgs e)
    {
        if (e.Removed.Count > 200 || e.Added.Count > 200) return;
        var known = new Dictionary<int, (Block Leaf, LeafState State)>();
        int start = e.Start;
        foreach (var top in e.Removed)
        {
            if (top.ViewState is BlockLayout layout && layout.Version == _version)
            {
                foreach (var pair in layout.Leaves)
                {
                    int at = start + pair.Key.Start;
                    if (e.Change is { } change && at > change.Offset) at = Math.Max(change.Offset, at + change.Delta);
                    known[at] = (pair.Key, pair.Value);
                }
            }
            start += top.Length;
        }
        if (known.Count == 0) return;
        start = e.Start;
        for (int i = 0; i < e.Added.Count; i++)
        {
            var top = e.Added[i];
            if (top.IsPending) return;
            BlockLayout? layout = null;
            foreach (var leaf in top.Children.SelectMany(static c => c.Children.Count == 0 ? [c] : c.Descendants()))
            {
                if (!known.TryGetValue(start + leaf.Start, out var old) || old.Leaf.Kind != leaf.Kind) continue;
                layout ??= LayoutOf(e.Index + i);
                layout.Leaves[leaf] = old.State;
                Adopt(old.State, old.Leaf, leaf, start, e.Change);
            }
            start += top.Length;
        }
    }

    private static void Adopt(LeafState state, Block old, Block leaf, int start, TextChange? change)
    {
        if (leaf.Lines.Count == 0 || change is not { } edit) return;
        // Highlighter states behind the first changed line are unknown again.
        int line = 0;
        while (line < leaf.Lines.Count && start + leaf.Lines[line].End < edit.Offset) line += EditorUnit.CodeChunkLines;
        int keep = Math.Max(1, line / EditorUnit.CodeChunkLines);
        if (state.ChunkStates.Count > keep) state.ChunkStates.RemoveRange(keep, state.ChunkStates.Count - keep);
    }

    // ---- Viewport ----------------------------------------------------------------------------------------------

    private bool _isQueued;

    /// <summary>Schedules an update of the viewport for the next frame.</summary>
    public void Invalidate()
    {
        _isValid = false;
        if (_isQueued) return;
        _isQueued = true;
        // Render priority coalesces several edits and scroll steps into one pass right before the next frame.
        Dispatcher.InvokeAsync(() =>
        {
            _isQueued = false;
            if (!_isValid) UpdateViewport();
        }, DispatcherPriority.Render);
    }

    /// <summary>Brings the layout up to date now, for callers that need positions.</summary>
    public void EnsureValid()
    {
        if (!_isValid) UpdateViewport();
    }

    private double GapBetween(EditorUnit above, EditorUnit below) => Snap(Math.Max(above.MarginBottom, below.MarginTop) * Palette.Unit);

    private (int Block, int Index)? NextVisible(int block, int index)
    {
        while (true)
        {
            if (Session.IsHidden(block, out var hidden))
            {
                if (hidden.To >= Session.Markdown.Blocks.Count) return null;
                (block, index) = (hidden.To, -1);
            }
            int next = LayoutOf(block).NextVisible(index);
            if (next >= 0) return (block, next);
            if (++block >= Session.Markdown.Blocks.Count) return null;
            index = -1;
        }
    }

    private (int Block, int Index)? PreviousVisible(int block, int index)
    {
        while (true)
        {
            if (Session.IsHidden(block, out var hidden)) (block, index) = (hidden.From - 1, LayoutOf(hidden.From - 1).Units.Length);
            int previous = LayoutOf(block).PreviousVisible(index);
            if (previous >= 0) return (block, previous);
            if (--block < 0) return null;
            index = LayoutOf(block).Units.Length;
        }
    }

    private EditorUnit UnitAt((int Block, int Index) at) => LayoutOf(at.Block).Units[at.Index];

    private (int Block, int Index)? ResolveAnchor()
    {
        int block = Session.Markdown.IndexOf(_anchor.Offset);
        int relative = _anchor.Offset - Session.Markdown.StartOf(block);
        var layout = LayoutOf(block);
        int index = -1;
        for (int i = 0; i < layout.Units.Length && layout.Units[i].Start <= relative; i++) if (layout.Visible[i]) index = i;
        if (index >= 0) return (block, index);
        return NextVisible(block, -1) ?? PreviousVisible(block, 0);
    }

    private void SetAnchor((int Block, int Index) at, double delta) => _anchor = (Session.Markdown.StartOf(at.Block) + UnitAt(at).Start, delta);

    /// <summary>Moves the anchor to the topmost unit that is visible, measuring what is passed on the way.</summary>
    private (int Block, int Index) Normalize((int Block, int Index) at, ref double delta)
    {
        while (true)
        {
            var layout = Ensure(at.Block, at.Index);
            if (delta >= layout.Height)
            {
                if (NextVisible(at.Block, at.Index) is not { } next) return at;
                double gap = GapBetween(UnitAt(at), UnitAt(next));
                if (delta < layout.Height + gap) return at;
                delta -= layout.Height + gap;
                at = next;
                continue;
            }
            if (delta >= 0) return at;
            if (PreviousVisible(at.Block, at.Index) is not { } previous)
            {
                delta = Math.Max(delta, -TopPadding);
                return at;
            }
            double above = GapBetween(UnitAt(previous), UnitAt(at));
            delta += above + Ensure(previous.Block, previous.Index).Height;
            at = previous;
        }
    }

    private void UpdateViewport()
    {
        if (ActualHeight <= 0 || ActualWidth <= 0) return;
        if (ColumnWidth == 0) UpdateColumn();
        _isValid = true;
        UpdateActive();
        for (int attempt = 0; attempt < 3 && !Place(); attempt++) { }
        Draw();
        DrawSelection();
        PlaceCaret();
        DrawOverlay();
        ScrollChanged?.Invoke();
        ScheduleIdleWork();
    }

    /// <summary>Lays out from the anchor downwards. Returns false when the end of the document forced the anchor to move.</summary>
    private bool Place()
    {
        _placed.Clear();
        if (ResolveAnchor() is not { } at) return true;
        double delta = _anchor.Delta;
        at = Normalize(at, ref delta);
        SetAnchor(at, delta);
        double y = -delta;
        (int, int)? above = PreviousVisible(at.Block, at.Index);
        double gap = above is { } first ? GapBetween(UnitAt(first), UnitAt(at)) : 0;
        (int Block, int Index)? current = at;
        while (current is { } here && y < ActualHeight)
        {
            var layout = Ensure(here.Block, here.Index);
            var unit = UnitAt(here);
            _placed.Add(new Placed(here.Block, here.Index, unit, Session.Markdown.StartOf(here.Block), layout, y, gap));
            y += layout.Height;
            current = NextVisible(here.Block, here.Index);
            if (current is { } next)
            {
                gap = GapBetween(unit, UnitAt(next));
                y += gap;
            }
        }
        if (current is not null || y + BottomPadding >= ActualHeight) return true;
        double missing = ActualHeight - y - BottomPadding;
        bool atTop = above is null && delta <= -TopPadding + 0.5;
        if (atTop) return true;
        SetAnchor(at, delta - missing);
        return false;
    }

    private UnitLayout Ensure(int block, int index)
    {
        var blockLayout = LayoutOf(block);
        var unit = blockLayout.Units[index];
        var layout = unit.View as UnitLayout;
        if (layout is null || !IsCurrent(layout, unit, block, blockLayout))
        {
            var before = layout;
            // Pictures of the same block at another width or in other colors have no line in common.
            var replaced = (before ?? unit.Replaced as UnitLayout) is { IsDisposed: false } known && known.Version == _version ? known : null;
            layout = Create(block, unit, blockLayout, replaced);
            unit.View = layout;
            if (before is not null) Forget(before);
            if (replaced is not null) Forget(replaced);
            unit.Replaced = null;
            layout.Measured = _measured.AddLast(layout);
            _measuredSize += layout.Size;
        }
        if (Math.Abs(blockLayout.Heights[index] - layout.Height) > 0.01)
        {
            blockLayout.Heights[index] = layout.Height;
            blockLayout.IsDirty = true;
        }
        return layout;
    }

    private (int A, int B) CaretsIn(EditorUnit unit, int origin)
    {
        var selection = Session.Selection;
        int a = selection.Active - origin, b = selection.Anchor - origin;
        if (!IsKeyboardFocused && !_showsCaret) return (-1, -1);
        return (a >= unit.Start && a <= unit.End ? a : -1, b >= unit.Start && b <= unit.End ? b : -1);
    }

    /// <summary>Reads heights and positions for the scroll bar. Everything off screen counts with its estimate.</summary>
    public double VerticalOffset
    {
        get
        {
            if (_placed.Count == 0) return 0;
            var first = _placed[0];
            return Math.Max(0, TopPadding + _map.Top(first.Block) + LayoutOf(first.Block).Tops[first.Index] - first.Y);
        }
    }

    /// <summary>Where the text begins that is shown at a height of the window.</summary>
    public int OffsetAt(double y)
    {
        EnsureValid();
        int offset = _anchor.Offset;
        foreach (var placed in _placed)
        {
            if (placed.Y > y) break;
            offset = placed.Origin + placed.Unit.Start;
        }
        return offset;
    }

    public double ExtentHeight => TopPadding + _map.Total + BottomPadding;

    public void ScrollBy(double distance)
    {
        if (distance == 0) return;
        EnsureValid();
        if (Math.Abs(distance) > ActualHeight * 4)
        {
            ScrollTo(VerticalOffset + distance);
            return;
        }
        _isScrollingUp = distance < 0;
        _anchor.Delta += distance;
        Invalidate();
    }

    /// <summary>Jumps to a position measured in estimates, as a drag of the scroll bar does.</summary>
    public void ScrollTo(double offset)
    {
        StopAnimation();
        double y = Math.Clamp(offset, 0, Math.Max(0, ExtentHeight - ActualHeight)) - TopPadding;
        if (y <= 0)
        {
            _anchor = (0, y);
            Invalidate();
            return;
        }
        int block = _map.IndexAt(y);
        var layout = LayoutOf(block);
        double inside = y - _map.Top(block);
        int index = layout.Units.Length == 0 ? -1 : layout.UnitAt(inside);
        if (index < 0)
        {
            _anchor = (Session.Markdown.StartOf(block), 0);
            Invalidate();
            return;
        }
        SetAnchor((block, index), inside - layout.Tops[index]);
        Invalidate();
    }

    // ---- Drawing -----------------------------------------------------------------------------------------------

    private readonly HashSet<UnitVisual> _next = [];

    private void Draw()
    {
        _next.Clear();
        int activeTop = IsFocusMode ? Session.Markdown.IndexOf(Session.Caret) : -1;
        foreach (var placed in _placed)
        {
            var visual = placed.Layout.Visual ??= new UnitVisual();
            int key = DecorationKey(placed);
            if (!visual.IsDrawn || visual.DecorationKey != key)
            {
                using (var dc = visual.Back.RenderOpen()) DrawBack(dc, placed);
                using (var dc = visual.Front.RenderOpen()) DrawFront(dc, placed);
                visual.IsDrawn = true;
                visual.DecorationKey = key;
            }
            double opacity = activeTop >= 0 && placed.Block != activeTop ? 0.3 : 1;
            if (visual.Opacity != opacity) visual.Back.Opacity = visual.Front.Opacity = visual.Opacity = opacity;
            visual.Back.Offset = visual.Front.Offset = new Vector(ColumnLeft, Snap(placed.Y));
            _next.Add(visual);
            if (_shown.Add(visual))
            {
                _backs.Children.Add(visual.Back);
                _fronts.Children.Add(visual.Front);
            }
        }
        _shown.RemoveWhere(visual =>
        {
            if (_next.Contains(visual)) return false;
            _backs.Children.Remove(visual.Back);
            _fronts.Children.Remove(visual.Front);
            return true;
        });
    }

    private DispatcherOperation? _idle;
    private DispatcherOperation? _wrapping;

    /// <summary>Measures the units just below the viewport while nothing else happens, so scrolling finds them ready.</summary>
    private bool _isScrollingUp;

    private void ScheduleIdleWork()
    {
        if (_placed.Exists(static p => p.Layout.IsUnfinished) && _wrapping is not { Status: DispatcherOperationStatus.Pending })
        {
            // Below the priority of input, so keys that wait go first.
            _wrapping = Dispatcher.InvokeAsync(() =>
            {
                bool found = false;
                foreach (var placed in _placed)
                    if (placed.Layout.IsUnfinished) placed.Layout.IsStale = found = true;
                if (found) Invalidate();
            }, DispatcherPriority.Background);
        }
        if (_idle is { Status: DispatcherOperationStatus.Pending } || _placed.Count == 0) return;
        _idle = Dispatcher.InvokeAsync(() =>
        {
            if (!_isValid || _placed.Count == 0) return;
            // What the next frames will show is laid out between them.
            var edge = _isScrollingUp ? _placed[0] : _placed[^1];
            var at = (edge.Block, edge.Index);
            double height = 0;
            long start = Stopwatch.GetTimestamp();
            while (height < ActualHeight / 2 && Stopwatch.GetElapsedTime(start).TotalMilliseconds < 4 && (_isScrollingUp ? PreviousVisible(at.Block, at.Index) : NextVisible(at.Block, at.Index)) is { } next)
            {
                height += Ensure(next.Block, next.Index).Height;
                at = next;
            }
            Trim();
        }, DispatcherPriority.Background);
    }

    private readonly LinkedList<UnitLayout> _measured = [];
    private long _measuredSize;

    private void Forget(UnitLayout layout)
    {
        if (layout.Measured is { } node)
        {
            _measured.Remove(node);
            _measuredSize -= layout.Size;
            layout.Measured = null;
        }
        layout.Dispose();
        layout.Visual = null;
    }

    /// <summary>Frees layouts that have not been on screen for a while. Their heights stay known.</summary>
    private void Trim()
    {
        const int Keep = 1500, KeepCharacters = 150_000;
        for (var node = _measured.First; node is not null && (_measured.Count > Keep || _measuredSize > KeepCharacters);)
        {
            var layout = node.Value;
            node = node.Next;
            if (layout.Visual is not { } visual || !_shown.Contains(visual)) Forget(layout);
        }
    }
}
