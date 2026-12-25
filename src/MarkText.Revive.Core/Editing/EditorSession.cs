using System.Globalization;
using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Editing;

/// <summary>Preferences that change what editing commands write.</summary>
public sealed record EditorSettings
{
    public int TabSize { get; init; } = 4;
    public char BulletMarker { get; init; } = '-';
    public char OrderDelimiter { get; init; } = '.';
    public bool PreferLooseListItem { get; init; } = true;
    public bool AutoCheck { get; init; }

    /// <summary>Spaces behind the marker of a new list, or 0 to fill up to a width of four.</summary>
    public int ListIndentation { get; init; } = 1;
    public bool PreferSetextHeadings { get; init; }
    public string FrontMatterType { get; init; } = "-";
    public bool AutoPairBracket { get; init; } = true;
    public bool AutoPairMarkdown { get; init; } = true;
    public bool AutoPairQuote { get; init; } = true;

    /// <summary>Curly quotes, dashes and ellipses while typing.</summary>
    public bool SmartPunctuation { get; init; }
    public bool SoftBreakAsSpace { get; init; }
    public bool RenderHtml { get; init; } = true;
}

/// <summary>A unit together with where it currently is. Valid until the next change of the document.</summary>
public readonly record struct UnitRef(int Block, int Index, int Origin, EditorUnit Unit)
{
    public int Start => Origin + Unit.Start;
    public int End => Origin + Unit.End;
    public int LeafStart => Origin + Unit.Leaf.Start;
    public int LeafEnd => Origin + Unit.Leaf.End;
    public int Snap(int offset) => Origin + Unit.Snap(offset - Origin);
    public UnitText TextIn(Rope text) => new(text, Origin, Unit);
}

/// <summary>
/// The editor without its view: caret, selection and every editing command. Commands are plain edits of the Markdown
/// source, so text the user did not touch keeps its exact bytes.
/// </summary>
public sealed partial class EditorSession
{
    private bool _sourceMode;
    private Selection _selection;
    private int _selecting;

    public EditorSession(MarkdownDocument markdown, EditorSettings? settings = null)
    {
        Markdown = markdown;
        Settings = settings ?? new EditorSettings();
        Document.SelectionProvider = () => _selection;
        // The parser subscribed first, so blocks are already up to date here.
        Document.Changed += OnDocumentChanged;
        markdown.BlocksChanged += OnBlocksChanged;
        _selection = Selection.At(Normalize(0));
    }

    public MarkdownDocument Markdown { get; }
    public TextDocument Document => Markdown.Document;
    public Rope Text => Document.Text;
    public EditorSettings Settings { get; set; }
    public bool IsReadOnly { get; set; }

    public event EventHandler? SelectionChanged;

    /// <summary>Raw source with one unit per line instead of rendered blocks.</summary>
    public bool SourceMode
    {
        get => _sourceMode;
        set
        {
            if (_sourceMode == value) return;
            _sourceMode = value;
            Select(_selection);
        }
    }

    public Selection Selection => _selection;
    public int Caret => _selection.Active;

    // ---- Units -------------------------------------------------------------------------------------------------

    public EditorUnit[] UnitsOf(int block)
    {
        var top = Markdown.Blocks[block];
        bool first = block == 0, last = block == Markdown.Blocks.Count - 1;
        // Only blank lines look different at the edges of the document.
        int flags = (_sourceMode ? 4 : 0) | (first ? 1 : 0) | (last ? 2 : 0);
        if (top.Units is { } cached && cached.Flags == flags) return cached.Units;
        int start = Markdown.StartOf(block);
        var units = _sourceMode ? UnitBuilder.BuildSource(top, Text, start, last) : UnitBuilder.Build(top, Text, start, first, last);
        if (top.Units is { } old && (old.Flags & 4) == (flags & 4)) CarryViews(old.Units, 0, units, 0, null);
        top.Units = (units, flags);
        if (HasFolds) HideUnits(top, units);
        return units;
    }

    /// <summary>Moves layouts to the units that replace unchanged ones after a reparse.</summary>
    private static void CarryViews(EditorUnit[] from, int fromStart, EditorUnit[] to, int toStart, TextChange? change)
    {
        int f = 0;
        foreach (var unit in to)
        {
            int start = toStart + unit.Start, end = toStart + unit.End;
            bool isEdited = false;
            if (change is { } edit)
            {
                if (start >= edit.Offset + edit.InsertedLength && start > edit.Offset) (start, end) = (start - edit.Delta, end - edit.Delta);
                else if (end >= edit.Offset)
                {
                    end -= edit.Delta;
                    if (start > edit.Offset || end < edit.Offset + edit.RemovedLength) continue;
                    isEdited = true;
                }
            }
            while (f < from.Length && fromStart + from[f].Start < start) f++;
            for (int i = f; i < from.Length && fromStart + from[i].Start == start; i++)
            {
                var old = from[i];
                if (old.Kind != unit.Kind || fromStart + old.End != end || old.Leaf.Kind != unit.Leaf.Kind) continue;
                if (!isEdited) unit.View ??= old.View;
                unit.Replaced ??= old.View ?? old.Replaced;
                break;
            }
        }
    }

    private void OnBlocksChanged(object? sender, BlocksChangedEventArgs e)
    {
        CarryFolds(e);
        var before = new List<EditorUnit>();
        int at = e.Start, mode = _sourceMode ? 4 : 0;
        var shifted = new List<(EditorUnit[] Units, int Start)>();
        foreach (var top in e.Removed)
        {
            if (top.Units is { } units && (units.Flags & 4) == mode) shifted.Add((units.Units, at));
            at += top.Length;
        }
        if (shifted.Count == 0) return;
        int first = e.Index, start = e.Start, next = 0;
        for (int i = 0; i < e.Added.Count && i < 1000; i++)
        {
            var top = e.Added[i];
            if (top.IsPending) break;
            var units = UnitsOf(first + i);
            foreach (var (oldUnits, oldStart) in shifted) CarryViews(oldUnits, oldStart, units, start, e.Change);
            start += top.Length;
            next++;
        }
    }

    private void OnDocumentChanged(object? sender, TextChangedEventArgs e)
    {
        MapClosers(e.Change);
        if (_selecting > 0) return;
        var mapped = new Selection(e.Change.Map(_selection.Anchor), e.Change.Map(_selection.Active));
        _selection = new Selection(Math.Clamp(mapped.Anchor, 0, Text.Length), Math.Clamp(mapped.Active, 0, Text.Length));
    }

    /// <summary>The unit a caret at an offset belongs to.</summary>
    public UnitRef Locate(int offset)
    {
        int block = Markdown.IndexOf(offset);
        int origin = Markdown.StartOf(block);
        var units = UnitsOf(block);
        if (units.Length == 0) return new UnitRef(block, -1, origin, PendingUnit(Markdown.Blocks[block]));
        int relative = offset - origin;
        int low = 0, high = units.Length - 1;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (units[middle].End < relative) low = middle + 1;
            else high = middle;
        }
        while (!units[low].IsEditable && low + 1 < units.Length) low++;
        while (!units[low].IsEditable && low > 0) low--;
        // An invisible blank line is no place to land on when the offset is only near it.
        return new UnitRef(block, low, origin, units[low]);
    }

    private static EditorUnit PendingUnit(TopBlock top) => new(UnitKind.Source, new Block(BlockKind.Paragraph, null, 0), [], 0, top.Length);

    public UnitRef? NextUnit(UnitRef from, bool visibleOnly = true)
    {
        int block = from.Block, index = from.Index + 1;
        while (block < Markdown.Blocks.Count)
        {
            if (visibleOnly && IsHidden(block, out var hidden))
            {
                (block, index) = (hidden.To, 0);
                continue;
            }
            var units = UnitsOf(block);
            for (; index < units.Length; index++)
                if (units[index].IsEditable && (units[index] is { IsShown: true, IsHidden: false } || !visibleOnly))
                    return new UnitRef(block, index, Markdown.StartOf(block), units[index]);
            block++;
            index = 0;
        }
        return null;
    }

    public UnitRef? PreviousUnit(UnitRef from, bool visibleOnly = true)
    {
        int block = from.Block, index = from.Index - 1;
        while (true)
        {
            if (visibleOnly && IsHidden(block, out var hidden)) (block, index) = (hidden.From - 1, UnitsOf(hidden.From - 1).Length - 1);
            var units = UnitsOf(block);
            for (; index >= 0; index--)
                if (units[index].IsEditable && (units[index] is { IsShown: true, IsHidden: false } || !visibleOnly))
                    return new UnitRef(block, index, Markdown.StartOf(block), units[index]);
            if (--block < 0) return null;
            index = UnitsOf(block).Length - 1;
        }
    }

    // ---- Selection ---------------------------------------------------------------------------------------------

    /// <summary>Closest caret position that is not inside a container prefix or hidden block syntax.</summary>
    public int Normalize(int offset)
    {
        offset = Math.Clamp(offset, 0, Text.Length);
        return Locate(offset).Snap(offset);
    }

    public void Select(Selection selection)
    {
        int active = Normalize(selection.Active);
        int anchor = selection.IsEmpty ? active : Normalize(selection.Anchor);
        SetRaw(new Selection(anchor, active));
    }

    public void Select(int anchor, int active) => Select(new Selection(anchor, active));

    public void MoveTo(int offset, bool extend = false) => Select(new Selection(extend ? _selection.Anchor : offset, offset));

    private void SetRaw(Selection selection)
    {
        bool changed = _selection != selection;
        _selection = selection;
        // "Select all" is no wish to see everything.
        if (selection.Length < Text.Length || selection.IsEmpty) Reveal(selection.Active);
        if (changed)
        {
            Document.SealUndoAfterMove();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string SelectedText => Text.ToString(_selection.Start, _selection.Length);

    public void SelectAll()
    {
        // A first Ctrl+A inside a code block or a table cell selects that part only, as in the original editor.
        var unit = Locate(Caret);
        if (!_sourceMode && LeafRange(unit) is var (start, end) && (_selection.Start > start || _selection.End < end) &&
            unit.Unit.Kind is UnitKind.Code or UnitKind.TableRow && _selection.Start >= start && _selection.End <= end)
        {
            Select(start, end);
            return;
        }
        Select(0, Text.Length);
    }

    /// <summary>First and last caret position of the leaf block that owns a unit. Table cells stand for themselves.</summary>
    public (int Start, int End) LeafRange(UnitRef unit)
    {
        var leaf = unit.Unit.Leaf;
        if (unit.Unit.Kind == UnitKind.TableRow)
        {
            int cell = CellAt(unit, Caret);
            var segment = unit.Unit.Row.Cells[cell];
            return (unit.Origin + segment.Start, unit.Origin + segment.End);
        }
        if (unit.Unit.Kind == UnitKind.Code && leaf.Lines.Count > 0) return (unit.Origin + leaf.Lines[0].Start, unit.Origin + leaf.Lines[^1].End);
        if (unit.Unit.Kind == UnitKind.Text && leaf.Lines.Count > 0 && !(leaf.Kind == BlockKind.Heading && !leaf.IsSetext))
            return (unit.Origin + leaf.Lines[0].Start, unit.Origin + leaf.Lines[^1].End);
        return (unit.Start, unit.End);
    }

    public static int CellAt(UnitRef row, int offset)
    {
        var cells = row.Unit.Row.Cells;
        for (int i = 0; i < cells.Length - 1; i++)
            if (offset - row.Origin < cells[i + 1].Start && (offset - row.Origin <= cells[i].End || offset - row.Origin - cells[i].End <= cells[i + 1].Start - (offset - row.Origin)))
                return i;
        return cells.Length - 1;
    }

    // ---- Projection and horizontal movement --------------------------------------------------------------------

    public ProjectionOptions ProjectionOptions => new(Settings.SoftBreakAsSpace, false, Settings.RenderHtml);

    /// <summary>Source range of the text the caret moves through: the unit, or one cell of a table row.</summary>
    public (UnitText Text, int From, bool IsCell) CaretText(UnitRef unit, int offset)
    {
        if (unit.Unit.Kind != UnitKind.TableRow) return (unit.TextIn(Text), unit.Origin, false);
        return (new UnitText(Text, unit.Origin, [CellSegment(unit, CellAt(unit, offset), offset)]), unit.Origin, true);
    }

    /// <summary>A cell, extended over spaces that were just typed at its end and are not content yet.</summary>
    public static Segment CellSegment(UnitRef row, int cell, int caret)
    {
        var segment = row.Unit.Row.Cells[cell];
        int limit = cell + 1 < row.Unit.Row.Cells.Length ? row.Unit.Row.Cells[cell + 1].Start - 2 : row.Unit.Row.Line.End;
        int relative = caret - row.Origin;
        return relative > segment.End && relative <= limit ? new Segment(segment.Start, relative - segment.Start) : segment;
    }

    public Projection Project(UnitRef unit, UnitText text, int caretA, int caretB)
    {
        var leaf = unit.Unit.Leaf;
        string source = text.Text;
        switch (unit.Unit.Kind)
        {
            case UnitKind.Text when leaf.Kind == BlockKind.LinkDefinition:
                return Projection.Plain(source, InlineStyle.Definition);
            case UnitKind.Text when leaf is { Kind: BlockKind.Heading, IsSetext: false }:
            {
                int contentStart = Math.Min(leaf.Lines[0].Start - leaf.Marker.Start, source.Length);
                int contentEnd = Math.Clamp(leaf.Lines[0].End - leaf.Marker.Start, contentStart, source.Length);
                var nodes = InlineParser.ParseRange(source, contentStart, contentEnd, Markdown.Options, Markdown.Links);
                return Projection.Inline(source, nodes, contentStart, contentEnd, caretA, caretB, ProjectionOptions);
            }
            case UnitKind.Text or UnitKind.TableRow:
                return Projection.Inline(source, InlineParser.Parse(source, Markdown.Options, Markdown.Links), 0, source.Length,
                    caretA, caretB, ProjectionOptions with { IsTableCell = unit.Unit.Kind == UnitKind.TableRow });
            default:
                return Projection.Plain(source);
        }
    }

    public void MoveHorizontally(int direction, bool byWord, bool extend)
    {
        if (!extend && !_selection.IsEmpty)
        {
            MoveTo(direction < 0 ? _selection.Start : _selection.End);
            return;
        }
        MoveTo(StepFrom(Caret, direction, byWord), extend);
    }

    /// <summary>Next caret position to the left or right, in reading order, as the reader sees the text.</summary>
    public int StepFrom(int offset, int direction, bool byWord)
    {
        var unit = Locate(offset);
        var (text, origin, isCell) = CaretText(unit, offset);
        int index = text.FromSource(offset - origin);
        var projection = Project(unit, text, index, -1);
        int display = projection.ToDisplay(index);
        if (direction > 0)
        {
            for (int at = display; at < projection.Display.Length;)
            {
                at = byWord ? NextWord(projection.Display, at) : NextGrapheme(projection.Display, at);
                int low = projection.ToSource(at).Low;
                if (low <= index) low = projection.ToSource(at).High;
                if (low > index) return origin + text.ToSource(low);
            }
            if (index < text.Text.Length && !isCell && unit.Unit.Kind == UnitKind.Text) return origin + text.ToSource(text.Text.Length);
            if (isCell && CellAt(unit, offset) + 1 < unit.Unit.Row.Cells.Length)
                return origin + unit.Unit.Row.Cells[CellAt(unit, offset) + 1].Start;
            if (NextUnit(unit) is not { } next) return offset;
            // Text units of one long paragraph share their border, so the caret has to step over it.
            return next.Start == offset ? StepFrom(next.Start + 1, -1, false) is var back && back > offset ? back : next.Start + 1 : next.Start;
        }
        for (int at = display; at > 0;)
        {
            at = byWord ? PreviousWord(projection.Display, at) : PreviousGrapheme(projection.Display, at);
            int high = projection.ToSource(at).High;
            if (high >= index) high = projection.ToSource(at).Low;
            if (high < index) return origin + text.ToSource(high);
        }
        if (index > 0 && !isCell && unit.Unit.Kind == UnitKind.Text) return origin + text.ToSource(0);
        if (isCell && CellAt(unit, offset) > 0) return origin + unit.Unit.Row.Cells[CellAt(unit, offset) - 1].End;
        if (PreviousUnit(unit) is not { } previous) return offset;
        return previous.End == offset ? Math.Max(previous.Start, offset - 1) : previous.End;
    }

    public static int NextGrapheme(string text, int index)
    {
        if (index >= text.Length) return text.Length;
        // TrueType fonts and the parser treat "\r\n" as two characters, the caret must not.
        return index + StringInfo.GetNextTextElementLength(text.AsSpan(index));
    }

    public static int PreviousGrapheme(string text, int index)
    {
        if (index <= 0) return 0;
        // Clusters longer than this window do not occur in practice.
        int from = Math.Max(0, index - 64);
        if (from > 0 && char.IsLowSurrogate(text[from])) from--;
        int at = from, previous = from;
        while (at < index)
        {
            previous = at;
            at += StringInfo.GetNextTextElementLength(text.AsSpan(at));
        }
        return previous;
    }

    private enum CharClass { Space, Word, Ideograph, Other }

    private static CharClass Classify(char c) =>
        char.IsWhiteSpace(c) ? CharClass.Space
        : c is >= '\u2E80' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF' or >= '\uAC00' and <= '\uD7AF' or >= '\uD840' and <= '\uDFFF'
            ? CharClass.Ideograph
        : char.IsLetterOrDigit(c) || c == '_' || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark ? CharClass.Word
        : CharClass.Other;

    public static int NextWord(string text, int index)
    {
        if (index >= text.Length) return text.Length;
        var kind = Classify(text[index]);
        while (index < text.Length && Classify(text[index]) == kind && text[index] != '\n') index++;
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            if (text[index++] == '\n') break;
        return index;
    }

    public static int PreviousWord(string text, int index)
    {
        while (index > 0 && char.IsWhiteSpace(text[index - 1])) index--;
        if (index == 0) return 0;
        var kind = Classify(text[index - 1]);
        while (index > 0 && Classify(text[index - 1]) == kind) index--;
        return index;
    }

    /// <summary>Word around an offset, for double click, spell checking and word commands.</summary>
    public (int Start, int End) WordAt(int offset)
    {
        var unit = Locate(offset);
        var (text, origin, _) = CaretText(unit, offset);
        string s = text.Text;
        int index = text.FromSource(offset - origin);
        if (s.Length == 0) return (offset, offset);
        int probe = index < s.Length && Classify(s[index]) is CharClass.Word or CharClass.Ideograph || index == 0 ? index : index - 1;
        probe = Math.Min(probe, s.Length - 1);
        var kind = Classify(s[probe]);
        int start = probe, end = probe + 1;
        while (start > 0 && Classify(s[start - 1]) == kind && s[start - 1] != '\n') start--;
        while (end < s.Length && Classify(s[end]) == kind && s[end] != '\n') end++;
        return (origin + text.ToSource(start), origin + text.ToSource(end));
    }

    // ---- Undo --------------------------------------------------------------------------------------------------

    public bool Undo() => Restore(Document.Undo);
    public bool Redo() => Restore(Document.Redo);

    private bool Restore(Func<Selection?> step)
    {
        if (IsReadOnly) return false;
        _selecting++;
        Selection? selection;
        try { selection = step(); }
        finally { _selecting--; }
        if (selection is not { } restored) return false;
        Select(restored);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    // ---- Edits -------------------------------------------------------------------------------------------------

    /// <summary>Runs edits as one undo step. The caret the action returns becomes the selection.</summary>
    /// <param name="mapSelection">The selection follows the text while the action edits, instead of being set by it.</param>
    private void Edit(EditKind kind, Func<Selection> action, bool mapSelection = false)
    {
        if (IsReadOnly) return;
        using (Document.Group(kind))
        {
            if (mapSelection)
            {
                action();
                _selection = new Selection(Normalize(_selection.Anchor), Normalize(_selection.Active));
            }
            else
            {
                _selecting++;
                Selection result;
                try { result = action(); }
                finally { _selecting--; }
                int active = Normalize(result.Active);
                _selection = new Selection(result.IsEmpty ? active : Normalize(result.Anchor), active);
            }
        }
        Reveal(_selection.Active);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Edit(Func<int> action) => Edit(EditKind.Other, () => Selection.At(action()));

    /// <summary>Applies replacements given in ascending order of the text before the first of them.</summary>
    private void Apply(List<(int Start, int End, string Text)> edits)
    {
        for (int i = edits.Count - 1; i >= 0; i--) Document.Replace(edits[i].Start, edits[i].End - edits[i].Start, edits[i].Text);
    }

    /// <summary>Replaces a range as one undo step, for search, spell checking and similar callers.</summary>
    public void ReplaceRange(int start, int end, string text, bool select = false) =>
        Edit(EditKind.Other, () =>
        {
            Document.Replace(start, end - start, text);
            return select ? new Selection(start, start + text.Length) : Selection.At(start + text.Length);
        });

    /// <summary>Applies many replacements, given in ascending order, as one undo step.</summary>
    public void ReplaceRanges(IReadOnlyList<(int Start, int End, string Text)> edits)
    {
        if (edits.Count == 0) return;
        Edit(EditKind.Other, () =>
        {
            int caret = MapThrough(edits, Caret, after: true);
            ApplyJoined([.. edits]);
            return Selection.At(Math.Clamp(caret, 0, Text.Length));
        });
    }

    /// <summary>Where an offset ends up once a list of ascending edits is applied.</summary>
    /// <param name="after">Text inserted exactly at the offset goes in front of it.</param>
    private static int MapThrough(IReadOnlyList<(int Start, int End, string Text)> edits, int offset, bool after)
    {
        int delta = 0;
        foreach (var (start, end, text) in edits)
        {
            if (start > offset || start == offset && end == start && !after) break;
            if (end <= offset) delta += text.Length - (end - start);
            else return start + delta + Math.Min(text.Length, offset - start);
        }
        return offset + delta;
    }
}
