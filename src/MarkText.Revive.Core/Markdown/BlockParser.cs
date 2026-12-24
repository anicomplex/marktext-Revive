using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Markdown;

/// <summary>
/// Line-oriented CommonMark/GFM block parser that yields one <see cref="TopBlock"/> at a time and records offsets, not text.
/// A top-level block always starts with no open containers, so parsing from its first character gives the same result
/// whatever precedes it. Incremental updates rely on that.
/// </summary>
public sealed class BlockParser
{
    private enum Match { Yes, No, LineDone }
    private enum Start { None, Container, Leaf, LineDone, Stop }

    private readonly LineSource _src;
    private readonly MarkdownOptions _options;
    private readonly List<(Block Block, Block? Quote)> _blanks = [];

    private Block _doc = null!;
    private Block _tip = null!;
    private int _base;
    private bool _allMatched;
    private Block? _itemStartedHere;

    // Cursor inside the current line. Indices address _src.Buffer.
    private int _pos, _column, _next, _nextColumn, _indent;
    private bool _blank, _partialTab;

    public BlockParser(Rope text, MarkdownOptions options, int position = 0)
    {
        _src = new LineSource(text);
        _options = options;
        Position = position;
    }

    /// <summary>Offset of the next unparsed character. Always the start of a top-level block, or the end of the text.</summary>
    public int Position { get; private set; }

    private bool Indented => _indent >= 4;
    private char[] Buffer => _src.Buffer;
    private int LineEnd => _src.End;

    private char Peek(int index) => index < _src.End ? _src.Buffer[index] : '\0';

    private int Relative(int bufferIndex) => _src.Offset - _base + (bufferIndex - _src.Start);

    private static bool IsSpaceOrTab(char c) => c is ' ' or '\t';

    public static List<TopBlock> ParseAll(Rope text, MarkdownOptions options)
    {
        var parser = new BlockParser(text, options);
        var blocks = new List<TopBlock>();
        while (parser.Next() is { } block) blocks.Add(block);
        if (blocks.Count == 0) blocks.Add(EmptyDocument());
        return blocks;
    }

    internal static TopBlock EmptyDocument()
    {
        var blank = new Block(BlockKind.Blank, null, 0) { Open = false };
        blank.Lines.Add(new Segment(0, 0));
        return new TopBlock(0, 0, [blank], null);
    }

    public TopBlock? Next()
    {
        int length = _src.Text.Length;
        if (Position >= length) return null;

        _base = Position;
        _doc = new Block(BlockKind.Document, null, 0);
        _tip = _doc;
        _blanks.Clear();
        int lineBreaks = 0;

        if (_base == 0 && _options.FrontMatter && TryFrontMatter(out int frontLines))
        {
            lineBreaks += frontLines;
        }

        while (_src.Read(Position))
        {
            if (!ProcessLine()) break;
            Position = _src.NextOffset;
            if (_src.HasTerminator)
            {
                lineBreaks++;
                if (Position == length)
                {
                    // The empty line after the final terminator exists for the caret, so it belongs to the last block.
                    AddFinalEmptyLine();
                }
            }
        }

        while (_tip != _doc) Close(_tip);
        FlushBlanks(_doc);

        List<LinkDefinition>? definitions = null;
        foreach (var child in _doc.Children) CollectDefinitions(child, ref definitions);
        return new TopBlock(Position - _base, lineBreaks, [.. _doc.Children], definitions);
    }

    private static void CollectDefinitions(Block block, ref List<LinkDefinition>? into)
    {
        if (block.Definitions is { } found) (into ??= []).AddRange(found);
        foreach (var child in block.Children) CollectDefinitions(child, ref into);
    }

    private void AddFinalEmptyLine()
    {
        var container = _tip;
        while (container.Kind is not (BlockKind.Document or BlockKind.CodeBlock or BlockKind.MathBlock)) container = container.Parent!;
        // An unclosed fence at the end of the file owns the empty line, so the caret stays inside the code block.
        if (container.Kind != BlockKind.Document && !container.IsClosed && container.IsFenced && container.Parent!.Kind == BlockKind.Document)
        {
            container.Lines.Add(new Segment(Position - _base, 0));
            container.HasCaretLine = true;
            return;
        }
        var blank = new Block(BlockKind.Blank, null, Position - _base) { End = Position - _base, Open = false };
        blank.Lines.Add(new Segment(Position - _base, 0));
        _blanks.Add((blank, null));
    }

    // ---- Cursor ------------------------------------------------------------------------------------------------

    private void FindNextNonspace()
    {
        var buffer = Buffer;
        int i = _pos, column = _column, end = LineEnd;
        while (i < end)
        {
            char c = buffer[i];
            if (c == ' ') { i++; column++; }
            else if (c == '\t') { i++; column += 4 - column % 4; }
            else break;
        }
        _blank = i >= end;
        _next = i;
        _nextColumn = column;
        _indent = column - _column;
    }

    private void AdvanceNextNonspace()
    {
        _pos = _next;
        _column = _nextColumn;
        _partialTab = false;
    }

    private void Advance(int count, bool columns = false)
    {
        while (count > 0 && _pos < LineEnd)
        {
            if (Buffer[_pos] == '\t')
            {
                int toTab = 4 - _column % 4;
                if (columns)
                {
                    _partialTab = toTab > count;
                    int step = Math.Min(count, toTab);
                    _column += step;
                    if (!_partialTab) _pos++;
                    count -= step;
                }
                else
                {
                    _partialTab = false;
                    _column += toTab;
                    _pos++;
                    count--;
                }
            }
            else
            {
                _partialTab = false;
                _pos++;
                _column++;
                count--;
            }
        }
    }

    // ---- Tree --------------------------------------------------------------------------------------------------

    private static bool CanContain(BlockKind parent, BlockKind child) => parent switch
    {
        BlockKind.Document or BlockKind.BlockQuote or BlockKind.ListItem or BlockKind.FootnoteDefinition => child != BlockKind.ListItem,
        BlockKind.List => child == BlockKind.ListItem,
        _ => false,
    };

    private static bool AcceptsLines(BlockKind kind) =>
        kind is BlockKind.Paragraph or BlockKind.CodeBlock or BlockKind.HtmlBlock or BlockKind.MathBlock or BlockKind.Table;

    /// <summary>Returns null when the new block would be a second top-level block, which means the current one is complete.</summary>
    private Block? AddChild(BlockKind kind, Block container, int bufferIndex)
    {
        var parent = container;
        while (!CanContain(parent.Kind, kind)) parent = parent.Parent!;
        if (parent == _doc && (_doc.Children.Count > 0 || _blanks.Count > 0)) return null;
        while (_tip != parent) Close(_tip);
        FlushBlanks(parent);
        var child = new Block(kind, parent, Relative(bufferIndex));
        parent.Children.Add(child);
        _tip = child;
        return child;
    }

    private void FlushBlanks(Block parent)
    {
        if (_blanks.Count == 0) return;
        foreach (var (blank, quote) in _blanks)
        {
            // "> " lines after a quote closed stay inside that quote. Every other gap belongs to the parent of what follows.
            var owner = quote is { Open: false } ? quote : parent;
            blank.Parent = owner;
            owner.Children.Add(blank);
            if (owner.Kind == BlockKind.BlockQuote) owner.End = Math.Max(owner.End, blank.End);
        }
        _blanks.Clear();
    }

    private void Close(Block block)
    {
        block.Open = false;
        _tip = block.Parent!;
        switch (block.Kind)
        {
            case BlockKind.Paragraph:
                CloseParagraph(block);
                break;
            case BlockKind.CodeBlock when !block.IsFenced:
                CloseIndentedCode(block);
                break;
            case BlockKind.CodeBlock or BlockKind.MathBlock:
                block.End = block.IsClosed ? block.Closing.End
                    : block.Lines.Count > 0 ? block.Lines[^1].End : block.Marker.End;
                break;
            case BlockKind.HtmlBlock:
                TrimTrailingBlankLines(block);
                block.End = block.Lines[^1].End;
                break;
            case BlockKind.Heading:
                break;
            case BlockKind.Table:
                block.End = block.Rows![^1].Line.End > block.DelimiterRow.End ? block.Rows[^1].Line.End : block.DelimiterRow.End;
                break;
            case BlockKind.ListItem:
                if (!block.HasContentChild) AddEmptyParagraph(block);
                block.End = LastContentEnd(block, block.Marker.End);
                break;
            case BlockKind.List:
                CloseList(block);
                break;
            case BlockKind.FootnoteDefinition:
                if (!block.HasContentChild) AddEmptyParagraph(block);
                block.End = LastContentEnd(block, block.Marker.End);
                break;
            case BlockKind.BlockQuote:
                block.End = LastContentEnd(block, block.Start + 1);
                break;
        }
    }

    private static int LastContentEnd(Block block, int fallback)
    {
        for (int i = block.Children.Count - 1; i >= 0; i--)
            if (block.Children[i].Kind != BlockKind.Blank) return block.Children[i].End;
        return fallback;
    }

    private static void AddEmptyParagraph(Block parent)
    {
        int at = parent.Marker.End;
        if (parent.Task != TaskState.None) at = Math.Max(at, parent.TaskOffset + 4);
        var paragraph = new Block(BlockKind.Paragraph, parent, at) { End = at, Open = false };
        paragraph.Lines.Add(new Segment(at, 0));
        parent.Children.Insert(0, paragraph);
    }

    private static void CloseList(Block list)
    {
        bool loose = false;
        int index = 0;
        for (int i = 0; i < list.Children.Count; i++)
        {
            var item = list.Children[i];
            if (item.Kind == BlockKind.Blank)
            {
                if (i + 1 < list.Children.Count) loose = true;
                continue;
            }
            item.Index = index++;
            for (int j = 1; j < item.Children.Count - 1 && !loose; j++)
                if (item.Children[j].Kind == BlockKind.Blank) loose = true;
        }
        list.Loose = loose;
        list.End = LastContentEnd(list, list.Start);
    }

    private void TrimTrailingBlankLines(Block block)
    {
        while (block.Lines.Count > 1 && IsBlank(block.Lines[^1])) block.Lines.RemoveAt(block.Lines.Count - 1);
    }

    private bool IsBlank(Segment segment)
    {
        for (int i = 0; i < segment.Length; i++)
            if (!char.IsWhiteSpace(_src.Text[_base + segment.Start + i])) return false;
        return true;
    }

    private void CloseIndentedCode(Block block)
    {
        Block? quote = block.Parent;
        while (quote is not null && quote.Kind != BlockKind.BlockQuote) quote = quote.Parent;
        int keep = block.Lines.Count;
        while (keep > 1 && IsBlank(block.Lines[keep - 1])) keep--;
        for (int i = keep; i < block.Lines.Count; i++)
        {
            var blank = new Block(BlockKind.Blank, null, LineStartOf(block.Lines[i].Start)) { End = block.Lines[i].End, Open = false };
            blank.Lines.Add(block.Lines[i]);
            _blanks.Insert(i - keep, (blank, quote));
        }
        block.Lines.RemoveRange(keep, block.Lines.Count - keep);
        block.End = block.Lines[^1].End;
    }

    private int LineStartOf(int relative)
    {
        while (relative > 0 && CharAt(relative - 1) != '\n') relative--;
        return relative;
    }

    private void CloseParagraph(Block block)
    {
        block.End = block.Lines[^1].End;
        var parent = block.Parent!;
        if (parent.Kind == BlockKind.ListItem && parent.Children[0] == block) DetectTask(parent, block);
        if (block.Lines[0].Length > 0 && CharAt(block.Lines[0].Start) == '[') SplitDefinitions(block);
    }

    private char CharAt(int relative) => _src.Text[_base + relative];

    private void DetectTask(Block item, Block paragraph)
    {
        var line = paragraph.Lines[0];
        if (line.Length < 3 || CharAt(line.Start) != '[' || CharAt(line.Start + 2) != ']') return;
        char mark = CharAt(line.Start + 1);
        if (mark is not (' ' or 'x' or 'X')) return;
        if (line.Length > 3 && !IsSpaceOrTab(CharAt(line.Start + 3))) return;
        item.Task = mark == ' ' ? TaskState.Unchecked : TaskState.Checked;
        item.TaskOffset = line.Start;
        int skip = Math.Min(4, line.Length);
        paragraph.Lines[0] = new Segment(line.Start + skip, line.Length - skip);
        paragraph.Start = line.Start + skip;
    }

    /// <summary>Moves leading link reference definitions of a paragraph into their own block.</summary>
    private void SplitDefinitions(Block paragraph)
    {
        string text = Compose(paragraph.Lines);
        int position = 0;
        List<LinkDefinition>? found = null;
        while (position < text.Length && text[position] == '[')
        {
            int consumed = LinkSyntax.ParseDefinition(text, position, out var definition);
            if (consumed == 0) break;
            (found ??= []).Add(definition!);
            position += consumed;
        }
        if (found is null) return;

        int lines = position >= text.Length ? paragraph.Lines.Count : text.AsSpan(0, position).Count('\n');
        if (lines == paragraph.Lines.Count)
        {
            paragraph.Kind = BlockKind.LinkDefinition;
            paragraph.Definitions = found;
            return;
        }
        var parent = paragraph.Parent!;
        var block = new Block(BlockKind.LinkDefinition, parent, paragraph.Start) { Open = false, Definitions = found };
        block.Lines.AddRange(paragraph.Lines.GetRange(0, lines));
        block.End = block.Lines[^1].End;
        parent.Children.Insert(parent.Children.IndexOf(paragraph), block);
        paragraph.Lines.RemoveRange(0, lines);
        paragraph.Start = paragraph.Lines[0].Start;
    }

    private string Compose(List<Segment> lines)
    {
        int length = lines.Count - 1;
        foreach (var line in lines) length += line.Length;
        return string.Create(length, (this, lines), static (span, state) =>
        {
            var (self, lines) = state;
            int at = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0) span[at++] = '\n';
                self._src.Text.CopyTo(self._base + lines[i].Start, span.Slice(at, lines[i].Length));
                at += lines[i].Length;
            }
        });
    }

    // ---- Lines -------------------------------------------------------------------------------------------------

    /// <summary>Returns false, leaving the tree untouched, when the line starts a new top-level block.</summary>
    private bool ProcessLine()
    {
        _pos = _src.Start;
        _column = 0;
        _partialTab = false;
        _itemStartedHere = null;

        var container = _doc;
        _allMatched = true;
        while (container.LastOpenChild is { } child)
        {
            FindNextNonspace();
            var match = Continue(child);
            if (match == Match.LineDone) return true;
            if (match == Match.No)
            {
                _allMatched = false;
                break;
            }
            container = child;
        }

        bool leaf = container.Kind != BlockKind.Paragraph && container.Kind != BlockKind.Table && AcceptsLines(container.Kind);
        if (!leaf)
        {
            while (true)
            {
                FindNextNonspace();
                var start = TryStart(ref container);
                if (start == Start.Stop) return false;
                if (start == Start.LineDone) return true;
                if (start == Start.Container) continue;
                if (start == Start.None) AdvanceNextNonspace();
                else leaf = true;
                break;
            }
        }
        else
        {
            FindNextNonspace();
        }

        if (!_allMatched && !_blank && !leaf && _tip.Kind == BlockKind.Paragraph)
        {
            AddLine(_tip);
            return true;
        }

        if (_blank && !AcceptsLines(container.Kind))
        {
            while (_tip != container) Close(_tip);
            if (_itemStartedHere != container) RecordBlank(container);
            return true;
        }

        if (AcceptsLines(container.Kind))
        {
            while (_tip != container) Close(_tip);
            if (container.Kind == BlockKind.Table) AddRow(container);
            else AddLine(container);
            if (container.Kind == BlockKind.HtmlBlock && container.HtmlType <= 5 &&
                HtmlSyntax.EndsBlock(container.HtmlType, Buffer.AsSpan(_src.Start, LineEnd - _src.Start)))
            {
                Close(container);
            }
            return true;
        }

        if (_pos < LineEnd && !_blank)
        {
            var paragraph = AddChild(BlockKind.Paragraph, container, _pos);
            if (paragraph is null) return false;
            AddLine(paragraph);
        }
        return true;
    }

    private void RecordBlank(Block container)
    {
        var quote = container;
        while (quote is not null && quote.Kind != BlockKind.BlockQuote) quote = quote.Parent;
        int start = Relative(_src.Start), at = Relative(_pos), end = Relative(LineEnd);
        var blank = new Block(BlockKind.Blank, null, start) { End = end, Open = false };
        blank.Lines.Add(new Segment(at, end - at));
        _blanks.Add((blank, quote));
    }

    private void AddLine(Block block)
    {
        byte pad = 0;
        int from = _pos;
        if (_partialTab)
        {
            pad = (byte)(4 - _column % 4);
            from++;
        }
        block.Lines.Add(new Segment(Relative(from), LineEnd - from, pad));
    }

    private Match Continue(Block block)
    {
        switch (block.Kind)
        {
            case BlockKind.List:
                return Match.Yes;

            case BlockKind.BlockQuote when block.IsFenced:
                if (_next != _src.Start || !IsQuoteFence()) return Match.Yes;
                while (_tip != block) Close(_tip);
                block.Closing = new Segment(Relative(_next), LineEnd - _next);
                block.End = Relative(LineEnd);
                block.IsClosed = true;
                Close(block);
                return Match.LineDone;

            case BlockKind.BlockQuote:
                if (Indented || Peek(_next) != '>') return Match.No;
                AdvanceNextNonspace();
                Advance(1);
                if (IsSpaceOrTab(Peek(_pos))) Advance(1, columns: true);
                return Match.Yes;

            case BlockKind.ListItem:
                if (_blank)
                {
                    if (!block.HasContentChild) return Match.No;
                    AdvanceNextNonspace();
                    return Match.Yes;
                }
                if (_indent < block.MarkerOffset + block.Padding) return Match.No;
                Advance(block.MarkerOffset + block.Padding, columns: true);
                return Match.Yes;

            case BlockKind.FootnoteDefinition:
                if (_blank)
                {
                    AdvanceNextNonspace();
                    return Match.Yes;
                }
                if (!Indented) return Match.No;
                Advance(4, columns: true);
                return Match.Yes;

            case BlockKind.CodeBlock when block.IsFenced:
                if (_indent <= 3 && Peek(_next) == block.FenceChar && IsClosingFence(block))
                {
                    block.Closing = new Segment(Relative(_next), LineEnd - _next);
                    block.IsClosed = true;
                    Close(block);
                    return Match.LineDone;
                }
                SkipFenceIndent(block);
                return Match.Yes;

            case BlockKind.CodeBlock:
                if (Indented) Advance(4, columns: true);
                else if (_blank) AdvanceNextNonspace();
                else return Match.No;
                return Match.Yes;

            case BlockKind.MathBlock:
                if (_indent <= 3 && IsMathDelimiter(block.FenceChar, closing: true))
                {
                    block.Closing = new Segment(Relative(_next), LineEnd - _next);
                    block.IsClosed = true;
                    Close(block);
                    return Match.LineDone;
                }
                SkipFenceIndent(block);
                return Match.Yes;

            case BlockKind.HtmlBlock:
                return _blank && block.HtmlType >= 6 ? Match.No : Match.Yes;

            case BlockKind.Paragraph or BlockKind.Table:
                return _blank ? Match.No : Match.Yes;

            default:
                return Match.No;
        }
    }

    private void SkipFenceIndent(Block block)
    {
        for (int i = block.FenceOffset; i > 0 && IsSpaceOrTab(Peek(_pos)); i--) Advance(1, columns: true);
    }

    private bool IsClosingFence(Block block)
    {
        int i = _next;
        while (Peek(i) == block.FenceChar) i++;
        if (i - _next < block.FenceLength) return false;
        while (i < LineEnd && IsSpaceOrTab(Buffer[i])) i++;
        return i == LineEnd;
    }

    // '$' is "$$"; '[' is "\[" and "\]"; '{' is "\\[" and "\\]".
    private bool IsMathDelimiter(char kind, bool closing)
    {
        ReadOnlySpan<char> delimiter = kind switch { '$' => "$$", '[' => closing ? "\\]" : "\\[", _ => closing ? "\\\\]" : "\\\\[" };
        return Buffer.AsSpan(_next, LineEnd - _next).TrimEnd(" \t").SequenceEqual(delimiter);
    }

    private Start TryStart(ref Block container)
    {
        if (_blank) return Start.None;
        char c = Buffer[_next];

        if (Indented)
        {
            if (_tip.Kind == BlockKind.Paragraph) return Start.None;
            if (container.Kind == BlockKind.Paragraph) return Start.None;
            var code = AddChild(BlockKind.CodeBlock, container, _pos);
            if (code is null) return Start.Stop;
            Advance(4, columns: true);
            container = code;
            return Start.Leaf;
        }

        if (_options.FancyLists && (char.IsAsciiLetter(c) || c is '(' or '#') && TryFancyItem(ref container) is not Start.None and var fancy) return fancy;
        if (char.IsAsciiLetter(c) || c > 127) return Start.None;

        bool inParagraph = container.Kind == BlockKind.Paragraph;
        switch (c)
        {
            case '>' when _options.MultilineQuotes && container.Kind is BlockKind.Document or BlockKind.Paragraph && container.Parent is null or { Kind: BlockKind.Document } && _next == _src.Start && IsQuoteFence() && HasQuoteEnd():
            {
                var quote = AddChild(BlockKind.BlockQuote, container, _next);
                if (quote is null) return Start.Stop;
                quote.FenceChar = '>';
                quote.FenceLength = 3;
                quote.Marker = new Segment(Relative(_next), LineEnd - _next);
                return Start.LineDone;
            }
            case '>':
            {
                var quote = AddChild(BlockKind.BlockQuote, container, _next);
                if (quote is null) return Start.Stop;
                AdvanceNextNonspace();
                Advance(1);
                if (IsSpaceOrTab(Peek(_pos))) Advance(1, columns: true);
                container = quote;
                return Start.Container;
            }
            case '#':
            {
                int level = 0;
                while (Peek(_next + level) == '#') level++;
                if (level > 6 || (_next + level < LineEnd && !IsSpaceOrTab(Buffer[_next + level]))) return Start.None;
                var heading = AddChild(BlockKind.Heading, container, _next);
                if (heading is null) return Start.Stop;
                FinishAtxHeading(heading, level);
                container = heading;
                return EndLeafLine(heading);
            }
            case '`' or '~':
            {
                int length = 0;
                while (Peek(_next + length) == c) length++;
                if (length < 3) return Start.None;
                if (c == '`' && Buffer.AsSpan(_next + length, LineEnd - _next - length).Contains('`')) return Start.None;
                var code = AddChild(BlockKind.CodeBlock, container, _next);
                if (code is null) return Start.Stop;
                code.FenceChar = c;
                code.FenceLength = length;
                code.FenceOffset = _indent;
                code.Marker = new Segment(Relative(_next), LineEnd - _next);
                int infoStart = _next + length, infoEnd = LineEnd;
                while (infoStart < infoEnd && IsSpaceOrTab(Buffer[infoStart])) infoStart++;
                while (infoEnd > infoStart && char.IsWhiteSpace(Buffer[infoEnd - 1])) infoEnd--;
                code.Info = new Segment(Relative(infoStart), infoEnd - infoStart);
                container = code;
                return Start.LineDone;
            }
            case '$' when _options.TexMathDollars && IsMathDelimiter('$', closing: false):
                return StartMath(ref container, '$');
            case '\\' when _options.TexMathSingleBackslash && IsMathDelimiter('[', closing: false):
                return StartMath(ref container, '[');
            case '\\' when _options.TexMathDoubleBackslash && IsMathDelimiter('{', closing: false):
                return StartMath(ref container, '{');
            case '<':
            {
                bool mayInterrupt = !inParagraph && !(!_allMatched && _tip.Kind == BlockKind.Paragraph);
                int type = HtmlSyntax.StartsBlock(Buffer.AsSpan(_next, LineEnd - _next), mayInterrupt);
                if (type == 0) break;
                var html = AddChild(BlockKind.HtmlBlock, container, _pos);
                if (html is null) return Start.Stop;
                html.HtmlType = type;
                container = html;
                return Start.Leaf;
            }
            case '[' when _options.Footnotes && Peek(_next + 1) == '^':
            {
                int close = Buffer.AsSpan(_next, LineEnd - _next).IndexOf("]:");
                if (close < 3 || Buffer.AsSpan(_next + 2, close - 2).IndexOfAny(" \t[]^") >= 0 || inParagraph) break;
                var note = AddChild(BlockKind.FootnoteDefinition, container, _next);
                if (note is null) return Start.Stop;
                note.Label = new string(Buffer, _next + 2, close - 2);
                AdvanceNextNonspace();
                Advance(close + 2);
                while (IsSpaceOrTab(Peek(_pos))) Advance(1);
                note.Marker = new Segment(note.Start, Relative(_pos) - note.Start);
                container = note;
                _itemStartedHere = note;
                return Start.Container;
            }
        }

        if (inParagraph)
        {
            if (c is '=' or '-' && IsSetextUnderline(c) && TrySetext(container)) return EndLeafLine(container);
            if (c is '|' or '-' or ':' && TryTable(container)) return Start.LineDone;
        }

        if (c is '*' or '-' or '_' && IsThematicBreak(c))
        {
            var rule = AddChild(BlockKind.ThematicBreak, container, _next);
            if (rule is null) return Start.Stop;
            rule.Lines.Add(new Segment(Relative(_next), LineEnd - _next));
            rule.End = Relative(LineEnd);
            container = rule;
            return EndLeafLine(rule);
        }

        if (c is '*' or '+' or '-' || char.IsAsciiDigit(c)) return TryListItem(ref container);
        return Start.None;
    }

    private Start EndLeafLine(Block block)
    {
        block.Open = false;
        if (_tip == block) _tip = block.Parent!;
        return Start.LineDone;
    }

    private Start StartMath(ref Block container, char kind)
    {
        var math = AddChild(BlockKind.MathBlock, container, _next);
        if (math is null) return Start.Stop;
        math.FenceChar = kind;
        math.FenceLength = kind == '{' ? 3 : 2;
        math.FenceOffset = _indent;
        math.Marker = new Segment(Relative(_next), LineEnd - _next);
        container = math;
        return Start.LineDone;
    }

    private void FinishAtxHeading(Block heading, int level)
    {
        heading.Level = level;
        int start = _next + level, end = LineEnd;
        while (start < end && IsSpaceOrTab(Buffer[start])) start++;
        while (end > start && IsSpaceOrTab(Buffer[end - 1])) end--;
        int contentEnd = end;
        int hashes = end;
        while (hashes > start && Buffer[hashes - 1] == '#') hashes--;
        if (hashes < end && (hashes == start || IsSpaceOrTab(Buffer[hashes - 1])))
        {
            contentEnd = hashes;
            while (contentEnd > start && IsSpaceOrTab(Buffer[contentEnd - 1])) contentEnd--;
            heading.Closing = new Segment(Relative(contentEnd), LineEnd - contentEnd);
        }
        else
        {
            // Trailing blanks stay editable: hiding them would make a typed space at the end of a heading disappear.
            contentEnd = LineEnd;
        }
        heading.Marker = new Segment(Relative(_next), start - _next);
        heading.Lines.Add(new Segment(Relative(start), contentEnd - start));
        heading.End = Relative(LineEnd);
    }

    private bool IsSetextUnderline(char c)
    {
        int i = _next;
        while (Peek(i) == c) i++;
        while (i < LineEnd && IsSpaceOrTab(Buffer[i])) i++;
        return i == LineEnd;
    }

    private bool TrySetext(Block paragraph)
    {
        if (CharAt(paragraph.Lines[0].Start) == '[')
        {
            SplitDefinitions(paragraph);
            if (paragraph.Kind == BlockKind.LinkDefinition)
            {
                // Only definitions so far: the underline is ordinary text that starts a new paragraph.
                paragraph.Kind = BlockKind.Paragraph;
                paragraph.Definitions = null;
                return false;
            }
        }
        while (_tip != paragraph) Close(_tip);
        paragraph.Kind = BlockKind.Heading;
        paragraph.IsSetext = true;
        paragraph.Level = Buffer[_next] == '=' ? 1 : 2;
        paragraph.Marker = new Segment(paragraph.Lines[0].Start, 0);
        paragraph.Closing = new Segment(Relative(_next), LineEnd - _next);
        paragraph.End = Relative(LineEnd);
        return true;
    }

    private bool IsThematicBreak(char c)
    {
        int count = 0;
        for (int i = _next; i < LineEnd; i++)
        {
            char x = Buffer[i];
            if (x == c) count++;
            else if (!IsSpaceOrTab(x)) return false;
        }
        return count >= 3;
    }

    // ---- Lists -------------------------------------------------------------------------------------------------

    /// <summary>An ordered item whose marker CommonMark does not know. It interrupts a paragraph only inside of another item.</summary>
    private Start TryFancyItem(ref Block container)
    {
        bool inParagraph = container.Kind == BlockKind.Paragraph;
        if (inParagraph && container.Parent!.Kind != BlockKind.ListItem) return Start.None;
        var line = Buffer.AsSpan(_next, LineEnd - _next);
        var list = container;
        ListMarker marker = default;
        int length = 0;
        if (list is { Kind: BlockKind.List, Ordered: true })
        {
            length = ListMarker.Read(line, list.ListStyle, out marker);
            if (length > 0 && (marker.Delimiter != list.ListDelimiter || !HasSpace(line, length, marker))) length = 0;
        }
        if (length == 0)
        {
            length = ListMarker.Read(line, null, out marker);
            if (length == 0 || marker.Style == ListStyle.Decimal && marker.Delimiter != '(' || !HasSpace(line, length, marker) || inParagraph && line[length..].Trim(" \t").Length == 0) return Start.None;
            // Inside of an item only a list from the start, so that a year in parentheses stays text.
            var owner = container.Kind is BlockKind.List or BlockKind.Paragraph ? container.Parent! : container;
            if (marker.Value != 1 && owner.Kind != BlockKind.Document) return Start.None;
        }
        return AddItem(ref container, true, marker, length);

        static bool HasSpace(ReadOnlySpan<char> line, int length, ListMarker marker)
        {
            var behind = line[length..];
            var text = behind.TrimStart(" \t");
            if (text.Length == 0) return true;
            return behind.Length > 0 && (behind[0] == '\t' || behind.Length - text.Length >= marker.SpacesBefore(text));
        }
    }

    private bool IsQuoteFence() => Buffer.AsSpan(_next, LineEnd - _next).TrimEnd(" \t").SequenceEqual(">>>");

    private int _lastQuoteFence = -1;

    /// <summary>Whether a later line closes a quote that would open here. The last such line of the text is searched only once.</summary>
    private bool HasQuoteEnd()
    {
        if (_lastQuoteFence < 0)
        {
            _lastQuoteFence = 0;
            var lines = new LineSource(_src.Text);
            for (int at = _src.NextOffset; lines.Read(at); at = lines.NextOffset)
            {
                if (lines.End - lines.Start >= 3 && lines.Buffer[lines.Start] == '>' && lines.Buffer.AsSpan(lines.Start, lines.End - lines.Start).TrimEnd(" \t").SequenceEqual(">>>")) _lastQuoteFence = lines.Offset;
            }
        }
        return _lastQuoteFence > _src.NextOffset;
    }

    private Start TryListItem(ref Block container)
    {
        bool inParagraph = container.Kind == BlockKind.Paragraph;
        int i = _next, number = 0;
        char c = Buffer[i];
        bool ordered = char.IsAsciiDigit(c);
        if (ordered)
        {
            while (char.IsAsciiDigit(Peek(i)) && i - _next < 10) number = number * 10 % 1_000_000_000 + (Buffer[i++] - '0');
            if (i - _next > 9 || Peek(i) is not ('.' or ')')) return Start.None;
            c = Buffer[i];
            if (inParagraph && number != 1) return Start.None;
        }
        i++;
        if (i < LineEnd && !IsSpaceOrTab(Buffer[i])) return Start.None;
        if (inParagraph && Buffer.AsSpan(i, LineEnd - i).IndexOfAnyExcept(" \t") < 0) return Start.None;

        return AddItem(ref container, ordered, new ListMarker(number, ListStyle.Decimal, c), i - _next);
    }

    private Start AddItem(ref Block container, bool ordered, ListMarker marker, int markerLength)
    {
        int markerIndent = _indent, markerStart = _next;
        var (number, style, c) = marker;
        var list = container;
        // "#." goes on with numbers.
        if (ordered && list is { Kind: BlockKind.List, ListStyle: ListStyle.Default } && style == ListStyle.Decimal) style = ListStyle.Default;
        if (list.Kind != BlockKind.List || list.Ordered != ordered || list.ListDelimiter != c || list.ListStyle != style)
        {
            var created = AddChild(BlockKind.List, container, _next);
            if (created is null) return Start.Stop;
            created.Ordered = ordered;
            created.ListDelimiter = c;
            created.ListStart = number;
            created.ListStyle = style;
            list = created;
        }
        var item = AddChild(BlockKind.ListItem, list, _next)!;
        item.Ordered = ordered;
        item.ListDelimiter = c;
        item.ListStart = number;
        item.ListStyle = style;
        item.MarkerOffset = markerIndent;

        AdvanceNextNonspace();
        Advance(markerLength, columns: true);
        int spacesColumn = _column, spacesPos = _pos;
        bool spacesPartial = _partialTab;
        do Advance(1, columns: true);
        while (_column - spacesColumn < 5 && IsSpaceOrTab(Peek(_pos)));
        bool blankItem = _pos >= LineEnd;
        int spaces = _column - spacesColumn;
        if (spaces is >= 5 or < 1 || blankItem)
        {
            item.Padding = markerLength + 1;
            _column = spacesColumn;
            _pos = spacesPos;
            _partialTab = spacesPartial;
            if (IsSpaceOrTab(Peek(_pos))) Advance(1, columns: true);
        }
        else
        {
            item.Padding = markerLength + spaces;
        }
        // All of the space of an empty item belongs to its marker, so that text typed behind it lines up as meant.
        item.Marker = new Segment(Relative(markerStart), Math.Min(blankItem ? spacesPos + 4 : _pos, LineEnd) - markerStart);
        container = item;
        _itemStartedHere = item;
        return Start.Container;
    }

    // ---- Tables ------------------------------------------------------------------------------------------------

    private bool TryTable(Block container)
    {
        var alignments = TableSyntax.ParseDelimiterRow(Buffer.AsSpan(_next, LineEnd - _next));
        if (alignments is null) return false;
        var header = container.Lines[^1];
        var cells = SplitRow(header);
        if (cells.Length != alignments.Length) return false;
        if (alignments.Length == 1 && !Buffer.AsSpan(_next, LineEnd - _next).Contains('|') && !HasPipe(header)) return false;

        var parent = container.Parent!;
        while (_tip != container) Close(_tip);
        var table = new Block(BlockKind.Table, parent, header.Start)
        {
            Alignments = alignments,
            Rows = [new TableRow(header, cells)],
            DelimiterRow = new Segment(Relative(_next), LineEnd - _next),
        };
        if (container.Lines.Count == 1) parent.Children[^1] = table;
        else
        {
            container.Lines.RemoveAt(container.Lines.Count - 1);
            Close(container);
            parent.Children.Add(table);
        }
        _tip = table;
        return true;
    }

    private bool HasPipe(Segment line)
    {
        for (int i = 0; i < line.Length; i++) if (CharAt(line.Start + i) == '|') return true;
        return false;
    }

    private Segment[] SplitRow(Segment line) =>
        TableSyntax.SplitRow(_src.Text.ToString(_base + line.Start, line.Length), line.Start);

    private void AddRow(Block table)
    {
        var line = new Segment(Relative(_next), LineEnd - _next);
        table.Rows!.Add(new TableRow(line, TableSyntax.SplitRow(new string(Buffer, _next, LineEnd - _next), line.Start)));
    }

    // ---- Front matter ------------------------------------------------------------------------------------------

    /// <summary>Lines scanned for the closing delimiter. Front matter is metadata; a longer one is a stray rule.</summary>
    internal const int MaxFrontMatterLines = 2000;

    internal static bool IsFrontMatterOpener(ReadOnlySpan<char> line) =>
        line.TrimEnd(" \t\r").ToString() is "---" or "+++" or ";;;" or "{";

    private bool TryFrontMatter(out int lines)
    {
        lines = 0;
        if (!_src.Read(0)) return false;
        var first = Buffer.AsSpan(_src.Start, LineEnd - _src.Start).TrimEnd(" \t");
        string? close = first.ToString() switch { "---" => "---", "+++" => "+++", ";;;" => ";;;", "{" => "}", _ => null };
        if (close is null) return false;
        var block = new Block(BlockKind.FrontMatter, _doc, 0) { FenceChar = first[0], FenceLength = first.Length, IsClosed = true, Open = false };
        block.Marker = new Segment(0, LineEnd - _src.Start);
        int offset = _src.NextOffset, count = 1;
        while (count < MaxFrontMatterLines && _src.Read(offset))
        {
            count++;
            var line = Buffer.AsSpan(_src.Start, LineEnd - _src.Start);
            if (line.TrimEnd(" \t").SequenceEqual(close))
            {
                block.Closing = new Segment(_src.Offset, line.Length);
                block.End = block.Closing.End;
                _doc.Children.Add(block);
                Position = _src.NextOffset;
                lines = _src.HasTerminator ? count : count - 1;
                if (_src.HasTerminator && Position == _src.Text.Length) AddFinalEmptyLine();
                return true;
            }
            block.Lines.Add(new Segment(_src.Offset, line.Length));
            offset = _src.NextOffset;
        }
        return false;
    }
}
