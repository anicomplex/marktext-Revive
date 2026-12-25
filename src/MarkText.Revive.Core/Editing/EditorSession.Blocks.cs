using System.Text;
using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Editing;

public enum ListKind { Bullet, Ordered, Task }

/// <summary>Block types around the caret, for the check marks of the Paragraph menu.</summary>
public sealed record BlockState(BlockKind Leaf, int HeadingLevel, ListKind? List, bool IsLoose, bool InQuote, string Language, string? Alert);

public sealed partial class EditorSession
{
    public BlockState State
    {
        get
        {
            var unit = Locate(Caret);
            var leaf = unit.Unit.Leaf;
            Block? item = null, quote = null;
            foreach (var container in unit.Unit.Containers)
            {
                if (container.Kind == BlockKind.ListItem) item = container;
                if (container.Kind == BlockKind.BlockQuote) quote = container;
            }
            ListKind? list = item is null ? null : KindOf(item);
            string language = leaf.Kind == BlockKind.CodeBlock ? UnitBuilder.LanguageOf(leaf, Text, unit.Origin) : string.Empty;
            string? alert = quote is not null && Markdown.Options.GitHubAlerts ? GitHubAlert.Detect(Text, unit.Origin, quote)?.Type : null;
            return new BlockState(leaf.Kind, leaf.Kind == BlockKind.Heading ? leaf.Level : 0, list, item?.Parent!.Loose ?? false, quote is not null, language, alert);
        }
    }

    private static ListKind KindOf(Block item) =>
        item.Task != TaskState.None ? ListKind.Task : item.Parent!.Ordered ? ListKind.Ordered : ListKind.Bullet;

    /// <summary>Takes the empty lines at both ends out of all fenced code.</summary>
    public void TrimCodeBlocks()
    {
        var edits = new List<(int Start, int End, string Text)>();
        int origin = 0;
        foreach (var top in Markdown.Blocks)
        {
            if (top.HasEmptyCodeEnds) Array.ForEach(top.Children, Visit);
            origin += top.Length;
        }
        if (edits.Count == 0) return;
        Edit(EditKind.Other, () =>
        {
            int anchor = Moved(_selection.Anchor), active = Moved(_selection.Active);
            ApplyJoined(edits);
            return new Selection(anchor, active);
        });

        void Visit(Block block)
        {
            if (block.Kind != BlockKind.CodeBlock)
            {
                for (int i = 0; i < block.Children.Count; i++) Visit(block.Children[i]);
                return;
            }
            if (block is not { IsFenced: true, IsClosed: true, Lines.Count: > 0 }) return;
            int first = 0, last = block.Lines.Count - 1;
            while (first <= last && block.Lines[first].Length == 0) first++;
            while (last > first && block.Lines[last].Length == 0) last--;
            if (first == 0 && last == block.Lines.Count - 1) return;
            int opening = Text.LineOf(origin + block.Marker.Start);
            if (first > 0) edits.Add((Text.LineStart(opening + 1), Text.LineStart(opening + 1 + first), string.Empty));
            if (first <= last && last < block.Lines.Count - 1) edits.Add((Text.LineStart(opening + 2 + last), Text.LineStart(opening + 1 + block.Lines.Count), string.Empty));
        }

        int Moved(int offset)
        {
            int removed = 0;
            foreach (var (start, end, _) in edits)
                if (start < offset) removed += Math.Min(offset, end) - start;
            return offset - removed;
        }
    }

    // ---- Shared helpers ----------------------------------------------------------------------------------------

    /// <summary>
    /// Rewrites whole lines. Only what precedes the content changes, so a caret keeps its distance to the end of its line.
    /// </summary>
    private Selection RewriteLines(int first, int last, Func<int, string, string> rewrite)
    {
        int from = Text.LineStart(first), to = Text.LineEnd(last);
        int anchorLine = Text.LineOf(_selection.Anchor), activeLine = Text.LineOf(_selection.Active);
        int anchorTail = Text.LineEnd(anchorLine) - _selection.Anchor, activeTail = Text.LineEnd(activeLine) - _selection.Active;
        int anchor = _selection.Anchor, active = _selection.Active, removedLines = 0;
        var builder = new StringBuilder(to - from + 64);
        for (int line = first; line <= last; line++)
        {
            int start = Text.LineStart(line);
            string text = rewrite(line, Text.ToString(start, Text.LineEnd(line) - start));
            if (text == Removed)
            {
                removedLines++;
                continue;
            }
            if (builder.Length > 0 || line - removedLines > first) builder.Append('\n');
            builder.Append(text);
            if (line == anchorLine) anchor = from + builder.Length - Math.Min(anchorTail, text.Length);
            if (line == activeLine) active = from + builder.Length - Math.Min(activeTail, text.Length);
        }
        Document.Replace(from, to - from, builder.ToString());
        return new Selection(anchor, active);
    }

    private const string Removed = "\0";

    /// <summary>Leaf units touched by the selection, without tables' and code blocks' inner structure.</summary>
    private List<UnitRef> SelectedLeaves()
    {
        var result = new List<UnitRef>();
        var unit = Locate(_selection.Start);
        while (true)
        {
            if (result.Count == 0 || result[^1].Unit.Leaf != unit.Unit.Leaf) result.Add(unit);
            if (unit.End >= _selection.End || NextUnit(unit) is not { } next || next.Start > _selection.End) return result;
            // A selection that ends at the very start of a block does not include it.
            if (next.Start == _selection.End && !_selection.IsEmpty) return result;
            unit = next;
        }
    }

    /// <summary>Replaces an empty paragraph, or adds a block behind the current one.</summary>
    /// <param name="write">Gets the container prefix and returns the block with the caret offset in it.</param>
    private void InsertBlock(Func<string, (string Text, int Caret)> write, bool paragraphAfter = false)
    {
        Edit(() =>
        {
            RemoveSelection();
            var unit = Locate(Caret);
            if (_sourceMode)
            {
                var (plain, offset) = write(string.Empty);
                int lineEnd = LineEndAt(Caret);
                string lead = lineEnd > LineStartAt(lineEnd) ? "\n\n" : string.Empty;
                Document.Insert(lineEnd, lead + plain + "\n");
                return lineEnd + lead.Length + offset;
            }
            string prefix = ContinuationPrefix(unit.Unit.Containers);
            var (text, caret) = write(prefix);
            string separator = "\n" + prefix.TrimEnd() + "\n" + prefix;
            bool isEmpty = unit.Start == unit.End && unit.Unit.Kind is UnitKind.Text or UnitKind.Blank;
            int at = isEmpty ? Caret : unit.LeafEnd;
            string before = isEmpty ? string.Empty : separator;
            int line = Text.LineOf(at);
            if (isEmpty && line > 0 && !IsBlankLine(line - 1, unit.Unit.Containers) && unit.Unit.Kind == UnitKind.Blank) before = "\n" + prefix;
            bool followed = line + 1 < Text.LineCount && !IsBlankLine(line + 1, unit.Unit.Containers);
            string after = paragraphAfter && NextUnit(unit) is null ? separator : followed ? "\n" + prefix.TrimEnd() : string.Empty;
            Document.Insert(at, before + text + after);
            int end = at + before.Length + text.Length;
            if (!paragraphAfter) return at + before.Length + caret;
            return NextUnit(Locate(end)) is { } next ? next.Start : end;
        });
    }

    // ---- Headings and paragraphs -------------------------------------------------------------------------------

    /// <summary>Turns the selected blocks into headings. The level they already have turns them back into paragraphs.</summary>
    public void SetHeading(int level)
    {
        if (_sourceMode)
        {
            SetSourceHeading(level);
            return;
        }
        var units = SelectedLeaves();
        if (units.TrueForAll(u => u.Unit.Leaf.Kind == BlockKind.Heading && u.Unit.Leaf.Level == level)) level = 0;
        Edit(EditKind.Other, () =>
        {
            for (int i = units.Count - 1; i >= 0; i--) ChangeHeading(units[i], level);
            return _selection;
        }, mapSelection: true);
    }

    private void SetSourceHeading(int level) => Edit(EditKind.Other, () =>
    {
        int line = Text.LineOf(Caret);
        string marker = level > 0 ? new string('#', level) + " " : string.Empty;
        return RewriteLines(line, line, (_, text) => marker + text.TrimStart('#', ' '));
    });

    private void ChangeHeading(UnitRef unit, int level)
    {
        var leaf = unit.Unit.Leaf;
        string marker = level > 0 ? new string('#', level) + " " : string.Empty;
        switch (unit.Unit.Kind)
        {
            case UnitKind.Blank:
                if (level > 0) InsertInline(marker);
                break;
            case UnitKind.Text when leaf.Kind == BlockKind.Heading:
            {
                int contentStart = unit.Origin + leaf.Lines[0].Start, contentEnd = unit.Origin + leaf.Lines[^1].End;
                if (leaf.IsSetext && level is 1 or 2)
                {
                    int underline = unit.Origin + leaf.Closing.Start;
                    string text = Text.ToString(underline, leaf.Closing.Length);
                    Document.Replace(underline, leaf.Closing.Length, new string(level == 1 ? '=' : '-', Math.Max(3, text.Trim().Length)));
                    break;
                }
                if (level == 0 || leaf.IsSetext)
                {
                    if (unit.LeafEnd > contentEnd) Document.Delete(contentEnd, unit.LeafEnd - contentEnd);
                }
                Document.Replace(unit.LeafStart, contentStart - unit.LeafStart, marker);
                break;
            }
            case UnitKind.Text when leaf.Kind == BlockKind.Paragraph && level > 0:
            {
                var edits = new List<(int, int, string)>();
                int start = unit.Origin + leaf.Lines[0].Start;
                edits.Add((start, start, marker));
                for (int i = 1; i < leaf.Lines.Count; i++) edits.Add((unit.Origin + leaf.Lines[i - 1].End, unit.Origin + leaf.Lines[i].Start, " "));
                Apply(edits);
                break;
            }
        }
    }

    /// <summary>Raises (+1) or lowers (-1) the importance of a heading.</summary>
    public void ShiftHeading(int direction)
    {
        var state = State;
        // Below the sixth level comes the paragraph, and from there a promotion leads back.
        int level = state.HeadingLevel == 0 ? 7 : state.HeadingLevel;
        int next = level - direction;
        if (next < 1 || next > 7 || state.Leaf is not (BlockKind.Heading or BlockKind.Paragraph)) return;
        if (next == 7) SetHeading(state.HeadingLevel);
        else SetHeading(next);
    }

    /// <summary>Removes the special meaning of the current block and keeps its text.</summary>
    public void ToParagraph()
    {
        var unit = Locate(Caret);
        if (unit.Unit.Leaf.Kind == BlockKind.Heading) SetHeading(unit.Unit.Leaf.Level);
        else if (unit.Unit.Kind is UnitKind.Code or UnitKind.Fence && unit.Unit.Leaf.Kind != BlockKind.HtmlBlock)
            Edit(() => UnwrapCode(unit));
        else if (unit.Unit.Containers is [.., { Kind: BlockKind.ListItem } item]) ToggleList(KindOf(item));
        else if (unit.Unit.Containers is [.., { Kind: BlockKind.BlockQuote }]) ToggleQuote();
    }

    // ---- Code, math, HTML and diagrams -------------------------------------------------------------------------

    public void ToggleCodeBlock(string language = "") => ToggleFrame(BlockKind.CodeBlock, "```" + language, "```", language.Length > 0);
    public void ToggleMathBlock() => ToggleFrame(BlockKind.MathBlock, "$$", "$$", true);
    public void ToggleHtmlBlock() => InsertBlock(static prefix => ($"<div>\n{prefix}\n{prefix}</div>", 5));
    public void InsertDiagram(string language) => InsertBlock(prefix => ($"```{language}\n{prefix}\n{prefix}```", 4 + language.Length + prefix.Length));

    private void ToggleFrame(BlockKind kind, string open, string close, bool caretInside)
    {
        var units = SelectedLeaves();
        if (units.Count == 1 && units[0].Unit.Leaf.Kind == kind)
        {
            Edit(() => UnwrapCode(units[0]));
            return;
        }
        if (_sourceMode || units is [{ Unit.Kind: UnitKind.Blank or UnitKind.Rule or UnitKind.TableRow or UnitKind.Code or UnitKind.Fence }])
        {
            InsertBlock(prefix => ($"{open}\n{prefix}\n{prefix}{close}", caretInside ? open.Length + 1 + prefix.Length : open.Length));
            return;
        }
        Edit(() =>
        {
            string prefix = ContinuationPrefix(units[0].Unit.Containers);
            int start = units[0].LeafStart, end = units[^1].LeafEnd;
            int caret = Math.Max(Caret, start) - start;
            Document.Insert(end, $"\n{prefix}{close}");
            Document.Insert(start, $"{open}\n{prefix}");
            return caretInside ? start + open.Length + 1 + prefix.Length + caret : start + open.Length;
        });
    }

    public void InsertRule() => InsertBlock(static _ => ("---", 3), paragraphAfter: true);

    /// <summary>The place where the headings of the document are listed.</summary>
    public void InsertContents() => InsertBlock(static _ => ("[TOC]", 5), paragraphAfter: true);

    public void InsertFrontMatter()
    {
        if (Markdown.Blocks[0].Kind == BlockKind.FrontMatter)
        {
            MoveTo(Markdown.Blocks[0].Children[0].Lines is [var line, ..] ? line.Start : 0);
            return;
        }
        var (open, close) = Settings.FrontMatterType switch
        {
            "+" => ("+++", "+++"),
            ";" => (";;;", ";;;"),
            "{" => ("{", "}"),
            _ => ("---", "---"),
        };
        Edit(() =>
        {
            Document.Insert(0, $"{open}\n\n{close}\n\n");
            return open.Length + 1;
        });
    }

    // ---- Quotes ------------------------------------------------------------------------------------------------

    public void ToggleQuote()
    {
        if (_sourceMode)
        {
            int from = Text.LineOf(_selection.Start), to = Text.LineOf(_selection.End);
            bool quoted = Text.ToString(Text.LineStart(from), Text.LineEnd(from) - Text.LineStart(from)).StartsWith('>');
            Edit(EditKind.Other, () => RewriteLines(from, to, (_, text) =>
                !quoted ? "> " + text : text.StartsWith("> ", StringComparison.Ordinal) ? text[2..] : text.TrimStart('>')));
            return;
        }
        var units = SelectedLeaves();
        var unit = units[0];
        if (Array.FindLast(unit.Unit.Containers, static c => c.Kind == BlockKind.BlockQuote) is { } quote)
        {
            Edit(() => Unwrap(unit, quote, onlyLeaf: false));
            return;
        }
        Quote(units, null);
    }

    public void SetAlert(string? type)
    {
        var unit = Locate(Caret);
        if (Array.FindLast(unit.Unit.Containers, static c => c.Kind == BlockKind.BlockQuote) is not { } quote)
        {
            if (type is not null) Quote(SelectedLeaves(), $"[!{type}]");
            return;
        }
        var alert = GitHubAlert.Detect(Text, unit.Origin, quote);
        Edit(() =>
        {
            string prefix = ContinuationPrefix(unit.Unit.Containers.AsSpan(0, Array.IndexOf(unit.Unit.Containers, quote) + 1));
            if (alert is null)
            {
                int start = unit.Origin + quote.Children.First(static c => c.Kind != BlockKind.Blank).Start;
                string marker = $"[!{type}]\n{prefix}";
                Document.Insert(start, marker);
                return Caret + marker.Length;
            }
            var line = alert.Marker.Lines[0];
            int from = unit.Origin + line.Start;
            if (type is not null && type != alert.Type)
            {
                Document.Replace(from, line.Length, $"[!{type}]");
                return Math.Max(from, Caret + type.Length - alert.Type.Length);
            }
            int next = Math.Min(Text.Length, Text.LineOf(from) + 1 < Text.LineCount ? Text.LineStart(Text.LineOf(from) + 1) : Text.Length);
            Document.Delete(LineStartAt(from), next - LineStartAt(from));
            return Math.Max(LineStartAt(from), Caret - (next - LineStartAt(from)));
        });
    }

    private void Quote(List<UnitRef> units, string? firstLine)
    {
        var containers = units[0].Unit.Containers;
        int origin = units[0].Origin;
        int first = Text.LineOf(units[0].Unit.Kind == UnitKind.Blank ? units[0].Start : units[0].LeafStart);
        int last = Text.LineOf(units[^1].Unit.Kind == UnitKind.Blank ? units[^1].Start : units[^1].LeafEnd);
        string prefix = ContinuationPrefix(containers);
        Edit(EditKind.Other, () => RewriteLines(first, last, (line, text) =>
        {
            int start = Text.LineStart(line);
            int at = PrefixLength(text, start, containers, origin);
            string quoted = text[..at] + (at < text.Length || line == first ? "> " : ">") + text[at..];
            return line == first && firstLine is not null ? $"{text[..at]}> {firstLine}\n{prefix}> {text[at..]}" : quoted;
        }));
    }

    // ---- Lists -------------------------------------------------------------------------------------------------

    private string NewMarker(ListKind kind, int number) => kind switch
    {
        ListKind.Ordered => Padded($"{number}{Settings.OrderDelimiter}"),
        ListKind.Task => Padded(Settings.BulletMarker.ToString()) + "[ ] ",
        _ => Padded(Settings.BulletMarker.ToString()),
    };

    /// <summary>The space behind the marker of a new list, by which nested blocks are indented.</summary>
    private string Padded(string marker) => marker + new string(' ', Settings.ListIndentation == 0 ? Math.Max(1, 4 - marker.Length) : Settings.ListIndentation);

    private static int MarkerWidth(ListKind kind, string marker) => kind == ListKind.Task ? marker.Length - 4 : marker.Length;

    public void ToggleList(ListKind kind)
    {
        if (_sourceMode)
        {
            ToggleSourceList(kind);
            return;
        }
        var units = SelectedLeaves();
        if (Array.FindLast(units[0].Unit.Containers, static c => c.Kind == BlockKind.ListItem) is { } item)
        {
            if (KindOf(item) == kind) RemoveList(units[0], item.Parent!);
            else ConvertList(units[0], item.Parent!, kind);
            return;
        }
        units.RemoveAll(static u => u.Unit.Kind is UnitKind.Rule);
        if (units.Count == 0) return;
        if (units is [{ Unit.Kind: UnitKind.Blank }])
        {
            Edit(() => InsertInline(NewMarker(kind, 1)));
            return;
        }
        WrapInList(units, kind);
    }

    private void ToggleSourceList(ListKind kind)
    {
        int first = Text.LineOf(_selection.Start), last = Text.LineOf(_selection.End), number = 1;
        var marker = new System.Text.RegularExpressions.Regex(@"^(\s*)(?:[-*+] \[[ xX]\] |[-*+] |\d+[.)] )");
        Edit(EditKind.Other, () => RewriteLines(first, last, (_, text) =>
        {
            var match = marker.Match(text);
            string body = text[match.Length..], indent = match.Groups[1].Value;
            string wanted = NewMarker(kind, number++);
            bool same = match.Success && match.Length - indent.Length == wanted.Length && char.IsAsciiDigit(match.Value[indent.Length]) == (kind == ListKind.Ordered);
            return same ? indent + body : indent + wanted + body;
        }));
    }

    private void WrapInList(List<UnitRef> units, ListKind kind)
    {
        var containers = units[0].Unit.Containers;
        int origin = units[0].Origin;
        // Lines at which a selected leaf starts, everything else continues the item above.
        var starts = new HashSet<int>();
        foreach (var unit in units) if (unit.Unit.Kind != UnitKind.Blank) starts.Add(Text.LineOf(unit.LeafStart));
        int first = Text.LineOf(units[0].Unit.Kind == UnitKind.Blank ? units[0].Start : units[0].LeafStart), last = Text.LineOf(units[^1].LeafEnd);
        int number = 1, width = 2;
        bool keepBlank = Settings.PreferLooseListItem;
        Edit(EditKind.Other, () => RewriteLines(first, last, (line, text) =>
        {
            int at = PrefixLength(text, Text.LineStart(line), containers, origin);
            if (string.IsNullOrWhiteSpace(text[at..])) return keepBlank ? text : Removed;
            string body = text[at..];
            if (!starts.Contains(line)) return text[..at] + new string(' ', width) + body;
            string marker = NewMarker(kind, number++);
            width = MarkerWidth(kind, marker);
            return text[..at] + marker + body.TrimStart(' ');
        }));
    }

    private static List<Block> ItemsOf(Block list) => [.. list.Children.Where(static c => c.Kind == BlockKind.ListItem)];

    /// <summary>Rewrites the marker of every item and moves the content behind it by the difference in width.</summary>
    private void ConvertList(UnitRef unit, Block list, ListKind kind)
    {
        int origin = unit.Origin;
        var outer = unit.Unit.Containers[..Array.IndexOf(unit.Unit.Containers, list)];
        var items = ItemsOf(list);
        int first = Text.LineOf(origin + list.Start), last = Text.LineOf(origin + list.End);
        int index = -1, width = 0;
        Edit(EditKind.Other, () => RewriteLines(first, last, (line, text) =>
        {
            int start = Text.LineStart(line);
            int at = PrefixLength(text, start, outer, origin);
            if (index + 1 < items.Count && origin + items[index + 1].Start <= Text.LineEnd(line) && origin + items[index + 1].Start >= start)
            {
                var item = items[++index];
                int content = item.Task != TaskState.None ? origin + item.TaskOffset + 3 - start : origin + item.Marker.End - start;
                content = Math.Min(content, text.Length);
                while (item.Task != TaskState.None && content < text.Length && text[content] == ' ') content++;
                string marker = NewMarker(kind, list.Ordered ? item.ListStart : index + 1);
                width = MarkerWidth(kind, marker);
                return text[..at] + marker + text[content..];
            }
            if (index < 0 || string.IsNullOrWhiteSpace(text[at..])) return text;
            int spaces = 0;
            while (at + spaces < text.Length && spaces < items[index].ContentIndent && text[at + spaces] == ' ') spaces++;
            return spaces < items[index].ContentIndent ? text : text[..at] + new string(' ', width) + text[(at + spaces)..];
        }));
    }

    private void RemoveList(UnitRef unit, Block list)
    {
        int origin = unit.Origin;
        var outer = unit.Unit.Containers[..Array.IndexOf(unit.Unit.Containers, list)];
        var items = ItemsOf(list);
        int first = Text.LineOf(origin + list.Start), last = Text.LineOf(origin + list.End);
        int index = -1;
        string separator = ContinuationPrefix(outer).TrimEnd();
        Edit(EditKind.Other, () => RewriteLines(first, last, (line, text) =>
        {
            int start = Text.LineStart(line);
            int at = PrefixLength(text, start, outer, origin);
            if (index + 1 < items.Count && origin + items[index + 1].Start <= Text.LineEnd(line) && origin + items[index + 1].Start >= start)
            {
                var item = items[++index];
                int content = Math.Min(text.Length, item.Task != TaskState.None ? origin + item.TaskOffset + 3 - start : origin + item.Marker.End - start);
                while (content < text.Length && text[content] == ' ') content++;
                bool separated = index == 0 || IsBlankLine(line - 1, outer);
                return (separated ? string.Empty : separator + "\n") + text[..at] + text[content..];
            }
            if (index < 0) return text;
            int spaces = 0;
            while (at + spaces < text.Length && spaces < items[index].ContentIndent && text[at + spaces] == ' ') spaces++;
            return text[..at] + text[(at + spaces)..];
        }));
    }

    public void ToggleLoose()
    {
        var unit = Locate(Caret);
        if (Array.FindLast(unit.Unit.Containers, static c => c.Kind == BlockKind.List) is not { } list) return;
        int origin = unit.Origin;
        var outer = unit.Unit.Containers[..Array.IndexOf(unit.Unit.Containers, list)];
        string separator = ContinuationPrefix(outer).TrimEnd();
        var itemLines = ItemsOf(list).Skip(1).Select(item => Text.LineOf(origin + item.Start)).ToHashSet();
        var blankLines = new HashSet<int>();
        CollectBlankLines(list, origin, blankLines);
        int first = Text.LineOf(origin + list.Start), last = Text.LineOf(origin + list.End);
        Edit(EditKind.Other, () => RewriteLines(first, last, (line, text) =>
        {
            if (list.Loose) return blankLines.Contains(line) ? Removed : text;
            return itemLines.Contains(line) ? separator + "\n" + text : text;
        }));
    }

    private void CollectBlankLines(Block list, int origin, HashSet<int> into)
    {
        foreach (var child in list.Children)
        {
            if (child.Kind == BlockKind.Blank) into.Add(Text.LineOf(origin + child.Start));
            // Two paragraphs in one item need their blank line, a nested list does not.
            else for (int i = 1; i + 1 < child.Children.Count; i++)
                if (child.Children[i].Kind == BlockKind.Blank && child.Children[i + 1].Kind == BlockKind.List) into.Add(Text.LineOf(origin + child.Children[i].Start));
        }
    }

    /// <summary>Checks or unchecks a task. The caret stays where it is.</summary>
    public void ToggleTask(int origin, Block item)
    {
        if (item.Task == TaskState.None || IsReadOnly) return;
        bool isChecked = item.Task != TaskState.Checked;
        var changed = new SortedDictionary<int, bool> { [item.TaskOffset] = isChecked };
        if (Settings.AutoCheck)
        {
            Descend(item);
            // A task is done when everything below it is.
            for (var inner = item; inner.Parent is { Parent: { Kind: BlockKind.ListItem, Task: not TaskState.None } above } list; inner = above)
            {
                bool all = ItemsOf(list).TrueForAll(i => i.Task == TaskState.None || (changed.TryGetValue(i.TaskOffset, out bool now) ? now : i.Task == TaskState.Checked));
                if (all == (above.Task == TaskState.Checked)) break;
                changed[above.TaskOffset] = all;
            }
        }
        Edit(EditKind.Other, () =>
        {
            ApplyJoined([.. changed.Select(c => (origin + c.Key + 1, origin + c.Key + 2, c.Value ? "x" : " "))]);
            return _selection;
        });

        void Descend(Block above)
        {
            foreach (var list in above.Children)
            {
                if (list.Kind != BlockKind.List) continue;
                foreach (var child in ItemsOf(list))
                {
                    if (child.Task == TaskState.None) continue;
                    if (child.Task == TaskState.Checked != isChecked) changed[child.TaskOffset] = isChecked;
                    Descend(child);
                }
            }
        }
    }

    /// <summary>Tab and Shift+Tab on list items. Returns false when the keys mean something else here.</summary>
    private bool IndentItems(bool backwards)
    {
        var units = SelectedLeaves();
        var first = units[0];
        if (first.Unit.Containers is not [.., { Kind: BlockKind.ListItem } item]) return false;
        bool multiple = units.Count > 1;
        if (!multiple && !_selection.IsEmpty) return false;
        if (first.Unit.Kind is not (UnitKind.Text or UnitKind.Blank)) return false;
        if (!multiple && !backwards && (Caret != first.Start || !IsFirstContent(item, first.Unit.Leaf))) return false;
        var list = item.Parent!;
        var siblings = ItemsOf(list);
        var moved = multiple ? siblings.Where(i => units.Exists(u => u.Unit.Containers.Contains(i))).ToList() : [item];
        if (moved.Count == 0) return false;
        return backwards ? Outdent(first, list, moved) : Indent(first, list, siblings, moved);
    }

    private bool Indent(UnitRef unit, Block list, List<Block> siblings, List<Block> moved)
    {
        int index = siblings.IndexOf(moved[0]);
        // The first item has nothing to become a child of. The key must not insert spaces either.
        if (index == 0) return true;
        int origin = unit.Origin;
        var parent = siblings[index - 1];
        var outer = unit.Unit.Containers[..Array.IndexOf(unit.Unit.Containers, list)];
        string indent = new(' ', parent.ContentIndent);
        int first = Text.LineOf(origin + moved[0].Start), last = Text.LineOf(origin + moved[^1].End);
        // An ordered list inside a paragraph has to start with 1, a list that is already there continues.
        var nested = parent.Children.FindLast(static c => c.Kind != BlockKind.Blank);
        var (style, delimiter) = nested is { Kind: BlockKind.List, Ordered: true } ? (nested.ListStyle, nested.ListDelimiter) : SublistMarker(unit, list);
        int number = nested is { Kind: BlockKind.List, Ordered: true } ? ItemsOf(nested)[^1].ListStart + 1 : 1;
        bool countsUp = list.Ordered && CountsUp(unit, list);
        int following = moved[0].ListStart;
        Edit(EditKind.Other, () =>
        {
            if (countsUp) RenumberAfter(unit, moved[^1], following);
            int at = 0;
            return RewriteLines(first, last, (line, text) =>
            {
                int start = Text.LineStart(line), column = PrefixLength(text, start, outer, origin);
                if (string.IsNullOrWhiteSpace(text[column..]) && line != first) return text;
                if (list.Ordered && at < moved.Count && origin + moved[at].Start >= start && origin + moved[at].Start <= start + text.Length)
                {
                    int marker = origin + moved[at].Marker.Start - start, behind = Math.Min(text.Length, marker + moved[at].Marker.Length);
                    string old = text[marker..behind];
                    var wanted = new ListMarker(number + at, style, delimiter);
                    // The content keeps its column where the new marker leaves enough space for that.
                    string written = wanted.ToString(), body = text[behind..];
                    text = text[..marker] + written + new string(' ', old.EndsWith('\t') ? wanted.SpacesBefore(body) : Math.Max(wanted.SpacesBefore(body), old.Length - written.Length)) + body;
                    at++;
                }
                return text[..column] + indent + text[column..];
            });
        });
        return true;
    }

    /// <summary>Below an outline that starts with "I." every depth has its own style, elsewhere a new list looks like the one around it.</summary>
    private static (ListStyle Style, char Delimiter) SublistMarker(UnitRef unit, Block list)
    {
        int depth = 0;
        Block? root = null;
        foreach (var container in unit.Unit.Containers)
        {
            if (container.Kind != BlockKind.List) continue;
            root ??= container;
            depth++;
            if (container == list) break;
        }
        return root is { Ordered: true, ListStyle: ListStyle.UpperRoman } ? ListMarker.Outline(depth) : (list.ListStyle, list.ListDelimiter);
    }

    private bool Outdent(UnitRef unit, Block list, List<Block> moved)
    {
        if (list.Parent is not { Kind: BlockKind.ListItem } parent) return !_selection.IsEmpty ? false : IsFirstContent(moved[0], unit.Unit.Leaf);
        int origin = unit.Origin;
        var parentList = parent.Parent!;
        var outer = unit.Unit.Containers[..Array.IndexOf(unit.Unit.Containers, parentList)];
        int first = Text.LineOf(origin + moved[0].Start), last = Text.LineOf(origin + moved[^1].End);
        bool countsUp = parentList.Ordered && CountsUp(unit, parentList);
        int number = parent.ListStart;
        bool sameKind = parentList.Ordered == list.Ordered && parentList.ListDelimiter == list.ListDelimiter && parentList.ListStyle == list.ListStyle;
        Edit(EditKind.Other, () =>
        {
            if (countsUp) RenumberAfter(unit, parent, number + 1 + moved.Count);
            int at = 0, shift = 0;
            return RewriteLines(first, last, (line, text) =>
            {
                int start = Text.LineStart(line), column = PrefixLength(text, start, outer, origin);
                int spaces = 0;
                while (spaces < parent.ContentIndent && column + spaces < text.Length && text[column + spaces] == ' ') spaces++;
                if (at < moved.Count && origin + moved[at].Start >= start && origin + moved[at].Start <= start + text.Length)
                {
                    var item = moved[at++];
                    if (sameKind && !parentList.Ordered) return text[..column] + text[(column + spaces)..];
                    int content = Math.Min(text.Length, origin + item.Marker.End - start);
                    var next = new ListMarker(countsUp ? number + at : number, parentList.ListStyle, parentList.ListDelimiter);
                    string marker = parentList.Ordered ? next.ToString() + new string(' ', next.SpacesBefore(text.AsSpan(content))) : $"{parentList.ListDelimiter} ";
                    shift = marker.Length - item.ContentIndent;
                    return text[..column] + marker + text[content..];
                }
                if (string.IsNullOrWhiteSpace(text[column..])) return text[..column];
                string body = text[(column + spaces)..];
                if (shift > 0) body = new string(' ', shift) + body;
                else if (shift < 0) body = body[Math.Min(-shift, body.Length - body.TrimStart(' ').Length)..];
                return text[..column] + body;
            });
        });
        return true;
    }

    // ---- Whole blocks ------------------------------------------------------------------------------------------

    /// <summary>Source range of the outermost block with the caret.</summary>
    public (int Start, int End) OutermostBlock(int offset)
    {
        var unit = Locate(offset);
        var block = unit.Unit.Containers.Length > 0 ? unit.Unit.Containers[0] : unit.Unit.Leaf;
        if (unit.Unit.Kind == UnitKind.Blank && unit.Unit.Containers.Length == 0) return (unit.Start, unit.End);
        return (unit.Origin + block.Start, unit.Origin + block.End);
    }

    public void DuplicateBlock()
    {
        var (start, end) = OutermostBlock(Caret);
        Edit(() =>
        {
            string copy = "\n\n" + Text.ToString(start, end - start);
            Document.Insert(end, copy);
            return Math.Min(Text.Length, Caret + copy.Length);
        });
    }

    public void NewParagraph(bool before = false)
    {
        var (start, end) = OutermostBlock(Caret);
        Edit(() =>
        {
            Document.Insert(before ? start : end, "\n\n");
            return before ? start : end + 2;
        });
    }

    public void DeleteBlock()
    {
        var (start, end) = OutermostBlock(Caret);
        Edit(() =>
        {
            start = RemoveWithSeparator(start, end);
            return Math.Min(start, Text.Length);
        });
    }

    /// <summary>Puts a block in front of another one, or behind the last one.</summary>
    /// <param name="target">Start of a block, or the end of one.</param>
    public void MoveBlock(int offset, int target)
    {
        var (start, end) = OutermostBlock(offset);
        if (IsReadOnly || start == end || target >= start && target <= end) return;
        bool isEnd = target > 0 && OutermostBlock(target).Start != target;
        if (!isEnd && target > end && string.IsNullOrWhiteSpace(Text.ToString(end, target - end))) return;
        Edit(() =>
        {
            string block = Text.ToString(start, end - start), moved = isEnd ? "\n\n" + block : block + "\n\n";
            int at = target;
            if (at < start)
            {
                Document.Insert(at, moved);
                RemoveWithSeparator(start + moved.Length, end + moved.Length, keepsEnd: true);
            }
            else
            {
                int before = Text.Length;
                Document.Insert(at, moved);
                RemoveWithSeparator(start, end);
                at -= before + moved.Length - Text.Length;
            }
            return at + (isEnd ? 2 : 0);
        });
    }

    /// <summary>Deletes a block and the blank line behind it. Returns where it was.</summary>
    /// <param name="keepsEnd">Of the last block, the line break at the end of the file stays and the blank line above goes.</param>
    private int RemoveWithSeparator(int start, int end, bool keepsEnd = false)
    {
        int line = Text.LineOf(end);
        if (keepsEnd && start > 0 && string.IsNullOrWhiteSpace(Text.ToString(end, Text.Length - end)))
        {
            int above = Text.LineOf(start);
            while (above > 0 && IsPlainBlank(above - 1)) above--;
            start = above > 0 ? Text.LineEnd(above - 1) : 0;
        }
        else if (line + 1 < Text.LineCount)
        {
            // The separator goes too, but a paragraph above keeps its distance to what follows.
            int next = line + 1;
            while (next + 1 < Text.LineCount && next < line + 2 && IsPlainBlank(next)) next++;
            end = Text.LineStart(next);
        }
        else if (start > 0)
        {
            int above = Text.LineOf(start);
            while (above > 0 && IsPlainBlank(above - 1)) above--;
            start = above > 0 ? Text.LineEnd(above - 1) : 0;
        }
        Document.Delete(start, end - start);
        return start;
    }

    // ---- Footnotes ---------------------------------------------------------------------------------------------

    /// <summary>Range of the text of a footnote.</summary>
    public (int Start, int End)? FindFootnote(string label)
    {
        int at = 0;
        foreach (var top in Markdown.Blocks)
        {
            foreach (var block in top.Children)
            {
                if (block.Kind != BlockKind.FootnoteDefinition || block.Label != label) continue;
                int start = at + block.Start + Text.ToString(at + block.Start, block.End - block.Start).IndexOf("]:", StringComparison.Ordinal) + 2;
                return (start, at + block.End);
            }
            at += top.Length;
        }
        return null;
    }

    /// <summary>Adds the definition of a footnote at the end of the document, with the caret in it.</summary>
    public void CreateFootnote(string label)
    {
        if (IsReadOnly) return;
        Edit(() =>
        {
            string before = Text.Length == 0 ? "" : Text[Text.Length - 1] == '\n' ? "\n" : "\n\n";
            Document.Insert(Text.Length, $"{before}[^{label}]: ");
            return Text.Length;
        });
    }
}
