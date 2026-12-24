using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Editing;

[Flags]
public enum InlineFormat
{
    None = 0, Strong = 1, Emphasis = 2, Underline = 4, Superscript = 8, Subscript = 16, Highlight = 32,
    Code = 64, Math = 128, Strike = 256, Link = 512, Image = 1024,
}

public sealed partial class EditorSession
{
    private readonly record struct FormatRange(InlineFormat Format, int Start, int ContentStart, int ContentEnd, int End, InlineNode Node);

    private static (string Open, string Close) MarkersOf(InlineFormat format) => format switch
    {
        InlineFormat.Strong => ("**", "**"),
        InlineFormat.Emphasis => ("*", "*"),
        InlineFormat.Underline => ("<u>", "</u>"),
        InlineFormat.Superscript => ("<sup>", "</sup>"),
        InlineFormat.Subscript => ("<sub>", "</sub>"),
        InlineFormat.Highlight => ("<mark>", "</mark>"),
        InlineFormat.Code => ("`", "`"),
        InlineFormat.Math => ("$", "$"),
        InlineFormat.Strike => ("~~", "~~"),
        _ => ("", ""),
    };

    private static InlineFormat FormatOf(InlineKind kind) => kind switch
    {
        InlineKind.Strong => InlineFormat.Strong,
        InlineKind.Emphasis => InlineFormat.Emphasis,
        InlineKind.Superscript => InlineFormat.Superscript,
        InlineKind.Subscript => InlineFormat.Subscript,
        InlineKind.Highlight => InlineFormat.Highlight,
        InlineKind.Code => InlineFormat.Code,
        InlineKind.Math or InlineKind.DisplayMath => InlineFormat.Math,
        InlineKind.Strike => InlineFormat.Strike,
        InlineKind.Link => InlineFormat.Link,
        InlineKind.Image => InlineFormat.Image,
        _ => InlineFormat.None,
    };

    private static InlineFormat FormatOf(string tag) => tag switch
    {
        "u" or "ins" => InlineFormat.Underline,
        "sup" => InlineFormat.Superscript,
        "sub" => InlineFormat.Subscript,
        "mark" => InlineFormat.Highlight,
        "b" or "strong" => InlineFormat.Strong,
        "i" or "em" => InlineFormat.Emphasis,
        "s" or "del" => InlineFormat.Strike,
        _ => InlineFormat.None,
    };

    private static void CollectFormats(IReadOnlyList<InlineNode> nodes, List<FormatRange> into)
    {
        List<(string Name, InlineNode Node)>? open = null;
        foreach (var node in nodes)
        {
            var format = FormatOf(node.Kind);
            if (format != InlineFormat.None) into.Add(new FormatRange(format, node.Start, node.ContentStart, node.ContentEnd, node.End, node));
            if (node.Children.Length > 0) CollectFormats(node.Children, into);
            if (node.Kind != InlineKind.Html || HtmlTag.Parse(node.Literal) is not { } tag || FormatOf(tag.Name) == InlineFormat.None) continue;
            if (!tag.IsClosing)
            {
                (open ??= []).Add((tag.Name, node));
                continue;
            }
            int match = open?.FindLastIndex(o => o.Name == tag.Name) ?? -1;
            if (match < 0) continue;
            var start = open![match].Node;
            into.Add(new FormatRange(FormatOf(tag.Name), start.Start, start.End, node.Start, node.End, start));
            open.RemoveRange(match, open.Count - match);
        }
    }

    private List<FormatRange> FormatsIn(UnitRef unit, string text)
    {
        var result = new List<FormatRange>();
        if (unit.Unit.Kind is not (UnitKind.Text or UnitKind.TableRow)) return result;
        var leaf = unit.Unit.Leaf;
        int start = 0, end = text.Length;
        if (leaf is { Kind: BlockKind.Heading, IsSetext: false })
        {
            start = Math.Min(text.Length, leaf.Lines[0].Start - leaf.Marker.Start);
            end = Math.Clamp(leaf.Lines[0].End - leaf.Marker.Start, start, text.Length);
        }
        CollectFormats(InlineParser.ParseRange(text, start, end, Markdown.Options, Markdown.Links), result);
        return result;
    }

    /// <summary>Formats that cover the whole selection.</summary>
    public InlineFormat ActiveFormats
    {
        get
        {
            if (_sourceMode) return InlineFormat.None;
            var unit = Locate(Caret);
            if (unit.Unit.Kind is not (UnitKind.Text or UnitKind.TableRow)) return InlineFormat.None;
            var (text, origin, _) = CaretText(unit, Caret);
            int from = text.FromSource(_selection.Start - origin), to = text.FromSource(_selection.End - origin);
            var active = InlineFormat.None;
            foreach (var range in FormatsIn(unit, text.Text)) if (range.Start <= from && range.End >= to) active |= range.Format;
            return active;
        }
    }

    /// <summary>The innermost link, picture or formula at an offset.</summary>
    public (InlineNode Node, int Start, int End)? TokenAt(int offset, InlineFormat formats)
    {
        var unit = Locate(offset);
        if (unit.Unit.Kind is not (UnitKind.Text or UnitKind.TableRow)) return null;
        var (text, origin, _) = CaretText(unit, offset);
        int index = text.FromSource(offset - origin);
        FormatRange? found = null;
        foreach (var range in FormatsIn(unit, text.Text))
            if ((range.Format & formats) != 0 && range.Start <= index && range.End >= index && (found is null || range.Start >= found.Value.Start)) found = range;
        return found is { } token ? (token.Node, origin + text.ToSource(token.Start), origin + text.ToSource(token.End)) : null;
    }

    public void ToggleFormat(InlineFormat format)
    {
        if (IsReadOnly) return;
        var (open, close) = MarkersOf(format);
        if (_sourceMode || Locate(Caret).Unit.Kind is UnitKind.Code or UnitKind.Rule or UnitKind.Fence)
        {
            if (_sourceMode) WrapPlain(open, close);
            return;
        }
        if (_selection.IsEmpty)
        {
            ToggleAtCaret(format, open, close);
            return;
        }
        var pieces = SelectedPieces();
        // Removing wins only when every piece already has the format.
        bool remove = pieces.TrueForAll(p => p.From >= p.To || p.Formats.Exists(r => r.Format == format && Covers(r, p.From, p.To)));
        var edits = new List<(int Start, int End, string Text)>();
        foreach (var piece in pieces)
        {
            int from = piece.From, to = piece.To;
            if (from >= to) continue;
            var local = new List<(int Start, int End, string Text)>();
            if (!remove)
            {
                // Markers must not cross those of a token that is only partly selected.
                foreach (var range in piece.Formats)
                {
                    if (from > range.Start && from < range.ContentStart) from = range.Start;
                    if (from > range.ContentEnd && from < range.End) from = range.ContentEnd;
                    if (to > range.Start && to < range.ContentStart) to = range.ContentStart;
                    if (to > range.ContentEnd && to < range.End) to = range.End;
                    if (range.Start < from && range.End > from && range.End < to) from = range.Start;
                    if (range.Start > from && range.Start < to && range.End > to) to = range.End;
                }
                local.Add((from, from, open));
                local.Add((to, to, close));
            }
            foreach (var range in piece.Formats)
            {
                if (range.Format != format || range.End <= from || range.Start >= to) continue;
                if (remove && !Covers(range, piece.From, piece.To)) continue;
                local.Add((range.Start, range.ContentStart, string.Empty));
                local.Add((range.ContentEnd, range.End, string.Empty));
            }
            local.Sort(static (x, y) => x.Start != y.Start ? x.Start.CompareTo(y.Start) : x.End.CompareTo(y.End));
            foreach (var (start, end, text) in local) edits.Add((piece.Origin + piece.Text.ToSource(start), piece.Origin + piece.Text.ToSource(end), text));
        }
        // Spaces around the selection stay outside of the markers, and outside of the new selection.
        var used = pieces.FindAll(static p => p.From < p.To);
        if (used.Count == 0) return;
        int first = used[0].Origin + used[0].Text.ToSource(used[0].From), last = used[^1].Origin + used[^1].Text.ToSource(used[^1].To);
        Commit(edits, _selection.Anchor <= _selection.Active ? new Core.Text.Selection(first, last) : new Core.Text.Selection(last, first));
    }

    private static bool Covers(FormatRange range, int from, int to) =>
        range.Start <= from && range.End >= to && (range.ContentStart <= from || range.ContentStart <= to) && range.ContentEnd >= from;

    private void Commit(List<(int Start, int End, string Text)> edits, Core.Text.Selection selection)
    {
        // HTML tags can overlap in ways that Markdown tokens cannot. The first of two overlapping edits wins.
        for (int i = 1; i < edits.Count;)
        {
            if (edits[i].Start < edits[i - 1].End) edits.RemoveAt(i);
            else i++;
        }
        if (edits.Count == 0) return;
        Edit(Core.Text.EditKind.Other, () =>
        {
            int start = MapThrough(edits, selection.Start, after: true), end = MapThrough(edits, selection.End, after: false);
            ApplyJoined(edits);
            return selection.Anchor <= selection.Active ? new Core.Text.Selection(start, end) : new Core.Text.Selection(end, start);
        });
    }

    private void ToggleAtCaret(InlineFormat format, string open, string close)
    {
        var unit = Locate(Caret);
        var (text, origin, _) = CaretText(unit, Caret);
        int index = text.FromSource(Caret - origin);
        foreach (var range in FormatsIn(unit, text.Text))
        {
            if (range.Format != format || range.Start > index || range.End < index) continue;
            var edits = new List<(int, int, string)>
            {
                (origin + text.ToSource(range.Start), origin + text.ToSource(range.ContentStart), string.Empty),
                (origin + text.ToSource(range.ContentEnd), origin + text.ToSource(range.End), string.Empty),
            };
            Commit(edits, _selection);
            return;
        }
        Edit(() =>
        {
            int caret = InsertInline(open + close);
            for (int i = close.Length; i > 0; i--) _closers.Add(caret - i);
            return caret - close.Length;
        });
    }

    private void WrapPlain(string open, string close)
    {
        var (from, to) = (_selection.Start, _selection.End);
        Edit(Core.Text.EditKind.Other, () =>
        {
            Document.Insert(to, close);
            Document.Insert(from, open);
            return new Core.Text.Selection(from + open.Length, to + open.Length);
        });
    }

    private sealed record Piece(UnitText Text, int Origin, int From, int To, List<FormatRange> Formats);

    /// <summary>The selected part of every paragraph and table cell, without surrounding spaces.</summary>
    private List<Piece> SelectedPieces()
    {
        var pieces = new List<Piece>();
        UnitRef? next = Locate(_selection.Start);
        while (next is { } unit && unit.Start <= _selection.End)
        {
            if (unit.Unit.Kind == UnitKind.Text) AddPiece(unit, unit.TextIn(Text));
            else if (unit.Unit.Kind == UnitKind.TableRow)
                foreach (var cell in unit.Unit.Row.Cells)
                    if (unit.Origin + cell.End >= _selection.Start && unit.Origin + cell.Start <= _selection.End) AddPiece(unit, new UnitText(Text, unit.Origin, [cell]));
            next = NextUnit(unit);
        }
        return pieces;

        void AddPiece(UnitRef unit, UnitText text)
        {
            string s = text.Text;
            int from = _selection.Start <= unit.Origin + text.ToSource(0) ? 0 : text.FromSource(_selection.Start - unit.Origin);
            int to = _selection.End >= unit.Origin + text.ToSource(s.Length) ? s.Length : text.FromSource(_selection.End - unit.Origin);
            var leaf = unit.Unit.Leaf;
            if (leaf is { Kind: BlockKind.Heading, IsSetext: false } && unit.Unit.Kind == UnitKind.Text)
            {
                from = Math.Max(from, leaf.Lines[0].Start - leaf.Marker.Start);
                to = Math.Min(to, leaf.Lines[0].End - leaf.Marker.Start);
            }
            while (from < to && char.IsWhiteSpace(s[from])) from++;
            while (to > from && char.IsWhiteSpace(s[to - 1])) to--;
            pieces.Add(new Piece(text, unit.Origin, from, to, FormatsIn(unit, s)));
        }
    }

    /// <summary>Removes every inline format the selection or the caret touches.</summary>
    public void ClearFormats()
    {
        if (_sourceMode) return;
        var edits = new List<(int Start, int End, string Text)>();
        foreach (var piece in SelectedPieces())
        {
            var local = new List<(int Start, int End)>();
            foreach (var range in piece.Formats)
            {
                if (range.Format == InlineFormat.Image || range.End < piece.From || range.Start > piece.To) continue;
                local.Add((range.Start, range.ContentStart));
                local.Add((range.ContentEnd, range.End));
            }
            local.Sort();
            foreach (var (start, end) in local) edits.Add((piece.Origin + piece.Text.ToSource(start), piece.Origin + piece.Text.ToSource(end), string.Empty));
        }
        Commit(edits, _selection);
    }

    /// <summary>Makes a link of the selection, or removes the one at the caret.</summary>
    public void ToggleLink()
    {
        if (!_sourceMode && TokenAt(Caret, InlineFormat.Link) is { } link && link.Start <= _selection.Start && link.End >= _selection.End)
        {
            RemoveLink(link.Node, link.Start, link.End);
            return;
        }
        var (from, to) = (_selection.Start, _selection.End);
        string text = CopyMarkdown().Replace('\n', ' ');
        bool isUrl = Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto";
        Edit(() =>
        {
            if (from != to) Document.Delete(from, to - from);
            SetCaret(from);
            string link = isUrl ? $"[]({text})" : $"[{text}]()";
            int end = InsertInline(link);
            return isUrl || text.Length == 0 ? end - link.Length + 1 : end - 1;
        });
    }

    private void SetCaret(int offset) => _selection = Core.Text.Selection.At(offset);

    public void RemoveLink(InlineNode node, int start, int end)
    {
        string source = Text.ToString(start, end - start);
        string text = source.Substring(node.ContentStart - node.Start, node.ContentEnd - node.ContentStart);
        ReplaceRange(start, end, text);
    }

    public static string ImageMarkdown(string source, string alt, string title)
    {
        string destination = source.AsSpan().IndexOfAny(" ()<>") >= 0
            ? "<" + source.Replace("<", "%3C", StringComparison.Ordinal).Replace(">", "%3E", StringComparison.Ordinal) + ">" : source;
        string label = alt.Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal);
        return title.Length > 0 ? $"![{label}]({destination} \"{title.Replace("\"", "\\\"", StringComparison.Ordinal)}\")" : $"![{label}]({destination})";
    }

    public void InsertImage(string source, string alt = "", string title = "") => TypeText(ImageMarkdown(source, alt, title), Core.Text.EditKind.Other);
}
