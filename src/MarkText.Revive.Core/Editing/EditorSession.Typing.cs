using System.Text;
using System.Text.RegularExpressions;
using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Editing;

public sealed partial class EditorSession
{
    // ---- Lines and prefixes ------------------------------------------------------------------------------------

    private int LineStartAt(int offset) => Text.LineStart(Text.LineOf(offset));
    private int LineEndAt(int offset) => Text.LineEnd(Text.LineOf(offset));

    private bool IsBlankLine(int line, Block[] containers)
    {
        if (line < 0 || line >= Text.LineCount) return false;
        int start = Text.LineStart(line), end = Text.LineEnd(line);
        if (end - start > 200) return false;
        string text = Text.ToString(start, end - start);
        // A line with a list marker is never blank, so markers are not looked for.
        return string.IsNullOrWhiteSpace(text[PrefixLength(text, start, containers, NoMarkers)..]);
    }

    private const int NoMarkers = int.MinValue / 2;

    /// <summary>What a new line has to start with to stay inside the given containers.</summary>
    public static string ContinuationPrefix(ReadOnlySpan<Block> containers)
    {
        var builder = new StringBuilder();
        foreach (var container in containers)
        {
            switch (container.Kind)
            {
                case BlockKind.BlockQuote when !container.IsFenced: builder.Append("> "); break;
                case BlockKind.ListItem: builder.Append(' ', container.ContentIndent); break;
                case BlockKind.FootnoteDefinition: builder.Append(' ', 4); break;
            }
        }
        return builder.ToString();
    }

    /// <summary>Length of the container prefixes at the start of a line.</summary>
    private static int PrefixLength(string line, int lineStart, ReadOnlySpan<Block> containers, int origin = 0)
    {
        int at = 0;
        foreach (var container in containers)
        {
            switch (container.Kind)
            {
                case BlockKind.BlockQuote when !container.IsFenced:
                {
                    int i = at;
                    while (i < line.Length && i - at < 3 && line[i] == ' ') i++;
                    if (i >= line.Length || line[i] != '>') return at;
                    at = i + 1;
                    if (at < line.Length && line[at] is ' ' or '\t') at++;
                    break;
                }
                case BlockKind.ListItem or BlockKind.FootnoteDefinition:
                {
                    int marker = origin + container.Start - lineStart;
                    if (marker >= at && marker < line.Length)
                    {
                        at = Math.Min(line.Length, origin + container.Marker.End - lineStart);
                        break;
                    }
                    int width = container.Kind == BlockKind.ListItem ? container.ContentIndent : 4;
                    int column = 0;
                    while (at < line.Length && column < width && line[at] is ' ' or '\t')
                    {
                        column += line[at] == '\t' ? 4 - column % 4 : 1;
                        at++;
                    }
                    break;
                }
            }
        }
        return at;
    }

    private static string Multiline(string text, string prefix) =>
        prefix.Length == 0 ? text : text.Replace("\n", "\n" + prefix, StringComparison.Ordinal);

    // ---- Typing ------------------------------------------------------------------------------------------------

    private static readonly Dictionary<char, char> s_brackets = new() { ['('] = ')', ['['] = ']', ['{'] = '}' };

    public void TypeText(string text, EditKind kind = EditKind.Typing)
    {
        if (text.Length == 0 || IsReadOnly) return;
        if (text.Contains('\n'))
        {
            Paste(text);
            return;
        }
        if (!_selection.IsEmpty && text.Length == 1 && TryWrapSelection(text[0])) return;
        SmartSign? smart = null;
        int typedEnd = 0;
        bool followsDash = _smartDash == (Document.Version, Caret);
        Edit(kind, () =>
        {
            if (!_selection.IsEmpty) RemoveSelection();
            int caret = InsertInline(text);
            if (!_sourceMode && kind != EditKind.Composition && TryAutoClose(caret, text) is { } moved) return Selection.At(moved);
            if (kind != EditKind.Typing || text.Length != 1) return Selection.At(caret);
            if (Settings.SmartPunctuation && text[0] is '"' or '\'' && caret < Text.Length && Text[caret] == (text[0] == '"' ? '”' : '’') && _closers.Contains(caret))
            {
                Document.Replace(caret - 1, 2, Text[caret].ToString());
                return Selection.At(caret);
            }
            (smart, typedEnd) = (SmartSignFor(caret, text[0], followsDash), caret);
            return Selection.At(smart is null ? AutoPair(caret, text[0]) : caret);
        });
        if (smart is { } sign) ApplySmartSign(sign, typedEnd, text[0]);
    }

    /// <summary>Inserts text at the caret so that it lands in the block the reader sees there.</summary>
    /// <returns>Offset after the inserted text.</returns>
    private int InsertInline(string text)
    {
        int caret = Caret;
        if (_sourceMode)
        {
            Document.Insert(caret, text, EditKind.Typing);
            return caret + text.Length;
        }
        var unit = Locate(caret);
        string before = string.Empty, after = string.Empty;
        switch (unit.Unit.Kind)
        {
            case UnitKind.Code when unit.Unit.Leaf.Lines.Count == 0:
                before = "\n" + ContinuationPrefix(unit.Unit.Containers);
                break;
            case UnitKind.TableRow:
                text = text.Replace("|", "\\|", StringComparison.Ordinal);
                break;
            case UnitKind.Rule when caret == unit.End && !text.All(static c => c is '-' or '*' or '_' or ' '):
                before = "\n\n" + ContinuationPrefix(unit.Unit.Containers);
                break;
            case UnitKind.Blank:
            {
                if (caret > LineStartAt(caret) && Text[caret - 1] == '>') before = " ";
                // Without a blank line in between, the new text would run into the block below.
                int line = Text.LineOf(caret);
                if (line + 1 < Text.LineCount && !IsBlankLine(line + 1, unit.Unit.Containers) &&
                    PreviousUnit(unit, visibleOnly: false) is not { Unit.Leaf.Kind: BlockKind.HtmlBlock })
                    after = "\n" + ContinuationPrefix(unit.Unit.Containers).TrimEnd();
                break;
            }
            case UnitKind.Text when unit.Start == unit.End && unit.Unit.Leaf.Kind == BlockKind.Paragraph:
                // "-" and "[ ]" only work as markers with a space behind them.
                if (caret > 0 && !char.IsWhiteSpace(Text[caret - 1]) && !char.IsWhiteSpace(text[0])) before = " ";
                break;
        }
        Document.Replace(caret, 0, before + text + after, after.Length + before.Length > 0 ? EditKind.Other : EditKind.Typing);
        return caret + before.Length + text.Length;
    }

    private static readonly Regex s_fenceOpener = new("^(`{3}|~{3})$", RegexOptions.Compiled);

    /// <summary>
    /// A block opener that is not closed yet would swallow the rest of the document, so the closing line is written as
    /// soon as the opener is complete.
    /// </summary>
    private int? TryAutoClose(int caret, string typed)
    {
        if (typed is not ("`" or "~" or "-" or "$" or "e" or "t" or "a")) return null;
        int lineStart = LineStartAt(caret), lineEnd = LineEndAt(caret);
        if (lineEnd != caret || lineEnd - lineStart > 200) return null;
        var unit = Locate(caret);
        string line = Text.ToString(lineStart, lineEnd - lineStart);
        int prefixLength = PrefixLength(line, lineStart, unit.Unit.Containers, unit.Origin);
        string content = line[prefixLength..].TrimStart(' ');
        string prefix = ContinuationPrefix(unit.Unit.Containers);
        string? closing = null;
        if (typed == "$" && unit.Unit is { Kind: UnitKind.Code, IsLastOfLeaf: true, Leaf: { Kind: BlockKind.MathBlock, IsClosed: true } } && content.EndsWith("$$", StringComparison.Ordinal)
            && caret == unit.End)
        {
            // Typing the closing "$$" by hand: it is already there, so leave the block instead.
            Document.Delete(caret - 2, 2);
            return LeaveDownwards(Locate(caret - 2));
        }
        if (s_fenceOpener.IsMatch(content)) closing = $"\n{prefix}\n{prefix}{content}";
        else if (content == "$$" && Markdown.Options.TexMathDollars && lineEnd == unit.LeafStart + 2) closing = $"\n{prefix}\n{prefix}$$";
        else if (content == "<!--") closing = " -->";
        else if (content is "<pre" or "<style" or "<script" or "<textarea" && unit.Unit.Leaf.Kind == BlockKind.HtmlBlock) closing = $"></{content[1..]}>";
        if (closing is null) return null;
        // The opener may complete an existing block, for example when a deleted backtick is typed again.
        if (unit.Unit.Leaf is { Kind: BlockKind.CodeBlock } code && unit.Unit.Kind != UnitKind.Fence) return null;
        if (closing[0] == '\n' && Text.LineOf(caret) + 1 < Text.LineCount && !IsBlankLine(Text.LineOf(caret) + 1, unit.Unit.Containers)) closing += "\n";
        Document.Insert(caret, closing);
        if (content != "$$") return caret;
        // The caret goes straight into the formula. The Enter that used to create the block has nothing left to do.
        caret += 1 + prefix.Length;
        _ignoreEnterAt = (Document.Version, caret);
        return caret;
    }

    private (int Version, int Caret) _ignoreEnterAt = (-1, -1);

    private bool TryWrapSelection(char typed)
    {
        string? open = null, close = null;
        if (Settings.AutoPairBracket && s_brackets.TryGetValue(typed, out char bracket)) (open, close) = (typed.ToString(), bracket.ToString());
        else if (Settings.AutoPairQuote && typed is '"' or '\'') open = close = typed.ToString();
        else if (Settings.AutoPairMarkdown && typed is '*' or '_' or '`' or '~' or '$' && !_sourceMode) open = close = typed.ToString();
        if (open is null || close is null) return false;
        var start = Locate(_selection.Start);
        var end = Locate(_selection.End);
        if (start.Unit != end.Unit) return false;
        if (start.Unit.Kind == UnitKind.TableRow && CellAt(start, _selection.Start) != CellAt(start, _selection.End)) return false;
        if (start.Unit.Kind is UnitKind.Code && typed is '*' or '_' or '`' or '~' or '$' && start.Unit.Leaf.Kind == BlockKind.CodeBlock) return false;
        var (from, to) = (_selection.Start, _selection.End);
        if (typed is '"' or '\'' && Settings.SmartPunctuation && !_sourceMode && start.Unit.Kind is UnitKind.Text or UnitKind.TableRow)
        {
            var (source, origin, _) = CaretText(start, from);
            int index = source.FromSource(from - origin);
            if (!IsLiteral(source.Text, source.Text[..index], index)) (open, close) = typed == '"' ? ("“", "”") : ("‘", "’");
        }
        Edit(EditKind.Other, () =>
        {
            Document.Insert(to, close);
            Document.Insert(from, open);
            return new Selection(from + 1, to + 1);
        });
        return true;
    }

    /// <summary>Offsets of closing characters that were written automatically, so typing them by hand steps over them.</summary>
    private readonly List<int> _closers = [];

    private void MapClosers(TextChange change)
    {
        for (int i = _closers.Count - 1; i >= 0; i--)
        {
            int at = _closers[i];
            if (at >= change.Offset + change.RemovedLength) _closers[i] = at + change.Delta;
            else if (at >= change.Offset) _closers.RemoveAt(i);
        }
        if (_closers.Count > 64) _closers.RemoveRange(0, 32);
    }

    private (int Version, int Caret) _emptyPair = (-1, -1);

    private int InsertCloser(int caret, string close)
    {
        Document.Insert(caret, close);
        for (int i = close.Length - 1; i >= 0; i--) _closers.Add(caret + i);
        _emptyPair = (Document.Version, caret);
        return caret;
    }

    private int AutoPair(int caret, char typed)
    {
        var unit = Locate(caret);
        char next = caret < Text.Length ? Text[caret] : '\0';
        char previous = caret >= 2 ? Text[caret - 2] : '\0';
        bool isCode = unit.Unit.Kind is UnitKind.Code or UnitKind.Source or UnitKind.Fence;
        // Behind a space nothing can be closed, so there "*" opens a token inside another one.
        if (typed == next && _closers.Contains(caret) && !(typed is '*' or '_' or '~' && char.IsWhiteSpace(previous)))
        {
            // "*|*" becomes "**|**", anything else steps over the closing character.
            if (typed is '*' or '_' && previous == typed && _emptyPair == (Document.Version - 1, caret - 1) && (caret < 3 || Text[caret - 3] != typed)) return InsertCloser(caret, typed.ToString());
            Document.Delete(caret, 1, EditKind.Other);
            return caret;
        }
        if (previous == '\\' || !(next is '\0' or '\n' or ' ' or '\t' or '\r' or > '\u2E80' || char.IsPunctuation(next))) return caret;
        if (Settings.AutoPairBracket && s_brackets.TryGetValue(typed, out char bracket)) return InsertCloser(caret, bracket.ToString());
        if (Settings.AutoPairQuote && typed is '"' or '\'' && !(char.IsLetterOrDigit(previous) && previous < '\u2E80')) return InsertCloser(caret, typed.ToString());
        if (!Settings.AutoPairMarkdown || isCode || typed is not ('*' or '_' or '`' or '$' or '~')) return caret;
        // "* " at the start of a line begins a list, "```" a code block and "5 * 3" is a product. None of them wants a pair.
        if (unit.Unit.Kind != UnitKind.TableRow && typed != '$' && caret - 1 <= unit.Start) return caret;
        if (typed == '~') return previous == '~' && caret - 2 > unit.Start && Text[caret - 3] != '~' ? InsertCloser(caret, "~~") : caret;
        if (previous == typed || char.IsLetterOrDigit(previous) && previous < '\u2E80' && typed is '_' or '$') return caret;
        return InsertCloser(caret, typed.ToString());
    }

    // ---- Selection removal -------------------------------------------------------------------------------------

    private static bool IsRigid(EditorUnit unit) => unit.Kind is UnitKind.Code or UnitKind.TableRow or UnitKind.Fence;

    /// <summary>Deletes the selection and leaves the caret where it started.</summary>
    private void RemoveSelection()
    {
        int from = _selection.Start, to = _selection.End;
        if (from == to) return;
        if (_sourceMode)
        {
            Document.Delete(from, to - from);
            _selection = Selection.At(from);
            return;
        }
        var first = Locate(from);
        var last = Locate(to);
        var edits = new List<(int Start, int End, string Text)>();
        int caret = from;
        bool sameLeaf = first.Unit.Leaf == last.Unit.Leaf;
        if (!sameLeaf && CoversBlocks(first, last, from, to) is var (blockStart, blockEnd))
        {
            // Whole lists and quotes go with their markers.
            edits.Add((blockStart, blockEnd, string.Empty));
            caret = blockStart;
        }
        else if (sameLeaf && first.Unit.Kind == UnitKind.Fence && last.Unit.Kind == UnitKind.Code && from == first.Start && to >= ContentRange(last).End)
        {
            edits.Add((first.LeafStart, first.LeafEnd, string.Empty));
            caret = first.LeafStart;
        }
        else if (sameLeaf && first.Unit.Kind == UnitKind.Fence && last.Unit.Kind == UnitKind.Code)
        {
            if (from < first.End) edits.Add((from, first.End, string.Empty));
            int bodyStart = first.Origin + first.Unit.Leaf.Lines[0].Start;
            if (to > bodyStart) edits.Add((bodyStart, to, string.Empty));
        }
        else if (first.Unit.Kind == UnitKind.TableRow && sameLeaf)
        {
            var (tableStart, tableEnd) = (first.Origin + first.Unit.Leaf.Rows![0].Cells[0].Start, first.Origin + first.Unit.Leaf.Rows[^1].Cells[^1].End);
            if (from <= tableStart && to >= tableEnd && first.Unit.Leaf.Rows.Count > 1) edits.Add((first.LeafStart, first.LeafEnd, string.Empty));
            else ClearCells(first, from, to, edits);
        }
        else if (sameLeaf && first.Unit.Kind == last.Unit.Kind || !IsRigid(first.Unit) && !IsRigid(last.Unit))
        {
            edits.Add((from, to, string.Empty));
        }
        else
        {
            caret = RemoveAcrossBlocks(first, last, from, to, edits);
        }
        Apply(edits);
        _selection = Selection.At(Math.Min(caret, Text.Length));
        _selection = Selection.At(Normalize(_selection.Active));
    }

    /// <summary>Range of the outermost blocks when the selection runs from their first to their last caret position.</summary>
    private (int Start, int End)? CoversBlocks(UnitRef first, UnitRef last, int from, int to)
    {
        if (first.Unit.Containers.Length == 0 && last.Unit.Containers.Length == 0) return null;
        var (start, _) = OutermostBlock(from);
        var (_, end) = OutermostBlock(to);
        return from <= Normalize(start) && to >= Normalize(end) ? (start, end) : null;
    }

    private static void ClearCells(UnitRef table, int from, int to, List<(int, int, string)> edits)
    {
        foreach (var row in table.Unit.Leaf.Rows!)
        {
            foreach (var cell in row.Cells)
            {
                int start = Math.Max(from, table.Origin + cell.Start), end = Math.Min(to, table.Origin + cell.End);
                if (start < end) edits.Add((start, end, string.Empty));
            }
        }
    }

    /// <summary>Code blocks and tables keep their frame when only a part of them is selected.</summary>
    private int RemoveAcrossBlocks(UnitRef first, UnitRef last, int from, int to, List<(int Start, int End, string Text)> edits)
    {
        var (firstStart, firstEnd) = ContentRange(first);
        var (lastStart, lastEnd) = ContentRange(last);
        bool wholeFirst = IsRigid(first.Unit) && from <= firstStart, wholeLast = IsRigid(last.Unit) && to >= lastEnd;
        int middleStart = from, caret = from;
        if (IsRigid(first.Unit))
        {
            if (wholeFirst) middleStart = caret = first.LeafStart;
            else
            {
                if (first.Unit.Kind == UnitKind.TableRow) ClearCells(first, from, firstEnd, edits);
                else if (from < firstEnd) edits.Add((from, firstEnd, string.Empty));
                middleStart = first.LeafEnd;
            }
        }
        int middleEnd = IsRigid(last.Unit) ? wholeLast ? last.LeafEnd : last.LeafStart : to;
        string separator = string.Empty;
        bool leavesTail = middleEnd < Text.Length && middleEnd < LineEndAt(middleEnd) || IsRigid(last.Unit) && !wholeLast;
        bool leavesHead = !wholeFirst && (IsRigid(first.Unit) || from > first.Start);
        if (leavesTail && leavesHead) separator = "\n\n" + ContinuationPrefix(last.Unit.Containers);
        if (middleEnd > middleStart) edits.Add((middleStart, middleEnd, separator));
        if (IsRigid(last.Unit) && !wholeLast)
        {
            if (last.Unit.Kind == UnitKind.TableRow) ClearCells(last, lastStart, to, edits);
            else if (to > lastStart) edits.Add((lastStart, to, string.Empty));
        }
        return caret;
    }

    private static (int Start, int End) ContentRange(UnitRef unit)
    {
        var leaf = unit.Unit.Leaf;
        if (unit.Unit.Kind == UnitKind.TableRow) return (unit.Origin + leaf.Rows![0].Cells[0].Start, unit.Origin + leaf.Rows[^1].Cells[^1].End);
        if (unit.Unit.Kind == UnitKind.Fence && leaf.Lines.Count > 0) return (unit.Start, unit.Origin + leaf.Lines[^1].End);
        if (unit.Unit.Kind == UnitKind.Code && leaf.Lines.Count > 0) return (unit.Origin + leaf.Lines[0].Start, unit.Origin + leaf.Lines[^1].End);
        return (unit.Start, unit.End);
    }

    public void DeleteSelection()
    {
        if (_selection.IsEmpty) return;
        Edit(() =>
        {
            RemoveSelection();
            return Caret;
        });
    }

    // ---- Enter -------------------------------------------------------------------------------------------------

    public void Enter()
    {
        if (_ignoreEnterAt == (Document.Version, Caret) && _selection.IsEmpty)
        {
            _ignoreEnterAt = (-1, -1);
            return;
        }
        Edit(() =>
        {
            RemoveSelection();
            var unit = Locate(Caret);
            return unit.Unit.Kind switch
            {
                UnitKind.Source => EnterSource(),
                UnitKind.Fence => EnterFence(unit),
                UnitKind.Code => EnterCode(unit),
                UnitKind.TableRow => EnterTable(unit),
                UnitKind.Rule => InsertParagraphAfter(unit),
                UnitKind.Blank => EnterBlank(unit),
                _ => unit.Unit.Leaf.Kind == BlockKind.Heading ? EnterHeading(unit) : EnterParagraph(unit),
            };
        });
    }

    private int EnterSource()
    {
        int lineStart = LineStartAt(Caret);
        string line = Text.ToString(lineStart, Math.Min(Caret - lineStart, 400));
        var match = Regex.Match(line, @"^([ \t]*)((?:> ?)*[ \t]*)(?:([-*+])([ \t]+)(\[[ xX]\][ \t]+)?|(\d{1,9})([.)])([ \t]+))?");
        string marker = match.Groups[1].Value + match.Groups[2].Value;
        if (match.Groups[3].Success) marker += match.Groups[3].Value + match.Groups[4].Value + (match.Groups[5].Success ? "[ ] " : "");
        else if (match.Groups[6].Success) marker += (int.Parse(match.Groups[6].ValueSpan) + 1) + match.Groups[7].Value + match.Groups[8].Value;
        if (marker.Length > 0 && match.Length == line.Length && match.Length > match.Groups[1].Length && Caret == LineEndAt(Caret))
        {
            // Enter on an empty item ends the list.
            Document.Replace(lineStart, line.Length, "\n");
            return lineStart + 1;
        }
        string inserted = "\n" + (match.Length <= line.Length && Caret - lineStart >= match.Length ? marker : string.Empty);
        Document.Insert(Caret, inserted);
        return Caret + inserted.Length;
    }

    private int EnterFence(UnitRef unit)
    {
        var lines = unit.Unit.Leaf.Lines;
        if (lines.Count > 0) return unit.Origin + lines[0].Start;
        string inserted = "\n" + ContinuationPrefix(unit.Unit.Containers);
        Document.Insert(unit.End, inserted);
        return unit.End + inserted.Length;
    }

    private int EnterCode(UnitRef unit)
    {
        string prefix = ContinuationPrefix(unit.Unit.Containers);
        int lineStart = LineStartAt(Caret);
        string line = Text.ToString(lineStart, Math.Min(LineEndAt(Caret) - lineStart, 4000));
        int content = Math.Min(PrefixLength(line, lineStart, unit.Unit.Containers, unit.Origin), Math.Min(Caret - lineStart, line.Length));
        int indentEnd = content;
        while (indentEnd < line.Length && indentEnd < Caret - lineStart && line[indentEnd] is ' ' or '\t') indentEnd++;
        string indent = line[content..indentEnd];
        char before = Caret > lineStart ? Text[Caret - 1] : '\0', after = Caret < Text.Length ? Text[Caret] : '\0';
        bool between = s_brackets.TryGetValue(before, out char close) && close == after || before == '>' && after == '<';
        string deeper = new(' ', Settings.TabSize);
        if (!unit.Unit.Leaf.IsFenced && unit.Unit.Leaf.Kind == BlockKind.CodeBlock && content == indentEnd) indent = "    ";
        string first = "\n" + prefix + indent + (between ? deeper : string.Empty);
        Document.Insert(Caret, between ? first + "\n" + prefix + indent : first);
        return Caret + first.Length;
    }

    private int EnterParagraph(UnitRef unit)
    {
        if (Caret == unit.End && unit.Unit.Leaf.Lines.Count == 1 && TryConvertOnEnter(unit) is { } converted) return converted;
        var containers = unit.Unit.Containers;
        string prefix = ContinuationPrefix(containers);
        if (containers is [.., { Kind: BlockKind.ListItem } item])
        {
            bool only = item.Children.Count(static c => c.Kind != BlockKind.Blank) == 1;
            if (unit.Start == unit.End) return only ? LeaveList(unit, item) : SplitItem(unit, item, unit.Start);
            if (only) return SplitItem(unit, item, Caret);
        }
        string separator = "\n" + prefix.TrimEnd() + "\n" + prefix;
        int caret = Caret;
        // A soft break at the split point would leave an empty line in one of the halves.
        int end = SkipBreak(unit, caret);
        Document.Replace(caret, end - caret, separator);
        return caret + separator.Length;
    }

    /// <summary>Spaces and a soft break behind the caret would end up at the start of the new line, where they mean nothing.</summary>
    private int SkipBreak(UnitRef unit, int caret)
    {
        int end = caret;
        while (end < unit.End && Text[end] == ' ') end++;
        if (caret > unit.Start && end < unit.End && Text[end] == '\n') end = unit.Snap(end + 1);
        return end;
    }

    private int SkipSpaces(UnitRef unit, int caret)
    {
        while (caret < unit.End && Text[caret] == ' ') caret++;
        return caret;
    }

    private static readonly Regex s_tableHeader = new(@"^\|.*?(\\*)\|.*?(\\*)\|\s*$", RegexOptions.Compiled);
    private static readonly Regex s_htmlOpener = new(@"^<([a-zA-Z][a-zA-Z\d-]*)(?=\s|>)[^<>]*>$", RegexOptions.Compiled);

    private int? TryConvertOnEnter(UnitRef unit)
    {
        string text = unit.TextIn(Text).Text;
        string prefix = ContinuationPrefix(unit.Unit.Containers);
        if (s_tableHeader.IsMatch(text))
        {
            var cells = TableSyntax.SplitRow(text, 0);
            if (cells.Length < 1) return null;
            var names = cells.Select(c => text.Substring(c.Start, c.Length)).ToArray();
            string header = "| " + string.Join(" | ", names) + " |";
            string rule = "|" + string.Concat(names.Select(static n => " " + new string('-', Math.Max(3, n.Length)) + " |"));
            string row = "|" + string.Concat(names.Select(static n => new string(' ', Math.Max(3, n.Length) + 2) + "|"));
            Document.Replace(unit.Start, unit.End - unit.Start, $"{header}\n{prefix}{rule}\n{prefix}{row}");
            return unit.Start + header.Length + rule.Length + 2 + 2 * prefix.Length + 2;
        }
        return null;
    }

    private string MarkerFor(Block item, int number)
    {
        var list = item.Parent!;
        string indent = new(' ', item.MarkerOffset);
        string task = item.Task != TaskState.None ? "[ ] " : string.Empty;
        if (!list.Ordered) return indent + list.ListDelimiter + new string(' ', Math.Max(1, item.Padding - 1)) + task;
        var marker = new ListMarker(number, list.ListStyle, list.ListDelimiter);
        string text = marker.ToString();
        return indent + text + new string(' ', Math.Max(marker.SpacesBefore(task), item.Padding - text.Length)) + task;
    }

    /// <summary>Numbers of an ordered list count up unless the author gave every item the same number.</summary>
    private bool CountsUp(UnitRef unit, Block list)
    {
        var items = list.Children.Where(static c => c.Kind == BlockKind.ListItem).Take(2).ToArray();
        return items.Length < 2 || items[0].ListStart != items[1].ListStart;
    }

    /// <summary>Starts a new list item with the text after <paramref name="at"/>.</summary>
    private int SplitItem(UnitRef unit, Block item, int at)
    {
        var list = item.Parent!;
        var outer = unit.Unit.Containers.AsSpan(0, unit.Unit.Containers.Length - 2);
        string outerPrefix = ContinuationPrefix(outer);
        int items = 0;
        foreach (var child in list.Children) if (child.Kind == BlockKind.ListItem) items++;
        // A list of one item has no spacing of its own yet, so the preference decides.
        bool loose = items > 1 ? list.Loose : list.Loose || Settings.PreferLooseListItem && !HasNestedList(unit);
        bool countsUp = list.Ordered && CountsUp(unit, list);
        int number = item.ListStart;
        if (countsUp) RenumberAfter(unit, item, number + 2);
        string separator = loose ? "\n" + outerPrefix.TrimEnd() + "\n" : "\n";
        string inserted = separator + outerPrefix + MarkerFor(item, countsUp ? number + 1 : number);
        int end = SkipBreak(unit, at);
        Document.Replace(at, end - at, inserted);
        return at + inserted.Length;
    }

    private static bool HasNestedList(UnitRef unit)
    {
        int lists = 0;
        foreach (var container in unit.Unit.Containers) if (container.Kind == BlockKind.List) lists++;
        return lists > 1 && !unit.Unit.Containers.First(static c => c.Kind == BlockKind.List).Loose;
    }

    /// <summary>Rewrites the numbers of the items behind one item, starting with <paramref name="number"/>.</summary>
    private void RenumberAfter(UnitRef unit, Block item, int number)
    {
        var edits = new List<(int, int, string)>();
        bool behind = false;
        var list = item.Parent!;
        var outer = unit.Unit.Containers.AsSpan(0, Array.IndexOf(unit.Unit.Containers, list));
        foreach (var sibling in list.Children)
        {
            if (sibling.Kind != BlockKind.ListItem) continue;
            if (sibling == item)
            {
                behind = true;
                continue;
            }
            if (!behind) continue;
            int start = unit.Origin + sibling.Marker.Start;
            string written = Text.ToString(start, sibling.Marker.Length), old = written.TrimEnd();
            var marker = new ListMarker(number++, list.ListStyle, list.ListDelimiter);
            string text = marker.ToString();
            int wider = text.Length - old.Length, spaces = written.Length - old.Length;
            // Where a longer number does not fit into the space behind it, everything below has to move along.
            int room = Math.Clamp(spaces - marker.SpacesBefore(""), 0, Math.Max(0, wider));
            int missing = spaces == 0 ? 0 : Math.Max(0, marker.SpacesBefore("") - (spaces - room));
            edits.Add((start, start + old.Length + room, text + new string(' ', missing)));
            wider += missing;
            if (wider <= room || spaces == 0) continue;
            string shift = new(' ', wider - room);
            for (int line = Text.LineOf(start) + 1, last = Text.LineOf(unit.Origin + sibling.End); line <= last; line++)
            {
                int from = Text.LineStart(line);
                string content = Text.ToString(from, Math.Min(Text.LineEnd(line) - from, 1000));
                int at = PrefixLength(content, from, outer, unit.Origin);
                if (at < content.Length && content[at] is ' ' or '\t') edits.Add((from + at, from + at, shift));
            }
        }
        ApplyJoined(edits);
    }

    /// <summary>Applies many small edits as one replacement, which reparses the text only once.</summary>
    private void ApplyJoined(List<(int Start, int End, string Text)> edits)
    {
        if (edits.Count == 0) return;
        int from = edits[0].Start, to = edits[^1].End, at = from;
        var builder = new StringBuilder();
        foreach (var (start, end, text) in edits)
        {
            builder.Append(Text.ToString(at, start - at)).Append(text);
            at = end;
        }
        string replaced = builder.ToString();
        if (replaced != Text.ToString(from, to - from)) Document.Replace(from, to - from, replaced);
    }

    /// <summary>Enter on an empty item turns it into a paragraph behind the list, or into one of the parent item.</summary>
    private int LeaveList(UnitRef unit, Block item)
    {
        var outer = unit.Unit.Containers.AsSpan(0, unit.Unit.Containers.Length - 2);
        string prefix = ContinuationPrefix(outer);
        int line = Text.LineOf(Caret), start = Text.LineStart(line), end = Text.LineEnd(line);
        int first = line;
        while (first > 0 && IsBlankLine(first - 1, unit.Unit.Containers)) first--;
        bool hasPrevious = first > 0 && item.Index > 0;
        int from = hasPrevious ? Text.LineEnd(first - 1) : start;
        string text = hasPrevious ? "\n" + prefix.TrimEnd() + "\n" + prefix : prefix;
        bool hasNext = line + 1 < Text.LineCount && !IsBlankLine(line + 1, outer.ToArray());
        Document.Replace(from, end - from, hasNext ? text + "\n" + prefix.TrimEnd() : text);
        return from + text.Length;
    }

    private int EnterBlank(UnitRef unit)
    {
        var containers = unit.Unit.Containers;
        int line = Text.LineOf(Caret);
        if (Markdown.Options.MultilineQuotes && containers.Length == 3 && Text.ToString(Text.LineStart(line), Text.LineEnd(line) - Text.LineStart(line)).Trim() == ">>>")
        {
            Document.Replace(Text.LineStart(line), Text.LineEnd(line) - Text.LineStart(line), ">>>\n\n>>>");
            return Text.LineStart(line) + 4;
        }
        int first = line, last = line;
        while (first > 0 && IsBlankLine(first - 1, containers)) first--;
        while (last + 1 < Text.LineCount && IsBlankLine(last + 1, containers)) last++;
        if (containers is [.., { Kind: BlockKind.ListItem } item] && first > 0)
        {
            var list = item.Parent!;
            string outerPrefix = ContinuationPrefix(containers.AsSpan(0, containers.Length - 2));
            bool countsUp = list.Ordered && CountsUp(unit, list);
            int number = item.ListStart;
            string marker = outerPrefix + MarkerFor(item, countsUp ? number + 1 : number);
            string text = (list.Loose || Settings.PreferLooseListItem && list.Children.Count == 1 ? "\n" + outerPrefix.TrimEnd() + "\n" : "\n") + marker;
            int from = Text.LineEnd(first - 1);
            Document.Replace(from, Text.LineEnd(line) - from, text);
            return from + text.Length;
        }
        if (containers is [{ IsFenced: true } fenced] && fenced.Kind == BlockKind.BlockQuote)
        {
            if (LineBelongsTo(last + 1, containers) && Text.LineEnd(last) < unit.Origin + fenced.Closing.Start - 1) return Caret;
            Document.Delete(Text.LineStart(first), Text.LineStart(Text.LineOf(unit.Origin + fenced.Closing.Start)) - Text.LineStart(first));
            int behind = Text.LineEnd(first);
            Document.Insert(behind, behind == Text.Length || IsPlainBlank(first + 1) ? "\n\n" : "\n\n\n");
            return behind + 2;
        }
        if (containers.Length > 0)
        {
            // Leaves the innermost container. Content behind the caret continues in a container of its own.
            string outer = ContinuationPrefix(containers.AsSpan(0, containers.Length - 1));
            bool hasPrevious = first > 0 && LineBelongsTo(first - 1, containers), hasNext = last + 1 < Text.LineCount && LineBelongsTo(last + 1, containers);
            int from = hasPrevious ? Text.LineEnd(first - 1) : Text.LineStart(first);
            int to = hasNext ? Text.LineStart(last + 1) : Text.LineEnd(last);
            string before = hasPrevious ? "\n" + outer.TrimEnd() + "\n" + outer : outer;
            Document.Replace(from, to - from, hasNext ? before + "\n" + outer.TrimEnd() + "\n" : before);
            return from + before.Length;
        }
        // Directly below a paragraph the line still belongs to it. The first Enter separates them.
        string inserted = line == first && line > 0 ? "\n" : "\n\n";
        Document.Insert(Caret, inserted);
        return Caret + inserted.Length;
    }

    private bool LineBelongsTo(int line, Block[] containers)
    {
        int start = Text.LineStart(line);
        var unit = Locate(Math.Min(Text.LineEnd(line), Text.Length));
        return unit.Origin <= Text.LineEnd(line) && unit.Unit.Containers.Contains(containers[^1]) && start >= 0;
    }

    private int EnterHeading(UnitRef unit)
    {
        var leaf = unit.Unit.Leaf;
        string prefix = ContinuationPrefix(unit.Unit.Containers);
        string separator = "\n" + prefix.TrimEnd() + "\n" + prefix;
        int contentStart = unit.Origin + leaf.Lines[0].Start, contentEnd = unit.Origin + leaf.Lines[^1].End;
        if (contentStart >= contentEnd && !leaf.IsSetext)
        {
            Document.Delete(unit.Start, unit.End - unit.Start);
            return unit.Start;
        }
        int caret = Caret;
        if (caret <= contentStart)
        {
            Document.Insert(unit.Start, separator);
            return caret + separator.Length;
        }
        string tail = caret < contentEnd ? Text.ToString(caret, contentEnd - caret).TrimStart() : string.Empty;
        int end = unit.LeafEnd;
        if (HasFolds && unit.Unit.Containers.Length == 0 && IsFolded(unit.Block, unit.Unit.Leaf) && SectionEnd(unit.Block) is var behind && behind > unit.Block + 1)
        {
            // The hidden text stays with its heading, so the rest of the line starts a section behind it.
            string next = Text.ToString(unit.Start, contentStart - unit.Start) + tail;
            int marker = contentStart - unit.Start;
            if (behind < Markdown.Blocks.Count)
            {
                int at = Markdown.StartOf(behind);
                Document.Insert(at, next + "\n\n");
                Document.Delete(caret, contentEnd - caret);
                return at - (contentEnd - caret) + marker;
            }
            string gap = Text.Length >= 2 && Text[Text.Length - 1] == '\n' ? Text[Text.Length - 2] == '\n' ? "" : "\n" : "\n\n";
            Document.Insert(Text.Length, gap + next);
            Document.Delete(caret, contentEnd - caret);
            return Text.Length - tail.Length;
        }
        if (caret < contentEnd)
        {
            string suffix = Text.ToString(contentEnd, end - contentEnd);
            Document.Replace(caret, end - caret, suffix + separator + tail);
            return caret + suffix.Length + separator.Length;
        }
        Document.Insert(end, separator);
        return end + separator.Length;
    }

    /// <summary>Adds an empty paragraph behind the block that holds a unit.</summary>
    private int InsertParagraphAfter(UnitRef unit)
    {
        string prefix = ContinuationPrefix(unit.Unit.Containers);
        string text = "\n" + prefix.TrimEnd() + "\n" + prefix;
        Document.Insert(unit.LeafEnd, text);
        return unit.LeafEnd + text.Length;
    }

    public void ShiftEnter()
    {
        Edit(() =>
        {
            RemoveSelection();
            var unit = Locate(Caret);
            string prefix = ContinuationPrefix(unit.Unit.Containers);
            switch (unit.Unit.Kind)
            {
                case UnitKind.TableRow:
                case UnitKind.Text when unit.Unit.Leaf.Kind == BlockKind.Heading:
                    Document.Insert(Caret, "<br/>");
                    return Caret + 5;
                case UnitKind.Code or UnitKind.Fence:
                    return LeaveDownwards(unit);
                case UnitKind.Rule:
                    return InsertParagraphAfter(unit);
                default:
                    Document.Replace(Caret, (unit.Unit.Kind == UnitKind.Text ? SkipSpaces(unit, Caret) : Caret) - Caret, "\n" + prefix);
                    return Caret + 1 + prefix.Length;
            }
        });
    }

    /// <summary>Caret position behind a block that keeps Enter for itself, with a new paragraph if nothing follows.</summary>
    private int LeaveDownwards(UnitRef unit)
    {
        var next = unit;
        while (NextUnit(next) is { } candidate)
        {
            next = candidate;
            if (next.Unit.Leaf != unit.Unit.Leaf) return next.Start;
        }
        return InsertParagraphAfter(unit);
    }

    /// <summary>Down arrow on the last line: blocks that swallow Enter need a way out at the end of the document.</summary>
    public bool ExtendDownwards()
    {
        var unit = Locate(Caret);
        if (_sourceMode || NextUnit(unit) is not null || unit.Start == unit.End && unit.Unit.Kind is UnitKind.Text or UnitKind.Blank) return false;
        Edit(() => InsertParagraphAfter(unit));
        return true;
    }

    // ---- Backspace and Delete ----------------------------------------------------------------------------------

    public void Backspace(bool byWord = false)
    {
        if (IsReadOnly) return;
        if (!_selection.IsEmpty)
        {
            DeleteSelection();
            return;
        }
        var unit = Locate(Caret);
        var (text, origin, isCell) = CaretText(unit, Caret);
        int index = text.FromSource(Caret - origin);
        if (index == 0 && !(_sourceMode && !unit.Unit.IsFirstOfLeaf))
        {
            if (_sourceMode)
            {
                if (Caret > 0) Edit(EditKind.Deleting, () => DeleteTo(Caret - (Caret > 1 && Text[Caret - 2] == '\r' ? 2 : 1), Caret));
            }
            else if (isCell) BackspaceAtCellStart(unit);
            else Edit(() => BackspaceAtStart(unit));
            return;
        }
        if (index == 0) return;
        if (!byWord && unit.Unit.Kind is UnitKind.Text or UnitKind.TableRow)
        {
            var projection = Project(unit, text, index, -1);
            foreach (var run in projection.Runs)
            {
                // The first Backspace behind a picture selects it, the second one deletes it.
                if (run.Object != InlineObject.Image || run.Node!.End != index) continue;
                Select(origin + text.ToSource(run.Node.Start), Caret);
                return;
            }
        }
        int from = byWord ? PreviousWord(text.Text, index) : PreviousGrapheme(text.Text, index);
        int until = index;
        if (!byWord && index - from == 1 && index < text.Text.Length && IsPair(text.Text[from], text.Text[index])) until++;
        int start = origin + text.ToSource(from), end = origin + text.ToSource(until);
        Edit(EditKind.Deleting, () => DeleteTo(start, end));
    }

    private bool IsPair(char open, char close) =>
        Settings.AutoPairBracket && s_brackets.TryGetValue(open, out char expected) && expected == close ||
        Settings.AutoPairQuote && open is '"' or '\'' && open == close ||
        Settings.AutoPairMarkdown && !_sourceMode && open is '*' or '_' or '`' or '$' && open == close;

    private Selection DeleteTo(int start, int end)
    {
        Document.Delete(start, end - start, EditKind.Deleting);
        return Selection.At(start);
    }

    private void BackspaceAtCellStart(UnitRef unit)
    {
        int cell = CellAt(unit, Caret);
        if (cell > 0)
        {
            MoveTo(unit.Origin + unit.Unit.Row.Cells[cell - 1].End);
            return;
        }
        if (unit.Unit.LineFrom > 0)
        {
            MoveTo(unit.Origin + unit.Unit.Leaf.Rows![unit.Unit.LineFrom - 1].Cells[^1].End);
            return;
        }
        bool empty = unit.Unit.Leaf.Rows!.All(static r => r.Cells.All(static c => c.Length == 0));
        if (empty) Edit(() => DeleteTo(unit.LeafStart, unit.LeafEnd).Active);
        else if (PreviousUnit(unit) is { } previous) MoveTo(previous.End);
    }

    private int BackspaceAtStart(UnitRef unit)
    {
        var leaf = unit.Unit.Leaf;
        switch (unit.Unit.Kind)
        {
            case UnitKind.Blank: return BackspaceBlank(unit);
            case UnitKind.Rule:
                Document.Delete(unit.Start, unit.End - unit.Start);
                return unit.Start;
            case UnitKind.Fence:
                return PreviousUnit(unit) is { } above ? above.End : Caret;
            case UnitKind.Code when !unit.Unit.IsFirstOfLeaf:
            {
                int previousEnd = unit.Origin + leaf.Lines[unit.Unit.LineFrom - 1].End;
                Document.Delete(previousEnd, Caret - previousEnd);
                return previousEnd;
            }
            case UnitKind.Code: return UnwrapCode(unit);
            case UnitKind.Text when !unit.Unit.IsFirstOfLeaf: return StepFrom(Caret, -1, false);
            case UnitKind.Text when leaf is { Kind: BlockKind.Heading, IsSetext: false }:
            {
                int contentStart = unit.Origin + leaf.Lines[0].Start, contentEnd = unit.Origin + leaf.Lines[0].End;
                if (unit.End > contentEnd) Document.Delete(contentEnd, unit.End - contentEnd);
                Document.Delete(unit.Start, contentStart - unit.Start);
                return unit.Start;
            }
        }
        if (unit.Unit.Containers is [.., { Kind: not BlockKind.List } container] && IsFirstContent(container, leaf))
        {
            if (container.Kind == BlockKind.ListItem && container.Index > 0) return MergeIntoPreviousItem(unit, container);
            return Unwrap(unit, container, onlyLeaf: container.Kind == BlockKind.BlockQuote);
        }
        return MergeWithPrevious(unit);
    }

    private static bool IsFirstContent(Block container, Block leaf)
    {
        foreach (var child in container.Children)
            if (child.Kind != BlockKind.Blank) return child == leaf;
        return false;
    }

    private int BackspaceBlank(UnitRef unit)
    {
        int line = Text.LineOf(Caret);
        var containers = unit.Unit.Containers;
        bool above = line > 0 && IsBlankLine(line - 1, containers);
        if (containers.Length > 0 && containers[^1].Kind == BlockKind.BlockQuote && !containers[^1].HasContentChild)
        {
            // An empty quote: remove its marker.
            string text = Text.ToString(Text.LineStart(line), Caret - Text.LineStart(line));
            int outer = PrefixLength(text, Text.LineStart(line), containers.AsSpan(0, containers.Length - 1), unit.Origin);
            Document.Delete(Text.LineStart(line) + outer, Caret - Text.LineStart(line) - outer);
            return Text.LineStart(line) + outer;
        }
        if (line == 0) return Caret;
        int from = Text.LineEnd(above && line > 1 ? line - 2 : line - 1), to = Text.LineEnd(line);
        if (above && line == 1) from = Text.LineStart(0);
        // One separator has to stay when a block follows directly.
        bool followed = line + 1 < Text.LineCount && !IsBlankLine(line + 1, containers);
        if (followed && above) from = Text.LineEnd(line - 1);
        else if (followed && PreviousUnit(unit) is { Unit.Kind: UnitKind.Text }) return PreviousUnit(unit)!.Value.End;
        Document.Delete(from, to - from);
        return from;
    }

    /// <summary>Joins an item with the one above it as a paragraph of its own. Another Backspace joins the text.</summary>
    private int MergeIntoPreviousItem(UnitRef unit, Block item)
    {
        var list = item.Parent!;
        Block? previous = null;
        foreach (var child in list.Children)
        {
            if (child == item) break;
            if (child.Kind == BlockKind.ListItem) previous = child;
        }
        int number = item.ListStart;
        if (list.Ordered && CountsUp(unit, list)) RenumberAfter(unit, item, number);
        int line = Text.LineOf(unit.Origin + item.Start), lineStart = Text.LineStart(line);
        var outer = unit.Unit.Containers.AsSpan(0, unit.Unit.Containers.Length - 1);
        string outerPrefix = ContinuationPrefix(unit.Unit.Containers.AsSpan(0, unit.Unit.Containers.Length - 2));
        string indent = outerPrefix + new string(' ', previous!.ContentIndent);
        bool separated = line > 0 && IsBlankLine(line - 1, outer.ToArray());
        int shift = previous.ContentIndent - item.ContentIndent;
        if (shift != 0) ShiftLines(Text.LineOf(Caret) + 1, Text.LineOf(unit.Origin + item.End), outerPrefix.Length, shift);
        int content = Caret;
        string text = (separated ? string.Empty : outerPrefix.TrimEnd() + "\n") + indent;
        Document.Replace(lineStart, content - lineStart, text);
        return lineStart + text.Length;
    }

    /// <summary>Changes the indentation of lines at a column, for moving the content of list items.</summary>
    private void ShiftLines(int first, int last, int column, int shift)
    {
        var edits = new List<(int, int, string)>();
        for (int line = first; line <= last && line < Text.LineCount; line++)
        {
            int start = Text.LineStart(line), length = Text.LineEnd(line) - start;
            if (length <= column) continue;
            int at = start + column;
            if (shift > 0) edits.Add((at, at, new string(' ', shift)));
            else
            {
                int spaces = 0;
                while (spaces < -shift && at + spaces < start + length && Text[at + spaces] == ' ') spaces++;
                if (spaces > 0) edits.Add((at, at + spaces, string.Empty));
            }
        }
        ApplyJoined(edits);
    }

    private int UnwrapCode(UnitRef unit)
    {
        var leaf = unit.Unit.Leaf;
        if (leaf.Kind == BlockKind.HtmlBlock) return leaf.Lines.Count == 1 && leaf.Lines[0].Length == 0 || PreviousUnit(unit) is not { } above ? Caret : above.End;
        if (leaf.Lines.Count == 0)
        {
            Document.Delete(unit.LeafStart, unit.LeafEnd - unit.LeafStart);
            return unit.LeafStart;
        }
        int start = unit.LeafStart, contentStart = unit.Origin + leaf.Lines[0].Start, contentEnd = unit.Origin + leaf.Lines[^1].End;
        if (!leaf.IsFenced)
        {
            // Indented code: take the four columns away from every line.
            var edits = new List<(int, int, string)>();
            foreach (var segment in leaf.Lines)
            {
                int at = unit.Origin + segment.Start, spaces = 0;
                while (spaces < 4 && at - spaces > 0 && Text[at - spaces - 1] is ' ') spaces++;
                if (spaces == 0 && at > 0 && Text[at - 1] == '\t') spaces = 1;
                if (spaces > 0) edits.Add((at - spaces, at, string.Empty));
            }
            int first = edits.Count > 0 ? edits[0].Item1 : contentStart;
            ApplyJoined(edits);
            return first;
        }
        if (unit.LeafEnd > contentEnd) Document.Delete(contentEnd, unit.LeafEnd - contentEnd);
        Document.Delete(start, contentStart - start);
        return start;
    }

    /// <summary>Takes content out of its innermost container by removing the container's prefix from its lines.</summary>
    /// <param name="onlyLeaf">Moves only the leaf of the unit out and leaves the rest of the container behind.</param>
    private int Unwrap(UnitRef unit, Block container, bool onlyLeaf)
    {
        int depth = Array.IndexOf(unit.Unit.Containers, container);
        if (container.Kind == BlockKind.BlockQuote && container.IsFenced)
        {
            int closing = unit.Origin + container.Closing.Start, opening = unit.Origin + container.Marker.Start, content = Text.LineStart(Text.LineOf(opening) + 1);
            Document.Delete(closing - 1, unit.Origin + container.Closing.End - closing + 1);
            Document.Delete(opening, content - opening);
            return Math.Min(Caret, closing - 1) - (content - opening);
        }
        var outer = unit.Unit.Containers.AsSpan(0, depth);
        var inner = unit.Unit.Containers.AsSpan(0, depth + 1);
        int first = Text.LineOf(unit.Origin + container.Start);
        int containerEnd = container.Kind == BlockKind.BlockQuote ? container.End : LastLineEnd(container);
        int last = Text.LineOf(unit.Origin + (onlyLeaf ? unit.Unit.Leaf.End : containerEnd));
        int containerLast = Text.LineOf(unit.Origin + containerEnd);
        var edits = new List<(int Start, int End, string Text)>();
        int caret = Caret, removedBeforeCaret = 0;
        for (int line = first; line <= last; line++)
        {
            int start = Text.LineStart(line), length = Text.LineEnd(line) - start;
            string text = Text.ToString(start, Math.Min(length, 1000));
            int from = PrefixLength(text, start, outer, unit.Origin), to = PrefixLength(text, start, inner, unit.Origin);
            if (container.Kind == BlockKind.ListItem && line == first && container.Task != TaskState.None)
                to = Math.Max(to, Math.Min(text.Length, unit.Origin + unit.Unit.Leaf.Start - start));
            if (to <= from) continue;
            edits.Add((start + from, start + to, string.Empty));
            if (start + to <= caret) removedBeforeCaret += to - from;
            else if (start + from < caret) removedBeforeCaret += caret - start - from;
        }
        // The next item or the rest of the quote must not continue the paragraph that was moved out.
        if (last < containerLast || HasFollowingSibling(container))
        {
            int end = Text.LineEnd(last);
            var around = (onlyLeaf ? inner : outer).ToArray();
            if (last + 1 < Text.LineCount && !IsPlainBlank(last + 1))
            {
                if (IsBlankLine(last + 1, around)) edits.Add((Text.LineStart(last + 1), Text.LineEnd(last + 1), ContinuationPrefix(outer).TrimEnd()));
                else edits.Add((end, end, "\n" + ContinuationPrefix(outer).TrimEnd()));
            }
        }
        ApplyJoined(edits);
        return caret - removedBeforeCaret;
    }

    private bool IsPlainBlank(int line) => IsBlankLine(line, []);

    private static int LastLineEnd(Block container) => container.End;

    private static bool HasFollowingSibling(Block item)
    {
        if (item.Kind != BlockKind.ListItem || item.Parent is not { } list) return false;
        for (int i = list.Children.Count - 1; i >= 0; i--)
            if (list.Children[i].Kind == BlockKind.ListItem) return list.Children[i] != item;
        return false;
    }

    private int MergeWithPrevious(UnitRef unit)
    {
        if (PreviousUnit(unit) is not { } previous)
        {
            // Blank lines above the first block that are not shown as paragraphs.
            return Caret;
        }
        var leaf = unit.Unit.Leaf;
        bool isEmpty = unit.Start == unit.End;
        switch (previous.Unit.Kind)
        {
            case UnitKind.Blank:
            {
                int line = Text.LineOf(previous.Start);
                int from = Text.LineStart(line), to = line + 2 < Text.LineCount && IsBlankLine(line + 1, unit.Unit.Containers) ? Text.LineStart(line + 2) : Text.LineStart(line + 1);
                Document.Delete(from, to - from);
                return Caret - (to - from);
            }
            case UnitKind.Rule:
                Document.Delete(previous.Start, previous.End - previous.Start);
                // The rule leaves an empty line pair behind, remove it together with the separator.
                int blank = Text.LineOf(previous.Start);
                int start = Text.LineStart(blank), stop = blank + 2 < Text.LineCount && IsPlainBlank(blank + 1) ? Text.LineStart(blank + 2) : start;
                Document.Delete(start, stop - start);
                return Caret - (previous.End - previous.Start) - (stop - start);
            case UnitKind.Code or UnitKind.Fence or UnitKind.TableRow:
                if (isEmpty)
                {
                    int end = LineEndAt(previous.LeafEnd);
                    Document.Delete(end, LineEndAt(Caret) - end);
                }
                return previous.End;
        }
        var target = previous.Unit.Leaf;
        string text = unit.TextIn(Text).Text;
        if (target.Kind == BlockKind.Heading)
        {
            // Headings hold one line, and what is behind the content (closing marks, an underline) has to stay there.
            int at = previous.Origin + target.Lines[^1].End;
            Document.Delete(previous.LeafEnd, unit.LeafEnd - previous.LeafEnd);
            Document.Insert(at, text.Replace('\n', ' '));
            return at;
        }
        if (leaf.Kind == BlockKind.Heading && leaf.IsSetext) Document.Delete(unit.Origin + leaf.Lines[^1].End, unit.LeafEnd - (unit.Origin + leaf.Lines[^1].End));
        int join = previous.End;
        while (join > previous.Start && Text[join - 1] is ' ' or '\t' && Caret - join > 1) join--;
        bool keepSpace = join < previous.End && !isEmpty;
        if (keepSpace) join++;
        Document.Delete(join, Caret - join);
        return join;
    }

    public void Delete(bool byWord = false)
    {
        if (IsReadOnly) return;
        if (!_selection.IsEmpty)
        {
            DeleteSelection();
            return;
        }
        var unit = Locate(Caret);
        var (text, origin, isCell) = CaretText(unit, Caret);
        int index = text.FromSource(Caret - origin);
        // The closing marks of "# title ##" are not content, so the title ends in front of them.
        bool behindTitle = unit.Unit.Leaf is { Kind: BlockKind.Heading, IsSetext: false } heading && heading.Closing.Length > 0 && Caret == unit.Origin + heading.Lines[0].End;
        if (index < text.Text.Length && !behindTitle)
        {
            int to = byWord ? NextWord(text.Text, index) : NextGrapheme(text.Text, index);
            if (unit.Unit.Kind is UnitKind.Text or UnitKind.TableRow && !byWord)
            {
                foreach (var run in Project(unit, text, index, -1).Runs)
                {
                    if (run.Object != InlineObject.Image || run.Node!.Start != index) continue;
                    Select(Caret, origin + text.ToSource(run.Node.End));
                    return;
                }
            }
            int end = origin + text.ToSource(to);
            Edit(EditKind.Deleting, () => DeleteTo(Caret, end));
            return;
        }
        if (isCell) return;
        if (_sourceMode)
        {
            if (Caret < Text.Length)
                Edit(EditKind.Deleting, () => DeleteTo(Caret, Caret + (Text[Caret] == '\r' && Caret + 1 < Text.Length && Text[Caret + 1] == '\n' ? 2 : 1)));
            return;
        }
        if (NextUnit(unit) is not { } next) return;
        if (next.Unit.Leaf == unit.Unit.Leaf && unit.Unit.Kind == UnitKind.Code)
        {
            Edit(EditKind.Deleting, () => DeleteTo(Caret, next.Start));
            return;
        }
        if (unit.Unit.Kind == UnitKind.Blank)
        {
            Edit(() =>
            {
                int line = Text.LineOf(Caret);
                int to = line + 2 < Text.LineCount && IsBlankLine(line + 1, unit.Unit.Containers) ? Text.LineStart(line + 2) : next.Start;
                Document.Delete(Text.LineStart(line), to - Text.LineStart(line));
                return Text.LineStart(line);
            });
            return;
        }
        if (next.Unit.Kind == UnitKind.Blank)
        {
            Edit(() =>
            {
                int line = Text.LineOf(next.Start);
                Document.Delete(Text.LineEnd(line - 1), Math.Min(Text.LineEnd(Math.Min(line + 1, Text.LineCount - 1)), Text.Length) - Text.LineEnd(line - 1));
                return Caret;
            });
            return;
        }
        if (unit.Unit.Kind != UnitKind.Text || next.Unit.Kind != UnitKind.Text) return;
        Edit(() =>
        {
            int caret = Caret;
            var leaf = next.Unit.Leaf;
            int contentStart = next.Origin + leaf.Lines[0].Start;
            if (unit.Unit.Leaf.Kind == BlockKind.Heading)
            {
                int at = unit.Origin + unit.Unit.Leaf.Lines[^1].End;
                string moved = new UnitText(Text, next.Origin, leaf.Lines).Text.Replace('\n', ' ');
                Document.Delete(unit.LeafEnd, next.LeafEnd - unit.LeafEnd);
                Document.Insert(at, moved);
                return Math.Min(caret, at);
            }
            int contentEnd = next.Origin + leaf.Lines[^1].End;
            if (next.LeafEnd > contentEnd) Document.Delete(contentEnd, next.LeafEnd - contentEnd);
            Document.Delete(caret, contentStart - caret);
            return caret;
        });
    }

    // ---- Tab ---------------------------------------------------------------------------------------------------

    public void Tab(bool backwards = false)
    {
        if (IsReadOnly) return;
        var unit = Locate(Caret);
        if (unit.Unit.Kind == UnitKind.TableRow)
        {
            MoveToNextCell(unit, backwards);
            return;
        }
        if (!_sourceMode && IndentItems(backwards)) return;
        if (!_selection.IsEmpty || backwards)
        {
            IndentLines(backwards);
            return;
        }
        if (unit.Unit.Kind == UnitKind.Text && TryLeaveToken(unit)) return;
        if (unit.Unit.Kind == UnitKind.Code && TryExpandMarkup(unit)) return;
        string prefix = Text.ToString(LineStartAt(Caret), Caret - LineStartAt(Caret));
        TypeText(unit.Unit.Kind is UnitKind.Code or UnitKind.Source && prefix.TrimStart(' ').StartsWith('\t') ? "\t" : new string(' ', Settings.TabSize), EditKind.Other);
    }

    /// <summary>Tab in front of the closing marker of a token jumps behind it.</summary>
    private bool TryLeaveToken(UnitRef unit)
    {
        var text = unit.TextIn(Text);
        int index = text.FromSource(Caret - unit.Origin);
        foreach (var run in Project(unit, text, index, -1).Runs)
        {
            if ((run.Style & InlineStyle.Marker) == 0 || run.Start != index || run.Length == 0 || run.DisplayLength == 0 || index == 0) continue;
            MoveTo(unit.Origin + text.ToSource(run.End));
            return true;
        }
        return false;
    }

    private static readonly Regex s_selector = new(@"^([a-zA-Z][\w-]*)((?:[#.][\w-]+)*)$", RegexOptions.Compiled);
    private static readonly HashSet<string> s_voidTags = ["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr"];
    private static readonly HashSet<string> s_htmlTags = ["a", "abbr", "article", "aside", "audio", "b", "blockquote", "body", "br", "button", "canvas",
        "code", "col", "dd", "details", "div", "dl", "dt", "em", "fieldset", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "head", "header", "hr", "html",
        "i", "iframe", "img", "input", "label", "li", "link", "main", "meta", "nav", "ol", "option", "p", "pre", "script", "section", "select",
        "span", "strong", "style", "sub", "summary", "sup", "svg", "table", "tbody", "td", "textarea", "tfoot", "th", "thead", "title", "tr", "u", "ul", "video"];

    /// <summary>Expands "div#id.class" in markup code, like the original editor.</summary>
    private bool TryExpandMarkup(UnitRef unit)
    {
        string language = UnitBuilder.LanguageOf(unit.Unit.Leaf, Text, unit.Origin);
        if (!Regex.IsMatch(language, "markup|html|xml|svg|mathml")) return false;
        int lineStart = LineStartAt(Caret), start = Caret;
        while (start > lineStart && !char.IsWhiteSpace(Text[start - 1]) && Text[start - 1] != '>') start--;
        var match = s_selector.Match(Text.ToString(start, Caret - start));
        if (!match.Success || !s_htmlTags.Contains(match.Groups[1].Value)) return false;
        string tag = match.Groups[1].Value;
        var html = new StringBuilder("<" + tag);
        int from = -1, to = -1;
        switch (tag)
        {
            case "img": html.Append(" alt=\"\" src=\"\""); from = to = html.Length - 1; break;
            case "input": html.Append(" type=\"text\""); from = html.Length - 5; to = html.Length - 1; break;
            case "a": html.Append(" href=\"\""); from = to = html.Length - 1; break;
            case "link": html.Append(" rel=\"stylesheet\" href=\"\""); from = to = html.Length - 1; break;
        }
        var parts = Regex.Matches(match.Groups[2].Value, @"([#.])([\w-]+)");
        string? id = parts.LastOrDefault(static p => p.Groups[1].Value == "#")?.Groups[2].Value;
        string classes = string.Join(' ', parts.Where(static p => p.Groups[1].Value == ".").Select(static p => p.Groups[2].Value));
        if (id is not null) html.Append($" id=\"{id}\"");
        if (classes.Length > 0) html.Append($" class=\"{classes}\"");
        html.Append('>');
        if (from < 0) from = to = html.Length;
        if (!s_voidTags.Contains(tag)) html.Append($"</{tag}>");
        Edit(EditKind.Other, () =>
        {
            Document.Replace(start, Caret - start, html.ToString());
            return new Selection(start + from, start + to);
        });
        return true;
    }

    /// <summary>Indents or unindents every selected line of code, source or a paragraph.</summary>
    private void IndentLines(bool backwards)
    {
        var (from, to) = (_selection.Start, _selection.End);
        int first = Text.LineOf(from), last = Text.LineOf(to);
        if (last > first && to == Text.LineStart(last)) last--;
        Edit(EditKind.Other, () =>
        {
            var edits = new List<(int Start, int End, string Text)>();
            int anchor = _selection.Anchor, active = _selection.Active, newAnchor = anchor, newActive = active;
            for (int line = first; line <= last; line++)
            {
                int start = Text.LineStart(line), length = Text.LineEnd(line) - start;
                var unit = Locate(start);
                string text = Text.ToString(start, Math.Min(length, 1000));
                int at = start + (_sourceMode ? 0 : PrefixLength(text, start, unit.Unit.Containers, unit.Origin));
                if (!backwards)
                {
                    if (length == 0 && first != last) continue;
                    edits.Add((at, at, new string(' ', Settings.TabSize)));
                    if (anchor >= at) newAnchor += Settings.TabSize;
                    if (active >= at) newActive += Settings.TabSize;
                    continue;
                }
                int remove = 0;
                if (at < start + length && Text[at] == '\t') remove = 1;
                else while (remove < Settings.TabSize && at + remove < start + length && Text[at + remove] == ' ') remove++;
                if (remove == 0) continue;
                edits.Add((at, at + remove, string.Empty));
                newAnchor -= Math.Clamp(anchor - at, 0, remove);
                newActive -= Math.Clamp(active - at, 0, remove);
            }
            ApplyJoined(edits);
            return new Selection(newAnchor, newActive);
        });
    }

    // ---- Clipboard ---------------------------------------------------------------------------------------------

    /// <summary>Inserts Markdown or plain text with any number of lines at the caret.</summary>
    public void Paste(string text)
    {
        if (text.Length == 0 || IsReadOnly) return;
        text = NormalizeNewlines(text);
        Edit(() =>
        {
            RemoveSelection();
            int caret = Caret;
            if (_sourceMode)
            {
                Document.Insert(caret, text);
                return caret + text.Length;
            }
            var unit = Locate(caret);
            string prefix = ContinuationPrefix(unit.Unit.Containers);
            switch (unit.Unit.Kind)
            {
                case UnitKind.TableRow:
                {
                    string cell = string.Join("<br/>", text.Trim('\n').Split('\n').Select(static l => l.Trim())).Replace("|", "\\|", StringComparison.Ordinal);
                    Document.Insert(caret, cell);
                    return caret + cell.Length;
                }
                case UnitKind.Fence:
                {
                    string line = text.Split('\n')[0];
                    Document.Insert(caret, line);
                    return caret + line.Length;
                }
                case UnitKind.Code:
                {
                    string code = Multiline(text, prefix);
                    if (unit.Unit.Leaf.Lines.Count == 0) code = "\n" + prefix + code;
                    LengthenFence(unit, code);
                    caret = Caret;
                    Document.Insert(caret, code);
                    return caret + code.Length;
                }
            }
            string body = text;
            bool closesLine = body.EndsWith('\n');
            if (closesLine) body = body.TrimEnd('\n');
            if (body.Length == 0)
            {
                string breaks = "\n" + prefix.TrimEnd() + "\n" + prefix;
                Document.Insert(caret, breaks);
                return caret + breaks.Length;
            }
            // Only a blank line keeps an unclosed fence or list in the pasted text apart from what follows.
            int line2 = Text.LineOf(caret);
            bool atLineEnd = caret == Text.LineEnd(line2);
            string after = string.Empty;
            if (unit.Unit.Kind == UnitKind.Blank && line2 + 1 < Text.LineCount && !IsBlankLine(line2 + 1, unit.Unit.Containers)) after = "\n" + prefix.TrimEnd();
            else if (!atLineEnd && EndsWithBlock(body)) after = "\n" + prefix.TrimEnd() + "\n" + prefix;
            string before = string.Empty;
            if (unit.Unit.Kind == UnitKind.Text && caret > unit.Start && StartsWithBlock(body) && unit.Unit.Leaf.Kind != BlockKind.Heading)
                before = "\n" + prefix.TrimEnd() + "\n" + prefix;
            else if (unit.Unit.Kind is UnitKind.Rule) before = "\n" + prefix.TrimEnd() + "\n" + prefix;
            string inserted = before + Multiline(body, prefix);
            Document.Insert(caret, inserted + after);
            return caret + inserted.Length;
        });
    }

    private static readonly Regex s_blockStart = new(@"^ {0,3}(?:```|~~~|#{1,6} |\$\$\s*$|\|.*\||[-*+] |\d{1,9}[.)] |> )", RegexOptions.Compiled);

    private static bool StartsWithBlock(string text)
    {
        int end = text.IndexOf('\n');
        return end >= 0 && s_blockStart.IsMatch(text.AsSpan(0, Math.Min(end, 500)));
    }

    private static bool EndsWithBlock(string text)
    {
        int start = text.LastIndexOf('\n') + 1;
        if (start == 0) return false;
        var line = text.AsSpan(start, Math.Min(500, text.Length - start)).TrimStart();
        return line.StartsWith("```") || line.StartsWith("~~~") || line.StartsWith("$$") || line.StartsWith("|") || line.StartsWith("#");
    }

    /// <summary>Pasted code can contain the fence that would close the block it goes into.</summary>
    private void LengthenFence(UnitRef unit, string code)
    {
        var leaf = unit.Unit.Leaf;
        if (leaf.Kind != BlockKind.CodeBlock || !leaf.IsFenced || !leaf.IsClosed) return;
        int longest = 0;
        for (int i = 0; i < code.Length;)
        {
            int at = code.IndexOf(leaf.FenceChar, i);
            if (at < 0) break;
            int run = 0;
            while (at + run < code.Length && code[at + run] == leaf.FenceChar) run++;
            longest = Math.Max(longest, run);
            i = at + run;
        }
        if (longest < leaf.FenceLength) return;
        string extra = new(leaf.FenceChar, longest + 1 - leaf.FenceLength);
        int caret = Caret;
        Document.Insert(unit.Origin + leaf.Closing.End, extra);
        Document.Insert(unit.Origin + leaf.Marker.Start, extra);
        _selection = Selection.At(caret + extra.Length);
    }

    public static string NormalizeNewlines(string text) =>
        text.Contains('\r') ? text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') : text;

    /// <summary>Markdown of the selection. Partly selected blocks lose their container prefix but keep the ones between.</summary>
    public string CopyMarkdown()
    {
        if (_selection.IsEmpty) return string.Empty;
        if (_sourceMode) return SelectedText;
        var first = Locate(_selection.Start);
        var last = Locate(_selection.End);
        if (first.Unit.Leaf == last.Unit.Leaf && first.Unit.Kind != UnitKind.TableRow)
        {
            var text = new UnitText(Text, first.Origin, Clip(first, last));
            return text.Text.Substring(text.FromSource(_selection.Start - first.Origin), text.FromSource(_selection.End - first.Origin) - text.FromSource(_selection.Start - first.Origin));
        }
        int from = _selection.Start, to = _selection.End;
        // From the start of a block its markers belong to the selection.
        if (from <= first.Start && first.Unit.IsFirstOfLeaf) from = LineStartAt(first.LeafStart);
        if (IsRigid(last.Unit) && to >= last.End && last.Unit.IsLastOfLeaf) to = last.LeafEnd;
        return Text.ToString(from, to - from);
    }

    private static IReadOnlyList<Segment> Clip(UnitRef first, UnitRef last)
    {
        if (first.Unit == last.Unit) return first.Unit.Segments;
        if (first.Unit.Kind == UnitKind.Fence) return [new Segment(first.Unit.Leaf.Marker.Start, first.Unit.Leaf.Marker.Length), .. first.Unit.Leaf.Lines];
        return first.Unit.Leaf.Lines;
    }
}
