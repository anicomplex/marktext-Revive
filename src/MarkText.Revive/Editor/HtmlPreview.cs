using MarkText.Revive.Core.Html;

namespace MarkText.Revive.Editor;

/// <summary>
/// The rendered form of an HTML block. It covers what people put into Markdown files: aligned paragraphs, pictures,
/// lists, tables and collapsible sections. Inline content becomes a projection, so links and pictures work as elsewhere.
/// </summary>
internal sealed class HtmlPreview : IDisposable
{
    private sealed record Look(InlineStyle Style, string? Color, ColumnAlignment Alignment, TextRole Role, InlineNode? Link, bool KeepsBlanks);

    private readonly List<(TextFlow Flow, Point Origin)> _flows = [];
    private readonly List<Action<DrawingContext>> _shapes = [];
    private readonly Palette _palette;
    private readonly Func<ProjectionRun, RunProperties, double, InlineVisual?> _objects;
    private readonly Func<HtmlNode, bool> _isOpen;
    private readonly List<(Rect Bounds, HtmlNode Details)> _summaries = [];

    public HtmlPreview(Palette palette, HtmlNode root, double width, Func<ProjectionRun, RunProperties, double, InlineVisual?> objects, Func<HtmlNode, bool> isOpen)
    {
        _palette = palette;
        _objects = objects;
        _isOpen = isOpen;
        double used = 0;
        Height = Blocks(root, 0, 0, width, new Look(InlineStyle.None, null, ColumnAlignment.None, new TextRole(TextRoleKind.Body), null, false), ref used);
    }

    /// <summary>A list of headings, each a link to its place.</summary>
    public HtmlPreview(Palette palette, IReadOnlyList<Heading> headings, double width)
    {
        (_palette, _objects, _isOpen) = (palette, static (_, _, _) => null, static _ => false);
        int least = headings.Min(static h => h.Level);
        double y = 0, step = 24 * palette.Unit;
        foreach (var heading in headings)
        {
            if (heading.Text.Length == 0) continue;
            double x = step * (heading.Level - least);
            var link = new InlineNode(InlineKind.Link, 0, 0) { Url = "#" + heading.Slug };
            var run = new ProjectionRun(0, heading.Text.Length, 0, heading.Text.Length, InlineStyle.Link, link, InlineObject.None);
            var flow = new TextFlow(palette, Projection.Styled(heading.Text, [run]), new TextRole(TextRoleKind.Body), Math.Max(20, width - x), new FlowOptions { Wrap = true });
            _flows.Add((flow, new Point(x, y)));
            y += flow.Height;
        }
        Height = y;
    }

    public double Height { get; }
    public IReadOnlyList<(TextFlow Flow, Point Origin)> Flows => _flows;
    public IReadOnlyList<(Rect Bounds, HtmlNode Details)> Summaries => _summaries;

    public void Dispose()
    {
        foreach (var (flow, _) in _flows) flow.Dispose();
    }

    public void Draw(DrawingContext dc)
    {
        foreach (var shape in _shapes) shape(dc);
        foreach (var (flow, origin) in _flows)
        {
            flow.DrawBackdrops(dc, origin);
            flow.Draw(dc, origin);
        }
    }

    // ---- Blocks ------------------------------------------------------------------------------------------------

    /// <summary>Lays out the children of an element and returns the y below them.</summary>
    private double Blocks(HtmlNode parent, double x, double y, double width, Look look, ref double used, HtmlNode? without = null)
    {
        var inline = new List<HtmlNode>();
        double margin = 0, top = y;
        foreach (var child in parent.Children)
        {
            if (child == without) continue;
            if (!child.IsBlock && !child.Descendants().Any(static d => d.IsBlock))
            {
                inline.Add(child);
                continue;
            }
            y = Paragraph(inline, x, y, width, look, ref used);
            double space = MarginOf(child);
            if (y > top) y += Math.Max(margin, space);
            double before = y;
            y = Block(child, x, y, width, look, ref used);
            margin = y > before ? space : margin;
        }
        return Paragraph(inline, x, y > top && inline.Count > 0 ? y + margin : y, width, look, ref used);
    }

    private double MarginOf(HtmlNode node) => node.Name switch
    {
        "p" or "ul" or "ol" or "table" or "blockquote" or "pre" or "dl" or "figure" => 8 * _palette.Unit,
        "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "hr" => 16 * _palette.Unit,
        _ => 0,
    };

    private static ColumnAlignment AlignmentOf(HtmlNode node, ColumnAlignment inherited) => (node["align"] ?? node.Style("text-align")) switch
    {
        "center" => ColumnAlignment.Center, "right" => ColumnAlignment.Right, "left" => ColumnAlignment.Left, _ => inherited,
    };

    private double Block(HtmlNode node, double x, double y, double width, Look look, ref double used)
    {
        look = Apply(node, look) with { Alignment = node.Name == "center" ? ColumnAlignment.Center : AlignmentOf(node, look.Alignment) };
        double unit = _palette.Unit;
        switch (node.Name)
        {
            case ['h', >= '1' and <= '6']:
                return Blocks(node, x, y, width, look with { Role = new TextRole(TextRoleKind.Heading, node.Name[1] - '0') }, ref used);
            case "hr":
                _shapes.Add(dc => dc.DrawRectangle(_palette.Brush("editorColor10"), null, new Rect(x, y, width, Math.Max(1, 2 * unit))));
                return y + 2 * unit;
            case "blockquote":
            {
                double end = Blocks(node, x + 30 * unit, y, Math.Max(20, width - 30 * unit), look with { Role = new TextRole(TextRoleKind.Quote) }, ref used);
                _shapes.Add(dc => dc.DrawRectangle(_palette.Brush("blockquoteBorderColor"), null, new Rect(x + 14 * unit, y, 2.5 * unit, end - y)));
                return end;
            }
            case "ul" or "ol" or "dl":
                return List(node, x, y, width, look, ref used);
            case "dd":
                return Blocks(node, x + 30 * unit, y, Math.Max(20, width - 30 * unit), look, ref used);
            case "pre":
            {
                double padding = _palette.CodeSize;
                double end = Blocks(node, x + padding, y + padding, Math.Max(20, width - 2 * padding), look with { Role = new TextRole(TextRoleKind.Code), KeepsBlanks = true, Alignment = ColumnAlignment.None }, ref used) + padding;
                _shapes.Insert(0, dc => dc.DrawRoundedRectangle(_palette.Brush("codeBlockBgColor"), null, new Rect(x, y, width, end - y), 3, 3));
                used = Math.Max(used, width);
                return end;
            }
            case "table":
                return Table(node, x, y, width, look, ref used);
            case "details":
                return Details(node, x, y, width, look, ref used);
            default:
                return Blocks(node, x, y, width, look, ref used);
        }
    }

    private double List(HtmlNode node, double x, double y, double width, Look look, ref double used)
    {
        double indent = 30 * _palette.Unit;
        int number = int.TryParse(node["start"], out int start) ? start : 1;
        look = look with { Alignment = ColumnAlignment.None };
        foreach (var child in node.Children)
        {
            if (child.IsText) continue;
            if (child.Name != "li")
            {
                y = Block(child, x, y, width, look, ref used);
                continue;
            }
            if (int.TryParse(child["value"], out int value)) number = value;
            string marker = node.Name == "ol" ? $"{number++}." : "•";
            int first = _flows.Count;
            double before = y;
            y = Blocks(child, x + indent, y, Math.Max(20, width - indent), Apply(child, look), ref used);
            if (_flows.Count == first) y = before + _palette.TypographyOf.LineHeight;
            var flow = new TextFlow(_palette, Projection.Plain(marker), look.Role, indent, new FlowOptions { Wrap = false });
            _flows.Add((flow, new Point(x + indent - flow.WidestLine - 8 * _palette.Unit, before)));
        }
        return y;
    }

    private double Details(HtmlNode node, double x, double y, double width, Look look, ref double used)
    {
        bool isOpen = _isOpen(node);
        double arrow = _palette.FontSize, top = y;
        var summary = node.Children.Find(static c => c.Name == "summary");
        double line = _palette.TypographyOf.LineHeight;
        double end = summary is null
            ? Paragraph([HtmlNode.Parse("Details").Children[0]], x + arrow, y, width - arrow, look, ref used)
            : Blocks(summary, x + arrow, y, Math.Max(20, width - arrow), Apply(summary, look), ref used);
        end = Math.Max(end, y + line);
        _summaries.Add((new Rect(x, y, width, end - y), node));
        _shapes.Add(dc =>
        {
            double size = arrow * 0.3, cx = x + arrow * 0.35, cy = top + line / 2;
            var triangle = new StreamGeometry();
            using (var g = triangle.Open())
            {
                if (isOpen)
                {
                    g.BeginFigure(new Point(cx - size, cy - size * 0.6), true, true);
                    g.LineTo(new Point(cx + size, cy - size * 0.6), false, false);
                    g.LineTo(new Point(cx, cy + size * 0.8), false, false);
                }
                else
                {
                    g.BeginFigure(new Point(cx - size * 0.6, cy - size), true, true);
                    g.LineTo(new Point(cx + size * 0.8, cy), false, false);
                    g.LineTo(new Point(cx - size * 0.6, cy + size), false, false);
                }
            }
            dc.DrawGeometry(_palette.Brush("editorColor"), null, triangle);
        });
        if (!isOpen) return end;
        return Blocks(node, x, end, width, look, ref used, summary);
    }

    private double Table(HtmlNode node, double x, double y, double width, Look look, ref double used)
    {
        var rows = node.Descendants().Where(d => d.Name == "tr" && d.Ancestor("table") == node).Select(static r => r.Children.Where(static c => c.Name is "td" or "th").ToList()).Where(static r => r.Count > 0).ToList();
        if (rows.Count == 0) return Blocks(node, x, y, width, look, ref used);
        double paddingX = 13 * _palette.Unit, paddingY = 6 * _palette.Unit;

        // Places of the cells in the grid, with what spans over them from above.
        var cells = new List<(HtmlNode Node, int Row, int Column, int RowSpan, int ColumnSpan)>();
        var taken = new HashSet<(int, int)>();
        int columns = 0;
        for (int r = 0; r < rows.Count; r++)
        {
            int c = 0;
            foreach (var cell in rows[r])
            {
                while (taken.Contains((r, c))) c++;
                int across = Math.Clamp(int.TryParse(cell["colspan"], out int n) ? n : 1, 1, 100), down = Math.Clamp(int.TryParse(cell["rowspan"], out n) ? n : 1, 1, rows.Count - r);
                for (int i = 0; i < down; i++) for (int k = 0; k < across; k++) taken.Add((r + i, c + k));
                cells.Add((cell, r, c, down, across));
                c += across;
                columns = Math.Max(columns, c);
            }
        }

        // Natural and smallest widths, from a trial layout without and with next to no room.
        var most = new double[columns];
        var least = new double[columns];
        foreach (var (cell, _, column, _, across) in cells)
        {
            if (across > 1) continue;
            most[column] = Math.Max(most[column], Trial(cell, 4000, look) + 2 * paddingX + 1);
            least[column] = Math.Max(least[column], Math.Min(most[column], Trial(cell, 30, look) + 2 * paddingX + 1));
        }
        for (int c = 0; c < columns; c++) (most[c], least[c]) = (Math.Max(most[c], 2 * paddingX), Math.Max(least[c], 2 * paddingX));
        double wanted = most.Sum(), needed = least.Sum(), available = width - 1;
        var widths = new double[columns];
        for (int c = 0; c < columns; c++)
            widths[c] = wanted <= available ? most[c] : needed >= available ? least[c] * available / needed : least[c] + (most[c] - least[c]) * (available - needed) / (wanted - needed);
        if ((node["width"] ?? node.Style("width")) == "100%" && wanted < available) for (int c = 0; c < columns; c++) widths[c] *= available / wanted;
        double total = widths.Sum(), left = (node["align"] ?? (look.Alignment == ColumnAlignment.Center ? "center" : null)) switch { "center" => x + (width - total) / 2, "right" => x + width - total, _ => x };

        var tops = new double[rows.Count + 1];
        tops[0] = y;
        for (int r = 0; r < rows.Count; r++)
        {
            double bottom = tops[r];
            foreach (var (cell, row, column, down, across) in cells)
            {
                if (row + down - 1 != r) continue;
                double cellWidth = widths.Skip(column).Take(across).Sum(), cellLeft = left + widths.Take(column).Sum(), ignored = 0;
                var cellLook = look with { Alignment = cell.Name == "th" ? ColumnAlignment.Center : ColumnAlignment.None, Style = cell.Name == "th" ? look.Style | InlineStyle.Bold : look.Style };
                bottom = Math.Max(bottom, Block(cell, cellLeft + paddingX, tops[row] + paddingY, Math.Max(10, cellWidth - 2 * paddingX), cellLook, ref ignored) + paddingY);
            }
            tops[r + 1] = Math.Max(bottom, tops[r] + 2 * paddingY);
        }
        bool hasBorder = node["border"] != "0" && node.Style("border") is not ("none" or "0");
        if (hasBorder)
        {
            var frames = cells.ConvertAll(c => new Rect(left + widths.Take(c.Column).Sum(), tops[c.Row], widths.Skip(c.Column).Take(c.ColumnSpan).Sum(), tops[c.Row + c.RowSpan] - tops[c.Row]));
            _shapes.Add(dc =>
            {
                var pen = _palette.Pen("tableBorderColor", 1);
                foreach (var frame in frames) dc.DrawRectangle(null, pen, new Rect(Math.Round(frame.X) + 0.5, Math.Round(frame.Y) + 0.5, frame.Width, frame.Height));
            });
        }
        used = Math.Max(used, left - x + total);
        return tops[^1] + 1;
    }

    private double Trial(HtmlNode cell, double width, Look look)
    {
        int flows = _flows.Count, shapes = _shapes.Count, summaries = _summaries.Count;
        double used = 0;
        Blocks(cell, 0, 0, width, cell.Name == "th" ? look with { Style = look.Style | InlineStyle.Bold, Alignment = ColumnAlignment.None } : look with { Alignment = ColumnAlignment.None }, ref used);
        for (int i = flows; i < _flows.Count; i++) _flows[i].Flow.Dispose();
        _flows.RemoveRange(flows, _flows.Count - flows);
        if (_shapes.Count > shapes) _shapes.RemoveRange(shapes, _shapes.Count - shapes);
        if (_summaries.Count > summaries) _summaries.RemoveRange(summaries, _summaries.Count - summaries);
        return used;
    }

    // ---- Inline ------------------------------------------------------------------------------------------------

    private static Look Apply(HtmlNode node, Look look)
    {
        var style = look.Style | node.Name switch
        {
            "b" or "strong" or "th" => InlineStyle.Bold, "i" or "em" or "cite" or "var" or "dfn" or "address" => InlineStyle.Italic, "code" or "tt" or "samp" when look.Role.Kind != TextRoleKind.Code => InlineStyle.Code,
            "kbd" => InlineStyle.Keyboard, "del" or "s" or "strike" => InlineStyle.Strike, "u" or "ins" => InlineStyle.Underline, "mark" => InlineStyle.Highlight, "sub" => InlineStyle.Subscript, "sup" => InlineStyle.Superscript,
            "small" => InlineStyle.Small, _ => InlineStyle.None,
        };
        if (node.Style("font-weight") is "bold" or "600" or "700" or "800") style |= InlineStyle.Bold;
        if (node.Style("font-style") == "italic") style |= InlineStyle.Italic;
        if (node.Style("text-decoration") is { } decoration) style |= decoration.Contains("underline", StringComparison.Ordinal) ? InlineStyle.Underline : decoration.Contains("line-through", StringComparison.Ordinal) ? InlineStyle.Strike : InlineStyle.None;
        var link = look.Link;
        if (node.Name == "a" && node["href"] is { Length: > 0 } href && HtmlSanitizer.IsSafeUrl(href))
        {
            link = new InlineNode(InlineKind.Link, 0, 0) { Url = href, Title = node["title"] };
            style |= InlineStyle.Link;
        }
        return look with { Style = style, Color = node.Tag.Attributes is null ? look.Color : InlineColor.Of(node.Tag).PackOver(look.Color), Link = link };
    }

    private double Paragraph(List<HtmlNode> nodes, double x, double y, double width, Look look, ref double used)
    {
        if (nodes.Count == 0) return y;
        var text = new System.Text.StringBuilder();
        var runs = new List<ProjectionRun>();
        foreach (var node in nodes) Add(node, look);
        nodes.Clear();
        // Blanks at the end of a paragraph would shift centred lines.
        while (!look.KeepsBlanks && text.Length > 0 && text[^1] is ' ' or '\n' && runs.Count > 0 && runs[^1].Object == InlineObject.None)
        {
            text.Length--;
            var last = runs[^1];
            runs.RemoveAt(runs.Count - 1);
            if (last.DisplayLength > 1) runs.Add(last with { DisplayLength = last.DisplayLength - 1, Length = last.Length - 1 });
        }
        if (text.Length == 0) return y;
        var flow = new TextFlow(_palette, Projection.Styled(text.ToString(), [.. runs]), look.Role, width, new FlowOptions { Wrap = true, Alignment = look.Alignment, Objects = _objects });
        _flows.Add((flow, new Point(x, y)));
        used = Math.Max(used, flow.WidestLine + x);
        return y + flow.Height;

        void Add(HtmlNode node, Look current)
        {
            if (node.IsText)
            {
                string value = node.Text;
                if (current.KeepsBlanks)
                {
                    value = value.Replace("\r", "", StringComparison.Ordinal);
                    if (text.Length == 0 && value.StartsWith('\n')) value = value[1..];
                }
                else
                {
                    value = System.Text.RegularExpressions.Regex.Replace(value, @"[ \t\r\n]+", " ");
                    if (text.Length == 0 || text[^1] is ' ' or '\n') value = value.TrimStart(' ');
                }
                Append(value, current);
                return;
            }
            switch (node.Name)
            {
                case "br":
                    Append("\n", current);
                    return;
                case "img" or "video" or "audio":
                    string? source = node["src"] ?? node.Children.Find(static c => c.Name == "source")?["src"];
                    if (node.Name != "img") Append(source ?? "", current with { Style = current.Style | InlineStyle.Link, Link = source is null ? null : new InlineNode(InlineKind.Link, 0, 0) { Url = source } });
                    else if (source is not null)
                    {
                        // The link around a picture is remembered in the picture, a run has only one node.
                        var image = new InlineNode(InlineKind.Html, 0, 0) { Url = current.Link?.Url, Literal = ImageAttributes.ToTag(source, node) };
                        runs.Add(new ProjectionRun(text.Length, 1, text.Length, 1, current.Style & ~InlineStyle.Link, image, InlineObject.Image));
                        text.Append('\uFFFC');
                    }
                    return;
                case "input" when node["type"] == "checkbox":
                    Append(node["checked"] is null ? "☐ " : "☑ ", current);
                    return;
                case "rp": return;
            }
            var look = Apply(node, current);
            if (node.Name == "q") Append("“", look);
            foreach (var child in node.Children) Add(child, look);
            if (node.Name == "q") Append("”", look);
        }

        void Append(string value, Look current)
        {
            if (value.Length == 0) return;
            runs.Add(new ProjectionRun(text.Length, value.Length, text.Length, value.Length, current.Style, current.Link, InlineObject.None, current.Color));
            text.Append(value);
        }
    }
}
