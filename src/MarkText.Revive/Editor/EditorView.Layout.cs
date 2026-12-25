using System.Globalization;
using MarkText.Revive.Core.Highlighting;

namespace MarkText.Revive.Editor;

internal sealed partial class EditorView
{
    private double CodePadding => Snap(Palette.CodeSize);
    private double LineNumberWidth => Snap(Palette.CodeSize * 2.6);

    private TextRole RoleOf(EditorUnit unit)
    {
        if (unit.Kind is UnitKind.Code) return new TextRole(TextRoleKind.Code);
        if (unit.Kind is UnitKind.Source) return new TextRole(TextRoleKind.Source);
        if (unit.Kind is UnitKind.Fence) return new TextRole(TextRoleKind.Label);
        if (unit.Kind is UnitKind.TableRow) return new TextRole(unit.LineFrom == 0 ? TextRoleKind.TableHeader : TextRoleKind.Body);
        if (unit.Leaf.Kind == BlockKind.Heading) return new TextRole(TextRoleKind.Heading, unit.Leaf.Level);
        if (unit.Leaf.Kind == BlockKind.LinkDefinition) return new TextRole(TextRoleKind.Definition);
        for (int i = unit.Containers.Length - 1; i >= 0; i--)
        {
            var container = unit.Containers[i];
            if (container is { Kind: BlockKind.ListItem, Task: TaskState.Checked } && !Palette.IsPage) return new TextRole(TextRoleKind.Done);
            if (container.Kind == BlockKind.BlockQuote) return new TextRole(TextRoleKind.Quote);
        }
        return new TextRole(TextRoleKind.Body);
    }

    private double WidthOf(EditorUnit unit)
    {
        var (left, right) = IndentOf(unit);
        return Math.Max(40, ColumnWidth - left - right);
    }

    private bool IsCurrent(UnitLayout layout, EditorUnit unit, int block, BlockLayout blockLayout)
    {
        if (layout.IsDisposed || layout.IsStale || layout.Version != _version || layout.Width != WidthOf(unit) || layout.Role != RoleOf(unit)) return false;
        if (layout.DependsOnLinks && layout.LinksVersion != Session.Markdown.LinksVersion) return false;
        int origin = Session.Markdown.StartOf(block);
        var (a, b) = CaretsIn(unit, origin);
        if (layout.ForCaretInside is { } inside && inside != (a >= 0 || b >= 0)) return false;
        if (layout.ForActiveLeaf is { } active && active != ReferenceEquals(unit.Leaf, _activeLeaf)) return false;
        if (!ReferenceEquals(layout.Composition, a >= 0 && unit.IsEditable ? _composition : null)) return false;
        int shift = layout.BuiltStart - unit.Start;
        if (!layout.IsProjectedFor(a < 0 ? -1 : a + shift, b < 0 ? -1 : b + shift)) return false;
        switch (unit.Kind)
        {
            case UnitKind.TableRow:
                var columns = ColumnsOf(blockLayout.Leaf(unit.Leaf), unit.Leaf, origin, layout.Width);
                return layout is TableRowLayout row && ReferenceEquals(row.Columns, columns) && (ReferenceEquals(row.Alignments, unit.Leaf.Alignments) || row.Alignments.AsSpan().SequenceEqual(unit.Leaf.Alignments));
            case UnitKind.Code when layout is TextUnitLayout code:
                var state = blockLayout.Leaf(unit.Leaf);
                PrepareHighlighter(state, unit.Leaf, origin);
                return code.Language == state.Language && Equals(code.StartState, StartStateOf(state, unit, origin));
            case UnitKind.Preview:
                return IsPreviewCurrent((DrawnLayout)layout, blockLayout.Leaf(unit.Leaf), unit.Leaf, origin);
            default:
                return true;
        }
    }

    /// <param name="replaced">Layout that the new one takes the place of, and may take lines from.</param>
    private UnitLayout Create(int block, EditorUnit unit, BlockLayout blockLayout, UnitLayout? replaced)
    {
        int origin = Session.Markdown.StartOf(block);
        double width = WidthOf(unit);
        var role = RoleOf(unit);
        var (a, b) = CaretsIn(unit, origin);
        var composition = a >= 0 && unit.IsEditable ? _composition : null;
        var reference = new UnitRef(block, 0, origin, unit);
        switch (unit.Kind)
        {
            case UnitKind.Rule when a < 0 && b < 0:
            {
                double height = Palette.TypographyOf.LineHeight;
                return new DrawnLayout(height, unit.Start, dc =>
                {
                    if (Palette.Theme.Style?.RuleHeight is { } thickness)
                    {
                        dc.DrawRectangle(Palette.Brush("hrColor"), null, new Rect(0, Snap(height / 2), width, Math.Max(1, Snap(thickness * Palette.Unit))));
                        return;
                    }
                    var pen = new Pen(Palette.Brush("hrColor"), 2 * Palette.Unit) { DashStyle = new DashStyle([3, 2], 0), DashCap = PenLineCap.Flat };
                    dc.DrawLine(pen, new Point(0, Snap(height / 2)), new Point(width, Snap(height / 2)));
                }) { Version = _version, Width = width, BuiltStart = unit.Start, Role = role, ForCaretInside = false };
            }
            case UnitKind.Preview:
                return CreatePreview(Session.Markdown.Blocks[block], blockLayout.Leaf(unit.Leaf), unit, origin, width, role);
            case UnitKind.TableRow:
                return CreateRow(reference, blockLayout.Leaf(unit.Leaf), width, role, a, b, composition, replaced as TableRowLayout);
            case UnitKind.Code:
                return CreateCode(reference, blockLayout.Leaf(unit.Leaf), width, role, a, composition, (replaced as TextUnitLayout)?.Flow);
        }

        var text = reference.TextIn(Session.Text);
        bool isActive = ReferenceEquals(unit.Leaf, _activeLeaf);
        Projection projection;
        Point padding = default;
        double bottom = 0;
        switch (unit.Kind)
        {
            case UnitKind.Fence:
                projection = Projection.Plain(isActive ? text.Text : string.Empty);
                // The language stands in the upper margin of the code and takes no room of its own.
                padding = new Point(CodePadding, 0);
                bottom = CodePadding + 1 - Palette.Style(role).LineHeight;
                break;
            case UnitKind.Rule:
                projection = Projection.Plain(text.Text, InlineStyle.Marker);
                break;
            case UnitKind.Source:
                projection = HighlightSource(unit, text.Text);
                break;
            default:
                projection = Session.Project(reference, text, a < 0 ? -1 : text.FromSource(a), b < 0 ? -1 : text.FromSource(b));
                break;
        }
        double right = 0;
        var alignment = ColumnAlignment.None;
        if (role.Kind == TextRoleKind.Heading && Palette.HeadingOf(role.Level) is { } look)
        {
            alignment = look.Alignment;
            if (unit.IsFirstOfLeaf && unit.IsLastOfLeaf)
            {
                bool hasBack = look.Back.A > 0;
                right = hasBack ? HeadingPadding : 0;
                padding = new Point(Math.Max(right, look.Left.IsVisible ? look.Left.Width * Palette.Unit + HeadingPadding : 0), hasBack ? Snap(2 * Palette.Unit) : 0);
                bottom = look.Bottom.IsVisible ? Snap(look.Bottom.Width * Palette.Unit + (hasBack ? 0 : 5 * Palette.Unit)) : padding.Y;
            }
        }
        var flow = new TextFlow(Palette, projection, role, width - padding.X - right, new FlowOptions
        {
            Wrap = true, Alignment = alignment, Objects = ObjectsOf(reference.Block), Composition = composition,
            CompositionDisplay = composition is null ? 0 : projection.ToDisplay(text.FromSource(a)),
        }, (replaced as TextUnitLayout)?.Flow);
        return new TextUnitLayout(flow, text, padding, bottom)
        {
            Version = _version, Width = width, BuiltStart = unit.Start, LinksVersion = Session.Markdown.LinksVersion, Role = role, Composition = composition,
            ForActiveLeaf = unit.Kind == UnitKind.Fence ? isActive : null, ForCaretInside = unit.Kind == UnitKind.Rule ? true : null,
        };
    }

    private double HeadingPadding => Snap(10 * Palette.Unit);

    /// <summary>Lines and boxes that a theme puts around a heading.</summary>
    private void DrawHeading(DrawingContext dc, HeadingStyle look, TextUnitLayout layout, double width)
    {
        double u = Palette.Unit, left = 0, to = width;
        if (look.IsShrunk)
        {
            left = layout.Flow.Lines.Min(static l => l.X);
            to = Math.Min(width, layout.Flow.Lines.Max(static l => l.X + l.Text.Width) + layout.Origin.X + (look.Back.A > 0 ? HeadingPadding : 0));
        }
        if (look.Back.A > 0) dc.DrawRoundedRectangle(Palette.Brush(look.Back), null, new Rect(left, 0, Math.Max(0, to - left), layout.Height), 3 * u, 3 * u);
        if (look.Left.IsVisible) dc.DrawRectangle(Palette.Brush(look.Left.Color), null, new Rect(left, 0, Math.Max(1, Snap(look.Left.Width * u)), layout.Height));
        double line = Math.Max(1, Snap(look.Bottom.Width * u));
        if (look.Bottom.IsVisible) dc.DrawRectangle(Palette.Brush(look.Bottom.Color), null, new Rect(left, layout.Height - line, Math.Max(0, to - left), line));
    }

    // ---- Code --------------------------------------------------------------------------------------------------

    private void PrepareHighlighter(LeafState state, Block leaf, int origin)
    {
        string language = UnitBuilder.LanguageOf(leaf, Session.Text, origin);
        if (state.Language == language) return;
        state.Language = language;
        state.Highlighter = Highlighter.For(language);
        state.ChunkStates.RemoveRange(1, state.ChunkStates.Count - 1);
    }

    private LineState StartStateOf(LeafState state, EditorUnit unit, int origin)
    {
        int chunk = unit.LineFrom / EditorUnit.CodeChunkLines;
        if (state.Highlighter is null || chunk == 0) return LineState.Start;
        if (chunk - state.ChunkStates.Count > 100) HighlightInBackground(state, unit.Leaf, origin);
        if (state.IsHighlighting && chunk >= state.ChunkStates.Count) return state.ChunkStates[^1];
        var tokens = new List<Token>();
        while (state.ChunkStates.Count <= chunk) state.ChunkStates.Add(ScanChunk(state.Highlighter, Session.Text, unit.Leaf, origin, state.ChunkStates.Count - 1, state.ChunkStates[^1], tokens));
        return state.ChunkStates[chunk];
    }

    private static LineState ScanChunk(Highlighter highlighter, Rope text, Block leaf, int origin, int chunk, LineState state, List<Token> tokens)
    {
        int end = Math.Min(leaf.Lines.Count, (chunk + 1) * EditorUnit.CodeChunkLines);
        for (int i = chunk * EditorUnit.CodeChunkLines; i < end; i++)
        {
            tokens.Clear();
            state = highlighter.Tokenize(text.ToString(origin + leaf.Lines[i].Start, leaf.Lines[i].Length), state, tokens);
        }
        return state;
    }

    /// <summary>Works through a very long code block off the UI thread, so a jump to its end does not wait for it.</summary>
    private async void HighlightInBackground(LeafState state, Block leaf, int origin)
    {
        if (state.IsHighlighting) return;
        state.IsHighlighting = true;
        var (text, highlighter, start) = (Session.Text, state.Highlighter!, state.ChunkStates.ToList());
        var found = await Task.Run(() =>
        {
            var tokens = new List<Token>();
            int chunks = (leaf.Lines.Count - 1) / EditorUnit.CodeChunkLines + 1;
            while (start.Count < chunks) start.Add(ScanChunk(highlighter, text, leaf, origin, start.Count - 1, start[^1], tokens));
            return start;
        });
        state.IsHighlighting = false;
        if (!ReferenceEquals(text, Session.Text) || state.Highlighter != highlighter) return;
        state.ChunkStates.Clear();
        state.ChunkStates.AddRange(found);
        Invalidate();
    }

    private TextUnitLayout CreateCode(UnitRef reference, LeafState state, double width, TextRole role, int caret, Composition? composition, TextFlow? replaced)
    {
        var unit = reference.Unit;
        PrepareHighlighter(state, unit.Leaf, reference.Origin);
        var text = reference.TextIn(Session.Text);
        var start = StartStateOf(state, unit, reference.Origin);
        var projection = state.Highlighter is null ? Projection.Plain(text.Text) : Highlight(state.Highlighter, text.Text, start);
        double left = CodePadding + (Palette.LineNumbers ? LineNumberWidth - CodePadding / 2 : 0), top = unit.IsFirstOfLeaf && (!unit.Leaf.HasFenceLine || Palette.IsPage) ? CodePadding : 0;
        double inner = Math.Max(20, width - left - CodePadding);
        double before = replaced?.WidestLine ?? 0;
        var flow = new TextFlow(Palette, projection, role, inner, new FlowOptions
        {
            Wrap = Palette.WrapCode, Composition = composition, CompositionDisplay = composition is null ? 0 : text.FromSource(caret),
        }, replaced);
        double clip = Palette.WrapCode ? double.PositiveInfinity : inner + CodePadding;
        MeasureWidest(state, reference, flow.WidestLine, before, clip);
        return new TextUnitLayout(flow, text, new Point(left, top), unit.IsLastOfLeaf ? CodePadding : 0)
        {
            Version = _version, Width = width, BuiltStart = unit.Start, Role = role, Composition = composition, StartState = start, Language = state.Language,
            ClipWidth = clip, ScrollX = () => state.ScrollX,
        };
    }

    private static Projection Highlight(Highlighter highlighter, string text, LineState state)
    {
        var runs = new List<ProjectionRun>();
        var tokens = new List<Token>();
        int at = 0;
        for (int from = 0; ;)
        {
            int end = text.IndexOf('\n', from);
            if (end < 0) end = text.Length;
            tokens.Clear();
            // Tokens of a line of a hundred thousand characters would make thousands of runs that nobody can read.
            if (end - from <= 20_000) state = highlighter.Tokenize(text.AsSpan(from, end - from), state, tokens);
            foreach (var token in tokens)
            {
                Plain(from + token.Start);
                runs.Add(new ProjectionRun(at, token.Length, at, token.Length, InlineStyle.None, Color: token.Class));
                at += token.Length;
            }
            if (end == text.Length) break;
            from = end + 1;
        }
        Plain(text.Length);
        return Projection.Styled(text, [.. runs]);

        void Plain(int until)
        {
            if (until > at) runs.Add(new ProjectionRun(at, until - at, at, until - at, InlineStyle.None));
            at = Math.Max(at, until);
        }
    }

    private static readonly Highlighter s_markdown = Highlighter.For("markdown")!;

    private static Projection HighlightSource(EditorUnit unit, string text) =>
        unit.Leaf.Kind is BlockKind.CodeBlock or BlockKind.MathBlock or BlockKind.FrontMatter or BlockKind.HtmlBlock
            ? Projection.Plain(text) : Highlight(s_markdown, text, LineState.Start);

    // ---- Tables ------------------------------------------------------------------------------------------------

    private readonly Dictionary<string, (float Total, float Word)> _cellWidths = [];
    private int _cellWidthsVersion;

    /// <summary>How much the columns of a table that has to wrap may be off after an edit.</summary>
    internal static double ColumnTolerance { get; set; } = 24;

    private double[] ColumnsOf(LeafState state, Block table, int origin, double width)
    {
        if (state.Columns is not null && ReferenceEquals(state.ColumnsOf, table) && state.ColumnsVersion == _version) return state.Columns;
        if (_cellWidthsVersion != _version || _cellWidths.Count > 200_000) _cellWidths.Clear();
        _cellWidthsVersion = _version;
        int count = table.Alignments!.Length;
        Span<double> longest = count <= 64 ? stackalloc double[count] : new double[count];
        Span<double> words = count <= 64 ? stackalloc double[count] : new double[count];
        longest.Clear();
        words.Clear();
        for (int r = 0; r < table.Rows!.Count; r++)
        {
            var cells = table.Rows[r].Cells;
            for (int c = 0; c < Math.Min(count, cells.Length); c++)
            {
                var (total, word) = MeasureCell(Session.Text.ToString(origin + cells[c].Start, cells[c].Length), r == 0);
                longest[c] = Math.Max(longest[c], total);
                words[c] = Math.Max(words[c], word);
            }
        }
        double padding = 2 * TableRowLayout.PaddingX * Palette.Unit, most = 0, least = 0, smallest = Palette.FontSize * 2 + padding;
        for (int c = 0; c < count; c++)
        {
            longest[c] = Math.Max(smallest, longest[c] * 1.01 + 2 + padding);
            words[c] = Math.Min(longest[c], Math.Max(smallest, words[c] + 2 + padding));
            most += longest[c];
            least += words[c];
        }
        var columns = new double[count];
        double available = width - 1;
        for (int c = 0; c < count; c++)
        {
            columns[c] = Snap(most <= available ? longest[c]
                : least >= available ? Math.Max(Palette.FontSize + padding, words[c] * available / least)
                : words[c] + (longest[c] - words[c]) * (available - least) / (most - least));
        }
        bool isSameView = state.ColumnsVersion == _version;
        (state.ColumnsOf, state.ColumnsVersion) = (table, _version);
        // The same widths keep the same array, by which rows recognize that they are still valid.
        if (state.Columns is { } old && (old.AsSpan().SequenceEqual(columns) || isSameView && most > available && IsCloseTo(old, columns, words))) return old;
        return state.Columns = columns;

        // Where the text of a table has to wrap, every typed character would move all columns a little and wrap every row again.
        // They stay until it makes a difference.
        bool IsCloseTo(double[] before, double[] after, ReadOnlySpan<double> needed)
        {
            if (before.Length != after.Length || Math.Abs(before.Sum() - available) > 2 * before.Length) return false;
            for (int c = 0; c < before.Length; c++) if (Math.Abs(before[c] - after[c]) > ColumnTolerance * Palette.Unit || before[c] < Math.Min(after[c], needed[c]) - 0.5) return false;
            return true;
        }
    }

    private (float Total, float Word) MeasureCell(string text, bool isHeader)
    {
        string key = isHeader ? "\u0001" + text : text;
        if (_cellWidths.TryGetValue(key, out var known)) return known;
        var role = new TextRole(isHeader ? TextRoleKind.TableHeader : TextRoleKind.Body);
        double total = 0, word = 0;
        if (text.AsSpan().IndexOfAny("*_`[<$~&:\\!^=") < 0 && !text.Contains("http", StringComparison.Ordinal))
        {
            (total, word) = Palette.Measure(text, Palette.Run(role, InlineStyle.None, null));
        }
        else
        {
            var projection = Projection.Inline(text, InlineParser.Parse(text, Session.Markdown.Options, Session.Markdown.Links), 0, text.Length, -1, -1, Session.ProjectionOptions with { IsTableCell = true });
            double line = 0;
            foreach (var run in projection.Runs)
            {
                if (run.DisplayLength == 0) continue;
                var properties = Palette.Run(role, run.Style, null);
                if (run.Object != InlineObject.None)
                {
                    double size = CreateObject(run, properties, ColumnWidth / 2)?.Width ?? 0;
                    line += size;
                    word = Math.Max(word, size);
                }
                else
                {
                    var (width, part) = Palette.Measure(projection.Display.Substring(run.DisplayStart, run.DisplayLength), properties);
                    line += width + (run.Style.HasFlag(InlineStyle.Code) ? Palette.FontSize * 0.6 : 0);
                    word = Math.Max(word, part);
                }
                total = Math.Max(total, line);
                if (projection.Display.AsSpan(run.DisplayStart, run.DisplayLength).Contains('\n')) line = 0;
            }
        }
        return _cellWidths[key] = ((float)total, (float)word);
    }

    private TableRowLayout CreateRow(UnitRef reference, LeafState state, double width, TextRole role, int a, int b, Composition? composition, TableRowLayout? replaced)
    {
        var unit = reference.Unit;
        var columns = ColumnsOf(state, unit.Leaf, reference.Origin, width);
        var row = new TableRowLayout(Palette, unit.LineFrom, unit.IsLastOfLeaf)
        {
            Columns = columns, Alignments = unit.Leaf.Alignments!, Version = _version, Width = width, BuiltStart = unit.Start, LinksVersion = Session.Markdown.LinksVersion, Role = role, Composition = composition,
        };
        int caretCell = a < 0 ? -1 : EditorSession.CellAt(reference, reference.Origin + a), anchorCell = b < 0 ? -1 : EditorSession.CellAt(reference, reference.Origin + b);
        for (int c = 0; c < Math.Min(columns.Length, unit.Row.Cells.Length); c++)
        {
            var segment = c == caretCell ? EditorSession.CellSegment(reference, c, reference.Origin + a) : unit.Row.Cells[c];
            var text = new UnitText(Session.Text, reference.Origin, [segment]);
            var projection = Session.Project(reference, text, c == caretCell ? text.FromSource(a) : -1, c == anchorCell ? text.FromSource(b) : -1);
            var composed = c == caretCell ? composition : null;
            row.Add(new TextFlow(Palette, projection, role, Math.Max(10, columns[c] - 2 * TableRowLayout.PaddingX * Palette.Unit), new FlowOptions
            {
                Wrap = true, Alignment = unit.Leaf.Alignments![c], Objects = ObjectsOf(reference.Block), Composition = composed,
                CompositionDisplay = composed is null ? 0 : projection.ToDisplay(text.FromSource(a)),
            }, replaced?.FlowAt(c)), text, segment);
        }
        row.Finish();
        return row;
    }

    // ---- Decorations -------------------------------------------------------------------------------------------

    private int DecorationKey(Placed placed)
    {
        var hash = new HashCode();
        hash.Add(placed.GapAbove);
        hash.Add(placed.Unit.OpensContainers);
        hash.Add(placed.Unit.IsFirstOfLeaf);
        hash.Add(placed.Unit.IsLastOfLeaf);
        hash.Add(placed.Unit.LineFrom);
        hash.Add(FoldMarkOf(placed) switch { null => 0, false => 1, true => 2 });
        foreach (var container in placed.Unit.Containers)
        {
            hash.Add(container.Kind);
            hash.Add(container.Task);
            hash.Add(container.Ordered);
            hash.Add(container.ListStart + container.Index);
            hash.Add(container.ListStyle);
            hash.Add(container.ListDelimiter);
            if (container.Kind == BlockKind.BlockQuote) hash.Add(AlertOf(container, placed.Origin)?.Type);
        }
        if (placed.Unit.Kind == UnitKind.Code && placed.Layout is TextUnitLayout { ScrollX: { } scroll }) hash.Add(scroll());
        return hash.ToHashCode();
    }

    private GitHubAlert? AlertOf(Block quote, int origin) =>
        Session.Markdown.Options.GitHubAlerts ? GitHubAlert.Detect(Session.Text, origin, quote) : null;

    private void DrawBack(DrawingContext dc, Placed placed)
    {
        var unit = placed.Unit;
        double x = 0, u = Palette.Unit, height = placed.Layout.Height;
        for (int i = 0; i < unit.Containers.Length; i++)
        {
            var container = unit.Containers[i];
            double top = i >= unit.Containers.Length - unit.OpensContainers ? 0 : -placed.GapAbove;
            switch (container.Kind)
            {
                case BlockKind.BlockQuote:
                    var brush = AlertOf(container, placed.Origin) is { } alert ? Palette.Brush(Palette.Theme.Alert(alert.Type)) : Palette.Brush("blockquoteBorderColor");
                    if (Palette.Theme.Style?.QuoteBack is { A: > 0 } back)
                    {
                        // The space above the first line and below the last one belongs to the quote as well.
                        bool ends = placed.Index + 1 >= LayoutOf(placed.Block).Units.Length || !LayoutOf(placed.Block).Units[placed.Index + 1].Containers.Contains(container);
                        double from = top == 0 ? -6 * u : top;
                        dc.DrawRectangle(Palette.Brush(back), null, new Rect(Snap(x + 14 * u), from, Math.Max(0, ColumnWidth - Snap(x + 14 * u)), height - from + (ends ? 6 * u : 0)));
                    }
                    dc.DrawRectangle(brush, null, new Rect(Snap(x + 14 * u), top, Palette.Theme.Style?.QuoteBar is { } bar ? Snap(bar * u) : Snap(Math.Max(2, 2.5 * u)), height - top));
                    x += 30 * u;
                    break;
                case BlockKind.List:
                    x += 30 * u;
                    break;
                case BlockKind.FootnoteDefinition:
                    dc.DrawRectangle(Palette.Brush("footnoteBgColor"), null, new Rect(x, top - (top == 0 ? 6 * u : 0), ColumnWidth - 2 * x, height - top + 6 * u));
                    x += 16 * u;
                    break;
            }
        }
        x = IndentOf(unit).Left;
        if (unit.Kind is UnitKind.Code or UnitKind.Fence)
        {
            bool first = unit.Kind == UnitKind.Fence || unit.IsFirstOfLeaf && (!unit.Leaf.HasFenceLine || Palette.IsPage), last = unit.Kind == UnitKind.Code && unit.IsLastOfLeaf;
            var box = new Rect(x, 0, placed.Layout.Width, height);
            dc.PushClip(new RectangleGeometry(box));
            var border = Palette.Theme.Style is not { } style ? Palette.Pen("editorColor10", 1) : style.CodeBorder.IsVisible ? new Pen(Palette.Brush(style.CodeBorder.Color), 1) : null;
            dc.DrawRoundedRectangle(Palette.Brush("codeBlockBgColor"), border,
                new Rect(box.X + 0.5, first ? 0.5 : -20, box.Width - 1, height + (first ? -0.5 : 20) + (last ? -0.5 : 20)), 3, 3);
            dc.Pop();
        }
        dc.PushTransform(new TranslateTransform(x, 0));
        if (unit is { Kind: UnitKind.Text, IsFirstOfLeaf: true, IsLastOfLeaf: true, Leaf.Kind: BlockKind.Heading } && placed.Layout is TextUnitLayout heading && Palette.HeadingOf(unit.Leaf.Level) is { } look) DrawHeading(dc, look, heading, WidthOf(unit));
        placed.Layout.DrawBack(dc);
        dc.Pop();
    }

    private double FirstBaseline(UnitLayout layout)
    {
        foreach (var (flow, origin) in layout.Flows) return origin.Y + flow.Lines[0].Baseline;
        return Palette.TypographyOf.Ascent + (Palette.TypographyOf.LineHeight - Palette.TypographyOf.NaturalHeight) / 2;
    }

    private FormattedText Label(string text, TextRole role, Brush brush, double size, FontWeight? weight = null)
    {
        var style = Palette.Style(role);
        var label = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, style.Typeface, size, brush, null, Palette.Formatting, Palette.PixelsPerDip);
        if (weight is { } w) label.SetFontWeight(w);
        return label;
    }

    private void DrawFront(DrawingContext dc, Placed placed)
    {
        var unit = placed.Unit;
        var layout = placed.Layout;
        double x = 0, u = Palette.Unit;
        int bullets = 0;
        for (int i = 0; i < unit.Containers.Length; i++)
        {
            var container = unit.Containers[i];
            bool opens = i >= unit.Containers.Length - unit.OpensContainers;
            switch (container.Kind)
            {
                case BlockKind.BlockQuote: x += 30 * u; break;
                case BlockKind.List:
                    x += 30 * u;
                    if (!container.Ordered) bullets++;
                    break;
                case BlockKind.FootnoteDefinition:
                    if (opens)
                    {
                        var label = Label(container.Label ?? string.Empty, new TextRole(TextRoleKind.Dimmed), Palette.Brush("editorColor50"), Palette.FontSize * 0.75);
                        dc.DrawText(label, new Point(ColumnWidth - 2 * x - label.Width - 6 * u, -4 * u));
                    }
                    x += 16 * u;
                    break;
                case BlockKind.ListItem when opens && container.Parent is { } list:
                    DrawMarker(dc, list, container, x, FirstBaseline(layout), bullets);
                    break;
            }
        }
        if (FoldMarkOf(placed) is { } isFolded) DrawFoldMark(dc, FoldMarkBounds(unit, layout), isFolded);
        x = IndentOf(unit).Left;
        if (unit.Kind == UnitKind.Code && Palette.LineNumbers && layout is TextUnitLayout code) DrawLineNumbers(dc, code, x + LineNumberWidth - CodePadding / 2, unit.LineFrom + 1);
        if (unit.Kind == UnitKind.Source && Palette.SourceLineNumbers && unit.IsFirstOfLeaf && layout is TextUnitLayout source)
        {
            var number = Label((unit.LineFrom + 1).ToString(CultureInfo.InvariantCulture), new TextRole(TextRoleKind.Source), Palette.Brush("editorColor30"), Palette.CodeSize);
            dc.DrawText(number, new Point(-number.Width - 14 * u, source.Flow.Lines[0].Baseline - number.Baseline));
        }
        dc.PushTransform(new TranslateTransform(x, 0));
        layout.Draw(dc);
        dc.Pop();
    }

    private Block? _hoveredHeading;

    private bool IsFoldable(Placed placed) =>
        placed.Unit is { Kind: UnitKind.Text, Leaf.Kind: BlockKind.Heading, IsFirstOfLeaf: true } && !Palette.IsPage && EditorSession.CanFold(placed.Unit.Leaf);

    /// <summary>Whether the mark for folding shows next to a heading, and in which state.</summary>
    private bool? FoldMarkOf(Placed placed)
    {
        if (!IsFoldable(placed)) return null;
        return Session.IsFolded(placed.Block, placed.Unit.Leaf) ? true : ReferenceEquals(placed.Unit.Leaf, _hoveredHeading) ? false : null;
    }

    /// <summary>Where the mark for folding is, from the left edge of the column.</summary>
    private Rect FoldMarkBounds(EditorUnit unit, UnitLayout layout)
    {
        double x = IndentOf(unit).Left;
        // The markers of the items that start here come first, and in a quote its bar.
        int at = unit.Containers.Length - 1;
        for (; at >= unit.Containers.Length - unit.OpensContainers && unit.Containers[at].Kind is BlockKind.List or BlockKind.ListItem; at--)
            if (unit.Containers[at].Kind == BlockKind.ListItem) x -= Snap(30 * Palette.Unit);
        if (at >= 0 && unit.Containers[at].Kind == BlockKind.BlockQuote) x -= Snap(16 * Palette.Unit);
        var line = layout.Flows.First();
        double size = 18, middle = line.Origin.Y + line.Flow.Lines[0].Height / 2;
        return new Rect(x - 20, Snap(middle - size / 2), size, size);
    }

    private void DrawFoldMark(DrawingContext dc, Rect bounds, bool isFolded)
    {
        var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        var pen = new Pen(Palette.Brush("editorColor60"), 1.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        // The transparent box takes the clicks between the lines.
        dc.DrawRectangle(Brushes.Transparent, null, bounds);
        Point a = new(-3.5, -2), tip = new(0, 1.8), b = new(3.5, -2);
        dc.DrawLine(pen, Turn(a), Turn(tip));
        dc.DrawLine(pen, Turn(tip), Turn(b));

        Point Turn(Point p) => isFolded ? new Point(center.X + p.Y, center.Y + p.X) : new Point(center.X + p.X, center.Y + p.Y);
    }

    private void DrawLineNumbers(DrawingContext dc, TextUnitLayout code, double right, int first)
    {
        var brush = Palette.Brush("editorColor30");
        bool isStart = true;
        foreach (var line in code.Flow.Lines)
        {
            if (isStart)
            {
                var number = Label((first++).ToString(CultureInfo.InvariantCulture), new TextRole(TextRoleKind.Code), brush, Palette.CodeSize);
                dc.DrawText(number, new Point(right - number.Width, code.Origin.Y + line.Baseline - number.Baseline));
            }
            isStart = line.Break > 0;
        }
    }

    private void DrawMarker(DrawingContext dc, Block list, Block item, double x, double baseline, int depth)
    {
        double u = Palette.Unit;
        var brush = Palette.Brush("listMarkerColor");
        if (item.Task != TaskState.None)
        {
            var box = CheckBoxBounds(x, baseline);
            bool isChecked = item.Task == TaskState.Checked, isSquare = Palette.Theme.HasSquareTasks;
            var accent = Palette.Brush("themeColor");
            double radius = isSquare ? 2 * u : box.Width / 2 - u;
            dc.DrawRoundedRectangle(isChecked ? accent : Palette.Brush("editorBgColor"), new Pen(isChecked ? accent : Palette.Brush(isSquare ? "editorColor" : "editorColor50"), 2 * u), Rect.Inflate(box, -u, -u), radius, radius);
            if (!isChecked) return;
            var pen = new Pen(isSquare ? Brushes.White : Palette.Brush("editorBgColor"), 2 * u);
            var check = new StreamGeometry();
            using (var context = check.Open())
            {
                context.BeginFigure(At(0.22, 0.42), false, false);
                context.LineTo(At(0.415, 0.617), true, false);
                context.LineTo(At(0.77, 0.265), true, false);
            }
            check.Freeze();
            dc.DrawGeometry(null, pen, check);
            return;

            Point At(double left, double top) => new(box.X + box.Width * left, box.Y + box.Height * top);
        }
        if (list.Ordered)
        {
            var number = Label(list.MarkerOf(item.Index).Shown, new TextRole(TextRoleKind.Body), brush, Palette.FontSize);
            dc.DrawText(number, new Point(x - number.Width - 7 * u, baseline - number.Baseline));
            return;
        }
        var center = new Point(x - 14 * u, baseline - Palette.FontSize * 0.28);
        double dot = 2.8 * u;
        if (depth <= 1) dc.DrawEllipse(brush, null, center, dot, dot);
        else if (depth == 2) dc.DrawEllipse(null, new Pen(brush, 1 * u), center, dot, dot);
        else dc.DrawRectangle(brush, null, new Rect(Snap(center.X - dot), Snap(center.Y - dot), Snap(2 * dot), Snap(2 * dot)));
    }

    private Rect CheckBoxBounds(double x, double baseline)
    {
        bool isSquare = Palette.Theme.HasSquareTasks;
        double size = Snap((isSquare ? 16 : 18) * Palette.Unit), middle = baseline - Palette.TypographyOf.Ascent + Palette.TypographyOf.NaturalHeight / 2;
        return new Rect(Snap(x - (isSquare ? 24 : 25) * Palette.Unit), Snap(middle - size / 2), size, size);
    }
}
