namespace MarkText.Revive.Editor;

/// <summary>Laying out a document in pages, for print and PDF.</summary>
internal sealed partial class EditorView
{
    /// <summary>A unit, or a part of one that continues on the next page.</summary>
    /// <param name="From">Where the part starts inside of the unit.</param>
    /// <param name="Y">Its place on the page.</param>
    internal readonly record struct PagePart(Placed Unit, double From, double To, double Y);

    /// <summary>Tallest picture or diagram, so that each fits on a page.</summary>
    public double MaxObjectHeight { get; init; } = double.PositiveInfinity;

    /// <summary>Asks for every picture and diagram of the document. Returns false while some of them are still loading.</summary>
    public bool PrepareObjects()
    {
        bool isReady = true;
        for (var at = NextVisible(0, -1); at is { } here; at = NextVisible(here.Block, here.Index))
        {
            var unit = UnitAt(here);
            bool isPreview = unit.Kind == UnitKind.Preview;
            // Only these can hold something to wait for, and laying out the rest twice would double the work.
            if (!isPreview && (unit.Kind is not (UnitKind.Text or UnitKind.TableRow) || !HasImage(unit, Session.Markdown.StartOf(here.Block)))) continue;
            var layout = Ensure(here.Block, here.Index);
            foreach (var (flow, _) in layout.Flows)
                if (flow.Objects?.Exists(static o => o.Visualization is ImageVisual { Entry.State: ImageState.Loading }) == true) isReady = false;
            if (layout is DrawnLayout { Content: Preview { Diagram.State: DiagramState.Loading } }) isReady = false;
        }
        return isReady;

        bool HasImage(EditorUnit unit, int origin)
        {
            string text = Session.Text.ToString(origin + unit.Start, unit.End - unit.Start);
            return text.Contains("![", StringComparison.Ordinal) || text.Contains("<img", StringComparison.OrdinalIgnoreCase);
        }
    }

    public IEnumerable<List<PagePart>> Pages(double height)
    {
        var page = new List<PagePart>();
        double y = 0;
        (int Block, int Index)? above = null;
        for (var at = NextVisible(0, -1); at is { } here; at = NextVisible(here.Block, here.Index))
        {
            var layout = Ensure(here.Block, here.Index);
            var unit = UnitAt(here);
            double gap = above is { } last && page.Count > 0 ? GapBetween(UnitAt(last), unit) : 0;
            above = here;
            var placed = new Placed(here.Block, here.Index, unit, Session.Markdown.StartOf(here.Block), layout, 0, gap);
            // A heading stays with what it announces, and the first row of a table with the second.
            double kept = unit.Leaf.Kind == BlockKind.Heading || unit.Kind == UnitKind.Fence || unit is { Kind: UnitKind.TableRow, LineFrom: 0 } ? Palette.TypographyOf.LineHeight * 2.5 : 0;
            double from = 0;
            while (true)
            {
                double free = height - y - gap, rest = layout.Height - from;
                if (rest + kept <= free || page.Count == 0 && rest <= free)
                {
                    page.Add(new PagePart(placed, from, layout.Height, y + gap));
                    y += gap + rest;
                    break;
                }
                double to = kept > 0 && page.Count > 0 ? from : BreakOf(layout, from, from + free, isEmpty: page.Count == 0);
                if (to > from) page.Add(new PagePart(placed, from, to, y + gap));
                yield return page;
                page = [];
                (y, gap) = (0, 0);
                from = to;
                placed = placed with { GapAbove = 0 };
            }
        }
        if (page.Count > 0) yield return page;
    }

    /// <summary>The last place at which a unit can be cut above a limit, or its start when all of it has to go to the next page.</summary>
    private static double BreakOf(UnitLayout layout, double from, double limit, bool isEmpty)
    {
        double best = from;
        if (layout is TextUnitLayout { Flow.Lines: { Count: > 1 } lines, Origin.Y: var top })
        {
            for (int i = 1; i < lines.Count && top + lines[i].Top <= limit; i++) best = Math.Max(best, top + lines[i].Top);
            // A single first line at the bottom of a page, or last one at the top of the next, looks lost.
            if (from == 0 && best == top + lines[1].Top && !isEmpty) return from;
            if (best == top + lines[^1].Top && lines.Count > 2 && top + lines[^2].Top > from) best = top + lines[^2].Top;
            if (best > from) return best;
        }
        return isEmpty ? limit : from;
    }

    public void DrawPart(DrawingContext dc, PagePart part)
    {
        bool isCut = part.From > 0 || part.To < part.Unit.Layout.Height;
        if (isCut) dc.PushClip(new RectangleGeometry(new Rect(-1000, part.Y, ColumnWidth + 2000, part.To - part.From)));
        dc.PushTransform(new TranslateTransform(0, part.Y - part.From));
        DrawBack(dc, part.Unit);
        DrawFront(dc, part.Unit);
        if (Palette.Page?.HasHeadingLines == true && part.Unit.Unit is { Kind: UnitKind.Text, Leaf: { Kind: BlockKind.Heading, Level: < 3 } })
            dc.DrawRectangle(Palette.Brush("editorColor10"), null, new Rect(IndentOf(part.Unit.Unit).Left, part.Unit.Layout.Height + 2, WidthOf(part.Unit.Unit), 1));
        dc.Pop();
        if (isCut) dc.Pop();
    }

    /// <summary>Links of a part with their places on the page.</summary>
    public IEnumerable<(Rect Bounds, string Url)> LinksOf(PagePart part)
    {
        double x = IndentOf(part.Unit.Unit).Left;
        foreach (var (flow, origin) in part.Unit.Layout.Flows)
        {
            foreach (var run in flow.Projection.Runs)
            {
                if (run.Node?.Url is not { Length: > 0 } url || !run.Style.HasFlag(InlineStyle.Link) || run.DisplayLength == 0) continue;
                foreach (var rect in flow.DisplayRange(run.DisplayStart, run.DisplayEnd))
                {
                    if (origin.Y + rect.Top >= part.From - 0.5 && origin.Y + rect.Bottom <= part.To + 0.5) yield return (Rect.Offset(rect, x + origin.X, origin.Y + part.Y - part.From), url);
                }
            }
        }
    }

    /// <summary>Lets go of what a finished page needed.</summary>
    public void Release(List<PagePart> page)
    {
        foreach (var part in page)
        {
            if (part.To < part.Unit.Layout.Height) continue;
            part.Unit.Layout.Dispose();
            part.Unit.Unit.View = null;
        }
        _measured.Clear();
        _measuredSize = 0;
    }

    /// <summary>Gives the view a size without showing it.</summary>
    public void SetPageWidth(double width)
    {
        ColumnWidth = width;
        ColumnLeft = 0;
        Reset();
    }
}
