using System.Windows.Threading;

namespace MarkText.Revive.Editor;

/// <summary>A block on screen, for the tools that float next to it.</summary>
internal readonly record struct LeafView(int Block, EditorUnit Unit, int Origin, Rect Bounds)
{
    public int Start => Origin + Unit.Leaf.Start;
    public int End => Origin + Unit.Leaf.End;
}

internal sealed partial class EditorView
{
    /// <summary>Shows how to open the insert menu while the caret is in an empty paragraph.</summary>
    public bool Suggests
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Invalidate();
        }
    }

    /// <summary>The block under a point. The margins next to the text belong to it.</summary>
    public LeafView? LeafAt(Point point) => UnitUnder(point) is { } placed ? ViewOf(placed) : null;

    public LeafView? LeafOf(int offset)
    {
        EnsureValid();
        return PlacedAt(offset) is { } placed ? ViewOf(placed) : null;
    }

    private LeafView ViewOf(Placed placed)
    {
        double top = double.MaxValue, bottom = double.MinValue;
        foreach (var other in _placed)
        {
            if (other.Block != placed.Block || other.Unit.Leaf != placed.Unit.Leaf) continue;
            top = Math.Min(top, other.Y);
            bottom = Math.Max(bottom, other.Y + other.Layout.Height);
        }
        var (left, right) = IndentOf(placed.Unit);
        double width = placed.Layout is TableRowLayout table ? table.TableWidth : Math.Max(0, ColumnWidth - left - right);
        return new LeafView(placed.Block, placed.Unit, placed.Origin, new Rect(ColumnLeft + left, top, width, bottom - top));
    }

    /// <summary>First and last text position of the outermost block at a point, with the place of its first line on screen.</summary>
    public (int Offset, double Top, double LineHeight)? OutermostAt(Point point)
    {
        if (UnitUnder(point) is not { } placed || placed.Unit.Kind == UnitKind.Source) return null;
        int start = Session.OutermostBlock(placed.Origin + placed.Unit.Start).Start;
        foreach (var other in _placed)
        {
            if (other.Block != placed.Block || other.Unit.Kind == UnitKind.Blank && other.Unit != placed.Unit || Session.OutermostBlock(other.Origin + other.Unit.Start).Start != start) continue;
            double line = other.Layout is TextUnitLayout text ? text.Flow.Lines[0].Height : Palette.TypographyOf.LineHeight;
            return (other.Origin + other.Unit.Start, other.Y, line);
        }
        return null;
    }

    /// <summary>Where a dragged block would go: the start of the outermost block that is closest, or the end of the text.</summary>
    public (int Offset, double Y)? GapAt(double y)
    {
        EnsureValid();
        (int Offset, double Y)? best = null;
        double distance = double.MaxValue;
        int last = -1;
        foreach (var placed in _placed)
        {
            if (placed.Unit.Kind == UnitKind.Blank && placed.Unit.Start == placed.Unit.End) continue;
            var (start, end) = Session.OutermostBlock(placed.Origin + placed.Unit.Start);
            if (start != last)
            {
                last = start;
                Consider(start, placed.Y - placed.GapAbove / 2);
            }
            Consider(end, placed.Y + placed.Layout.Height + 4);
        }
        return best;

        void Consider(int offset, double at)
        {
            if (Math.Abs(at - y) >= distance) return;
            (best, distance) = ((offset, at), Math.Abs(at - y));
        }
    }

    /// <summary>Opens the source behind a preview.</summary>
    public void EditLeaf(LeafView leaf) => Jump(leaf.Unit.Leaf.Lines.Count > 0 ? leaf.Origin + leaf.Unit.Leaf.Lines[0].Start : leaf.Start, false);

    public void Jump(int offset, bool center = true)
    {
        Focus();
        Session.MoveTo(offset);
        RevealCaret(center);
    }

    // ---- What is drawn over the text ---------------------------------------------------------------------------

    private void DrawOverlay()
    {
        using var dc = _overlayVisual.RenderOpen();
        DrawSidewaysBars(dc);
        if (Services.Misspellings is not null && !Session.SourceMode) DrawMisspellings(dc);
        if (!Suggests || Session.IsReadOnly || Session.SourceMode || !IsKeyboardFocused || IsComposing || !Session.Selection.IsEmpty) return;
        if (PlacedAt(Session.Caret) is not { Unit: { Kind: UnitKind.Text or UnitKind.Blank, Leaf.Kind: not BlockKind.Heading } unit } || unit.Start != unit.End) return;
        if (CaretBounds(Session.Caret) is not { } caret) return;
        var hint = Label(Services.Text("Type / to insert..."), new TextRole(TextRoleKind.Body), Palette.Brush("editorColor30"), Palette.FontSize);
        double x = Palette.Direction == FlowDirection.RightToLeft ? caret.X - hint.Width - 3 : caret.X + 3;
        dc.DrawText(hint, new Point(x, caret.Y + (caret.Height - hint.Height) / 2));
    }

    private void DrawMisspellings(DrawingContext dc)
    {
        var pen = Palette.Pen("deleteColor", 1);
        foreach (var placed in _placed)
        {
            if (placed.Unit.Kind is not (UnitKind.Text or UnitKind.TableRow)) continue;
            double x = ColumnLeft + IndentOf(placed.Unit).Left;
            foreach (var (flow, origin) in placed.Layout.Flows)
            {
                flow.SpellText ??= SpellTextOf(flow.Projection);
                if (flow.SpellText.Length == 0 || (flow.Misspelled ??= Services.Misspellings!(flow.SpellText)) is not { } found) continue;
                foreach (var (start, length) in found)
                    foreach (var rect in flow.DisplayRange(start, start + length)) Wave(x + origin.X + rect.Left, x + origin.X + rect.Right, placed.Y + origin.Y + rect.Bottom - rect.Height * 0.12);
            }
        }

        void Wave(double from, double to, double y)
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(new Point(from, y), false, false);
                bool up = true;
                for (double at = from + 2; at < to; at += 2, up = !up) context.LineTo(new Point(at, y + (up ? -2 : 0)), true, false);
            }
            geometry.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }
    }

    /// <summary>The words of a paragraph with everything blanked out that has no spelling: code, addresses, formulas and markers.</summary>
    private static string SpellTextOf(Projection projection)
    {
        char[] text = projection.Display.ToCharArray();
        foreach (var run in projection.Runs)
        {
            const InlineStyle Skipped = InlineStyle.Code | InlineStyle.Marker | InlineStyle.Keyboard | InlineStyle.MathSource | InlineStyle.Tag | InlineStyle.Definition;
            if (run.Object == InlineObject.None && (run.Style & Skipped) == 0) continue;
            text.AsSpan(run.DisplayStart, run.DisplayLength).Fill(' ');
        }
        bool hasLetters = false;
        for (int i = 0; i < text.Length; i++)
        {
            // Scripts without spaces have no words that the checker could look up.
            if (text[i] >= 0x2E80 && text[i] < 0xD7A4) text[i] = ' ';
            hasLetters |= char.IsLetter(text[i]);
        }
        return hasLetters ? new string(text) : string.Empty;
    }

    /// <summary>The misspelled word at an offset with its place in the document.</summary>
    public (string Word, int Start, int End)? MisspellingAt(int offset)
    {
        if (Services.Misspellings is null || PlacedAt(offset) is not { Unit.Kind: UnitKind.Text or UnitKind.TableRow } placed) return null;
        var (start, end) = Session.WordAt(offset);
        string word = Session.Text.ToString(start, end - start);
        foreach (var (flow, _) in placed.Layout.Flows)
        {
            if (flow.Misspelled is not { } found) continue;
            foreach (var (from, length) in found)
            {
                string wrong = flow.Projection.Display.Substring(from, length);
                if (wrong == word) return (word, start, end);
                // A word with an apostrophe is one word to the checker, but may be more to the caret.
                int inside = wrong.IndexOf(word, StringComparison.Ordinal);
                if (word.Length > 0 && inside >= 0 && start >= inside && start - inside + wrong.Length <= Session.Text.Length && Session.Text.ToString(start - inside, wrong.Length) == wrong) return (wrong, start - inside, start - inside + wrong.Length);
            }
        }
        return null;
    }

    /// <summary>The checker has news, for example after a word was added to the dictionary.</summary>
    public void RefreshSpelling(bool forget)
    {
        if (forget)
            foreach (var layout in _measured)
                if (!layout.IsDisposed) foreach (var (flow, _) in layout.Flows) flow.Misspelled = null;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, Invalidate);
    }
}
