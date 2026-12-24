using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Editing;

/// <remarks>Fence is the opening line of a fenced code block, whose language can be edited in place.</remarks>
public enum UnitKind : byte { Text, Blank, Rule, Fence, Code, Preview, TableRow, Source }

/// <summary>
/// Smallest piece of a document that is laid out, virtualized and redrawn on its own: a paragraph, a heading, a table
/// row, a run of code lines. Offsets are relative to the owning <see cref="TopBlock"/>.
/// </summary>
public sealed class EditorUnit
{
    /// <summary>Lines per code unit. Small enough that an edit in a huge code block lays out only a screenful.</summary>
    public const int CodeChunkLines = 40;

    /// <summary>Longer paragraphs are cut into units of about this many characters.</summary>
    public const int TextChunk = 16_000;

    internal EditorUnit(UnitKind kind, Block leaf, Block[] containers, int start, int end)
    {
        Kind = kind;
        Leaf = leaf;
        Containers = containers;
        Start = start;
        End = end;
    }

    public UnitKind Kind { get; }
    public Block Leaf { get; }

    /// <summary>Quotes, lists, list items and footnotes around the unit, outermost first.</summary>
    public Block[] Containers { get; }

    /// <summary>First and last caret position in the unit.</summary>
    public int Start { get; }
    public int End { get; }

    /// <summary>Lines [LineFrom, LineTo) of the leaf for code, the row index for tables.</summary>
    public int LineFrom { get; internal init; }
    public int LineTo { get; internal init; }

    public bool IsFirstOfLeaf { get; internal init; } = true;
    public bool IsLastOfLeaf { get; internal init; } = true;

    /// <summary>An empty paragraph the reader should see. Other blank lines only appear while the caret is on them.</summary>
    public bool IsShown { get; internal init; } = true;

    /// <summary>Number of trailing containers that start with this unit, so their markers are drawn here.</summary>
    public int OpensContainers { get; internal set; }

    public double MarginTop { get; internal set; }
    public double MarginBottom { get; internal set; }

    /// <summary>Layout cache owned by the view.</summary>
    public object? View { get; set; }

    /// <summary>"```" directly followed by "```" has no line to put a caret on, so its fence unit takes the caret instead.</summary>
    public bool IsEditable => Kind != UnitKind.Preview && !(Kind == UnitKind.Code && Leaf is { Kind: BlockKind.CodeBlock, Lines.Count: 0 });

    public bool IsHeading => Leaf.Kind == BlockKind.Heading;

    private IReadOnlyList<Segment>? _segments;

    /// <summary>The source pieces that make up the unit's text, without container prefixes.</summary>
    public IReadOnlyList<Segment> Segments => _segments ??= Kind switch
    {
        UnitKind.Text when Leaf is { Kind: BlockKind.Heading, IsSetext: false } =>
            [new Segment(Leaf.Marker.Start, Leaf.End - Leaf.Marker.Start)],
        UnitKind.Text when IsFirstOfLeaf && IsLastOfLeaf => Leaf.Lines,
        UnitKind.Text => Clip(Leaf.Lines, Start, End),
        UnitKind.Code => LineFrom == 0 && LineTo == Leaf.Lines.Count ? Leaf.Lines : Leaf.Lines.GetRange(LineFrom, LineTo - LineFrom),
        UnitKind.TableRow => Row.Cells,
        UnitKind.Preview => [],
        _ => [new Segment(Start, End - Start)],
    };

    public TableRow Row => Leaf.Rows![LineFrom];

    private static List<Segment> Clip(List<Segment> lines, int start, int end)
    {
        var result = new List<Segment>();
        foreach (var line in lines)
        {
            if (line.End < start || line.Start > end) continue;
            int from = Math.Max(line.Start, start), to = Math.Min(line.End, end);
            if (from == to && line.Length > 0) continue;
            result.Add(new Segment(from, to - from));
        }
        return result;
    }

    /// <summary>Nearest offset inside the unit where a caret can be, skipping container prefixes.</summary>
    public int Snap(int offset)
    {
        if (offset <= Start) return Start;
        if (offset >= End) return End;
        var segments = Segments;
        int low = 0, high = segments.Count - 1;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (segments[middle].End < offset) low = middle + 1;
            else high = middle;
        }
        if (segments.Count == 0) return Start;
        var segment = segments[low];
        if (offset >= segment.Start) return Math.Min(offset, segment.End);
        // Between two lines or cells: a table caret prefers the cell it just left, text continues on the next line.
        if (Kind == UnitKind.TableRow && low > 0 && offset - segments[low - 1].End < segment.Start - offset) return segments[low - 1].End;
        return segment.Start;
    }

    public override string ToString() => $"{Kind} {Leaf.Kind} [{Start},{End}]";
}

public static class UnitBuilder
{
    // Vega-Lite has no native renderer, so its specification stays visible as code.
    private static readonly HashSet<string> s_diagrams = new(StringComparer.OrdinalIgnoreCase)
        { "mermaid", "flowchart", "sequence", "plantuml" };

    public static bool IsDiagram(string language) => s_diagrams.Contains(language);

    public static string LanguageOf(Block code, Rope text, int topStart)
    {
        if (code.Kind == BlockKind.MathBlock) return "math";
        if (code.Kind == BlockKind.HtmlBlock) return "html";
        if (code.Kind == BlockKind.FrontMatter) return code.FenceChar == '+' ? "toml" : code.FenceChar is '{' or ';' ? "json" : "yaml";
        if (code.Info.Length == 0) return string.Empty;
        var info = text.ToString(topStart + code.Info.Start, Math.Min(code.Info.Length, 200)).AsSpan().Trim();
        int end = info.IndexOfAny(" \t{,");
        return (end < 0 ? info : info[..end]).ToString();
    }

    /// <summary>True for blocks that show a rendered result and hide their source until the caret enters.</summary>
    public static bool HasPreview(Block block, Rope text, int topStart) => block.Kind switch
    {
        BlockKind.MathBlock or BlockKind.HtmlBlock => true,
        BlockKind.CodeBlock when block.IsFenced => IsDiagram(LanguageOf(block, text, topStart)),
        _ => false,
    };

    /// <param name="first">No block precedes this one in the document.</param>
    /// <param name="last">No block follows.</param>
    public static EditorUnit[] Build(TopBlock top, Rope text, int topStart, bool first, bool last)
    {
        if (top.IsPending) return [];
        var units = new List<EditorUnit>();
        var state = new State(units, text, topStart);
        state.Children(top.Children, [], first, last, isDocument: true);
        state.Margins();
        return [.. units];
    }

    /// <summary>One unit per source line, for the source code mode.</summary>
    public static EditorUnit[] BuildSource(TopBlock top, Rope text, int topStart, bool last)
    {
        var units = new List<EditorUnit>(top.LineBreaks + 1);
        var leaf = top.Children.Length > 0 ? top.Children[0] : new Block(BlockKind.Paragraph, null, 0);
        int at = 0, line = text.LineOf(topStart);
        while (at < top.Length || (last && at == top.Length))
        {
            int end = text.LineEnd(line) - topStart;
            int next = line + 1 < text.LineCount ? text.LineStart(line + 1) - topStart : int.MaxValue;
            for (int from = at; ;)
            {
                int to = end - from > EditorUnit.TextChunk ? CutAt(text, topStart, from, EditorUnit.TextChunk) : end;
                units.Add(new EditorUnit(UnitKind.Source, leaf, [], from, to)
                {
                    LineFrom = line, IsFirstOfLeaf = from == at, IsLastOfLeaf = to == end,
                });
                if (to == end) break;
                from = to;
            }
            if (next == int.MaxValue || next > top.Length) break;
            at = next;
            line++;
            if (at == top.Length && !last) break;
        }
        return [.. units];
    }

    private static int CutAt(Rope text, int topStart, int from, int length)
    {
        int cut = from + length;
        Span<char> tail = stackalloc char[256];
        text.CopyTo(topStart + cut - tail.Length, tail);
        int space = tail.LastIndexOfAny(" ,.;，。；、！？");
        if (space >= 0) return cut - tail.Length + space + 1;
        return char.IsHighSurrogate(tail[^1]) ? cut - 1 : cut;
    }

    private readonly struct State(List<EditorUnit> units, Rope text, int topStart)
    {
        private Block? Attach(Block blank, IReadOnlyList<Block> siblings, int index)
        {
            // "- item\n\n  |": an indented blank line after a list belongs to the item it is aligned with.
            int content = index - 1;
            while (content >= 0 && siblings[content].Kind == BlockKind.Blank) content--;
            if (content < 0 || siblings[content].Kind != BlockKind.List) return null;
            int indent = blank.End - blank.Start;
            if (indent == 0) return null;
            Block? found = null;
            var list = siblings[content];
            while (list is not null)
            {
                var item = list.Children.FindLast(static c => c.Kind != BlockKind.Blank);
                if (item is null || item.ContentIndent > indent) break;
                found = item;
                indent -= item.ContentIndent;
                list = item.Children.FindLast(static c => c.Kind != BlockKind.Blank) is { Kind: BlockKind.List } nested ? nested : null;
            }
            return found;
        }

        public void Children(IReadOnlyList<Block> blocks, Block[] containers, bool first, bool last, bool isDocument = false)
        {
            for (int i = 0; i < blocks.Count; i++)
            {
                if (blocks[i].Kind != BlockKind.Blank)
                {
                    Add(blocks[i], containers);
                    continue;
                }
                int count = 1;
                while (i + count < blocks.Count && blocks[i + count].Kind == BlockKind.Blank) count++;
                bool hasPrevious = i > 0 || !first, hasNext = i + count < blocks.Count || !last;
                for (int k = 0; k < count; k++)
                {
                    bool shown = hasPrevious ? k % 2 == 1 && (!hasNext || k < count - 1) : k % 2 == 0 && (!hasNext || k < count - 1);
                    if (containers.Length > 0 && containers[^1].Kind == BlockKind.List) shown = false;
                    var blank = blocks[i + k];
                    var owner = isDocument && !hasNext ? Attach(blank, blocks, i) : null;
                    var around = containers;
                    int start = blank.Lines[0].Start, end = blank.End;
                    if (owner is not null)
                    {
                        var chain = new List<Block>();
                        int indent = 0;
                        for (var b = owner; b is not null && b.Kind != BlockKind.Document; b = b.Parent)
                        {
                            chain.Insert(0, b);
                            if (b.Kind == BlockKind.ListItem) indent += b.ContentIndent;
                        }
                        around = [.. chain];
                        start = Math.Min(blank.Start + indent, end);
                    }
                    units.Add(new EditorUnit(UnitKind.Blank, blank, around, start, end) { IsShown = shown });
                }
                i += count - 1;
            }
        }

        private void Add(Block block, Block[] containers)
        {
            switch (block.Kind)
            {
                case BlockKind.BlockQuote or BlockKind.List or BlockKind.ListItem or BlockKind.FootnoteDefinition:
                {
                    int before = units.Count;
                    Children(block.Children, [.. containers, block], first: true, last: true);
                    if (units.Count > before) units[before].OpensContainers++;
                    break;
                }
                case BlockKind.Paragraph or BlockKind.Heading or BlockKind.LinkDefinition:
                    AddText(block, containers);
                    break;
                case BlockKind.ThematicBreak:
                    units.Add(new EditorUnit(UnitKind.Rule, block, containers, block.Lines[0].Start, block.Lines[0].End));
                    break;
                case BlockKind.Table:
                    for (int r = 0; r < block.Rows!.Count; r++)
                    {
                        var cells = block.Rows[r].Cells;
                        units.Add(new EditorUnit(UnitKind.TableRow, block, containers, cells[0].Start, cells[^1].End)
                        {
                            LineFrom = r, LineTo = r + 1, IsFirstOfLeaf = r == 0, IsLastOfLeaf = r == block.Rows.Count - 1,
                        });
                    }
                    break;
                default:
                    AddCode(block, containers);
                    break;
            }
        }

        private void AddText(Block block, Block[] containers)
        {
            int start = block is { Kind: BlockKind.Heading, IsSetext: false } ? block.Marker.Start : block.Lines[0].Start;
            int end = block is { Kind: BlockKind.Heading, IsSetext: false } ? block.End : block.Lines[^1].End;
            if (end - start <= EditorUnit.TextChunk * 3 / 2)
            {
                units.Add(new EditorUnit(UnitKind.Text, block, containers, start, end));
                return;
            }
            for (int from = start; from < end;)
            {
                int to = end - from <= EditorUnit.TextChunk * 3 / 2 ? end : CutAt(text, topStart, from, EditorUnit.TextChunk);
                units.Add(new EditorUnit(UnitKind.Text, block, containers, from, to) { IsFirstOfLeaf = from == start, IsLastOfLeaf = to == end });
                from = to;
            }
        }

        private void AddCode(Block block, Block[] containers)
        {
            if (HasPreview(block, text, topStart))
                units.Add(new EditorUnit(UnitKind.Preview, block, containers, block.Start, block.Start));
            var lines = block.Lines;
            bool fence = block is { Kind: BlockKind.CodeBlock, IsFenced: true };
            if (fence) units.Add(new EditorUnit(UnitKind.Fence, block, containers, block.Marker.Start + block.FenceLength, block.Marker.End));
            if (lines.Count == 0)
            {
                units.Add(new EditorUnit(UnitKind.Code, block, containers, block.Marker.End, block.Marker.End));
                return;
            }
            for (int from = 0; from < lines.Count; from += EditorUnit.CodeChunkLines)
            {
                int to = Math.Min(lines.Count, from + EditorUnit.CodeChunkLines);
                units.Add(new EditorUnit(UnitKind.Code, block, containers, lines[from].Start, lines[to - 1].End)
                {
                    LineFrom = from, LineTo = to, IsFirstOfLeaf = from == 0, IsLastOfLeaf = to == lines.Count,
                });
            }
        }

        /// <summary>Vertical margins at a 16 px font. Adjacent margins collapse, also through containers, as in the original style sheet.</summary>
        public void Margins()
        {
            foreach (var unit in units)
            {
                (double top, double bottom) = unit.Leaf.Kind switch
                {
                    BlockKind.Heading => (16, 16),
                    BlockKind.CodeBlock or BlockKind.FrontMatter when unit.Kind == UnitKind.Code => (unit.Leaf.IsFenced ? 0 : 16, 8),
                    BlockKind.CodeBlock when unit.Kind == UnitKind.Fence => (8, 0),
                    BlockKind.MathBlock or BlockKind.HtmlBlock => (8, 8),
                    BlockKind.ThematicBreak => (8, 8),
                    _ => (8.0, 8.0),
                };
                if (unit.Kind is UnitKind.Text or UnitKind.Blank && InTightItem(unit)) top = bottom = 0;
                unit.MarginTop = unit.IsFirstOfLeaf ? top : 0;
                unit.MarginBottom = unit.IsLastOfLeaf && unit.Kind != UnitKind.Preview ? bottom : 0;
            }
            // A top-level list keeps the paragraph distance even when its items are tight.
            Block? previous = null;
            for (int i = 0; i < units.Count; i++)
            {
                var outer = units[i].Containers.Length > 0 ? units[i].Containers[0] : null;
                if (outer is { Kind: BlockKind.List } && outer != previous) units[i].MarginTop = Math.Max(units[i].MarginTop, 8);
                if (outer is { Kind: BlockKind.List } && (i + 1 == units.Count || units[i + 1].Containers is not [var next, ..] || next != outer))
                    units[i].MarginBottom = Math.Max(units[i].MarginBottom, 8);
                previous = outer;
            }
        }

        private static bool InTightItem(EditorUnit unit) =>
            unit.Containers is [.., { Kind: BlockKind.List, Loose: false }, { Kind: BlockKind.ListItem }];
    }
}
