using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Editing;

public sealed partial class EditorSession
{
    /// <summary>Colors the selected text or its background. Null takes the color away.</summary>
    public void SetColor(bool isBackground, string? value)
    {
        if (IsReadOnly || _sourceMode || _selection.IsEmpty) return;
        var edits = new List<(int Start, int End, string Text)>();
        var pieces = SelectedPieces().FindAll(static p => p.From < p.To);
        if (pieces.Count == 0) return;
        foreach (var piece in pieces)
        {
            var local = new List<(int Start, int End, string Text)>();
            int from = piece.From, to = piece.To;
            KeepTokensWhole(piece.Formats, ref from, ref to);
            bool isSet = value is null;
            foreach (var range in piece.Formats)
            {
                if (range.Format != InlineFormat.Color || range.End <= from || range.Start >= to) continue;
                var old = InlineColor.OfPlainSpan(HtmlTag.Parse(range.Node.Literal)!.Value)!.Value;
                var without = isBackground ? old with { Background = null } : old with { Text = null };
                if (range.Start >= from && range.End <= to || range.ContentStart == from && range.ContentEnd == to)
                {
                    var changed = without;
                    if (!isSet && range.ContentStart <= piece.From && range.ContentEnd >= piece.To)
                    {
                        changed = isBackground ? old with { Background = value } : old with { Text = value };
                        isSet = true;
                    }
                    if (changed == old) continue;
                    local.Add((range.Start, range.ContentStart, changed.ToTag()));
                    if (changed.IsEmpty) local.Add((range.ContentEnd, range.End, ""));
                }
                else if (value is null && without != old && range.ContentStart <= from && range.ContentEnd >= to)
                {
                    // Only a part of the colored text loses its color: the span is closed around it.
                    string open = without.ToTag(), close = open.Length > 0 ? "</span>" : "";
                    if (range.ContentStart == from) local.Add((range.Start, range.ContentStart, open));
                    else local.Add((from, from, "</span>" + open));
                    if (range.ContentEnd == to)
                    {
                        if (close.Length == 0) local.Add((range.ContentEnd, range.End, ""));
                    }
                    else local.Add((to, to, close + old.ToTag()));
                }
            }
            if (!isSet)
            {
                local.Insert(0, (from, from, new InlineColor(isBackground ? null : value, isBackground ? value : null).ToTag()));
                local.Add((to, to, "</span>"));
            }
            // A stable sort: what is inserted at the same place keeps its order.
            foreach (var (start, end, text) in local.OrderBy(static e => e.Start).ThenBy(static e => e.End)) edits.Add((piece.Origin + piece.Text.ToSource(start), piece.Origin + piece.Text.ToSource(end), text));
        }
        int first = pieces[0].Origin + pieces[0].Text.ToSource(pieces[0].From), last = pieces[^1].Origin + pieces[^1].Text.ToSource(pieces[^1].To);
        Commit(edits, _selection.Anchor <= _selection.Active ? new Core.Text.Selection(first, last) : new Core.Text.Selection(last, first));
    }

    /// <summary>Moves the ends of a range out of markers, so that new markers never cross those of a token that is only partly selected.</summary>
    private static void KeepTokensWhole(List<FormatRange> formats, ref int from, ref int to)
    {
        foreach (var range in formats)
        {
            if (range.Format is InlineFormat.Code or InlineFormat.Math or InlineFormat.Image && range.Start < to && range.End > from)
            {
                // Markers inside of these would be a part of what they show.
                (from, to) = (Math.Min(from, range.Start), Math.Max(to, range.End));
                continue;
            }
            if (from > range.Start && from < range.ContentStart) from = range.Start;
            if (from > range.ContentEnd && from < range.End) from = range.ContentEnd;
            if (to > range.Start && to < range.ContentStart) to = range.ContentStart;
            if (to > range.ContentEnd && to < range.End) to = range.End;
            if (range.Start < from && range.End > from && range.End < to) from = range.Start;
            if (range.Start > from && range.Start < to && range.End > to) to = range.End;
        }
    }
}
