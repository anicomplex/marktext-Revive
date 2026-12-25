namespace MarkText.Revive.Core.Markdown;

public enum BlockKind : byte
{
    Document, Paragraph, Heading, ThematicBreak, CodeBlock, HtmlBlock, MathBlock, FrontMatter,
    BlockQuote, List, ListItem, Table, LinkDefinition, FootnoteDefinition, Blank,
}

public enum TaskState : byte { None, Unchecked, Checked }

public enum ColumnAlignment : byte { None, Left, Center, Right }

/// <summary>
/// One line of a leaf block with its container prefix removed. Offsets are relative to the owning <see cref="TopBlock"/>.
/// <paramref name="Pad"/> counts the columns of a tab that indentation consumed only partially.
/// </summary>
public readonly record struct Segment(int Start, int Length, byte Pad = 0)
{
    public int End => Start + Length;
}

public sealed class TableRow(Segment line, Segment[] cells)
{
    public Segment Line { get; } = line;
    public Segment[] Cells { get; } = cells;
}

public sealed class LinkDefinition(string label, string url, string? title)
{
    public string Label { get; } = label;
    public string Url { get; } = url;
    public string? Title { get; } = title;
}

public sealed class Block(BlockKind kind, Block? parent, int start)
{
    public BlockKind Kind { get; internal set; } = kind;
    public Block? Parent { get; internal set; } = parent;
    public int Start { get; internal set; } = start;

    /// <summary>End of the last line of the block, without its line terminator.</summary>
    public int End { get; internal set; }

    public List<Block> Children { get; } = kind is BlockKind.Document or BlockKind.BlockQuote or BlockKind.List
        or BlockKind.ListItem or BlockKind.FootnoteDefinition ? [] : s_none;

    private static readonly List<Block> s_none = new(0);

    public List<Segment> Lines { get; internal set; } = kind is BlockKind.Paragraph or BlockKind.CodeBlock
        or BlockKind.HtmlBlock or BlockKind.MathBlock or BlockKind.Heading or BlockKind.FrontMatter
        or BlockKind.Blank or BlockKind.LinkDefinition or BlockKind.ThematicBreak ? new(1) : s_noLines;

    private static readonly List<Segment> s_noLines = new(0);

    // Heading
    public int Level { get; internal set; }
    public bool IsSetext { get; internal set; }

    /// <summary>Heading: the "## " prefix. Fenced, math and front matter blocks: the opening delimiter line. List item: the marker.</summary>
    public Segment Marker { get; internal set; }

    /// <summary>Heading: trailing "##" or the setext underline. Fenced, math and front matter blocks: the closing line.</summary>
    public Segment Closing { get; internal set; }

    // Code, math and front matter
    public char FenceChar { get; internal set; }
    public int FenceLength { get; internal set; }
    internal int FenceOffset { get; set; }
    public Segment Info { get; internal set; }
    public bool IsClosed { get; internal set; }
    public bool IsFenced => FenceLength > 0;

    /// <summary>Whether the opening fence can carry a language, and so is a line of its own in the editor.</summary>
    public bool HasFenceLine => Kind == BlockKind.CodeBlock && IsFenced;

    /// <summary>The last line is the empty one after the final terminator of the file: the caret can go there, but it is not content.</summary>
    public bool HasCaretLine { get; internal set; }

    // HTML
    public int HtmlType { get; internal set; }

    // Lists
    public bool Ordered { get; internal set; }
    public int ListStart { get; internal set; }
    public ListStyle ListStyle { get; internal set; }
    public char ListDelimiter { get; internal set; }
    public bool Loose { get; internal set; }
    internal int MarkerOffset { get; set; }
    internal int Padding { get; set; }

    /// <summary>Column at which the content of a list item starts, measured from its container.</summary>
    public int ContentIndent => MarkerOffset + Padding;

    /// <summary>Marker of an ordered item with the number that readers see.</summary>
    public ListMarker MarkerOf(int index) => new(ListStart + index, ListStyle, ListDelimiter);
    public TaskState Task { get; internal set; }

    /// <summary>Position of the "[" of a task marker.</summary>
    public int TaskOffset { get; internal set; }

    /// <summary>List: position of an item. Set when the list closes.</summary>
    public int Index { get; internal set; }

    // Table
    public ColumnAlignment[]? Alignments { get; internal set; }
    public List<TableRow>? Rows { get; internal set; }
    public Segment DelimiterRow { get; internal set; }

    // Link and footnote definitions
    public List<LinkDefinition>? Definitions { get; internal set; }
    public string? Label { get; internal set; }

    internal bool Open { get; set; } = true;

    internal Block? LastOpenChild
    {
        get
        {
            var children = Children;
            for (int i = children.Count - 1; i >= 0; i--)
            {
                if (children[i].Kind == BlockKind.Blank) continue;
                return children[i].Open ? children[i] : null;
            }
            return null;
        }
    }

    internal bool HasContentChild
    {
        get
        {
            foreach (var child in Children) if (child.Kind != BlockKind.Blank) return true;
            return false;
        }
    }

    public IEnumerable<Block> Descendants()
    {
        foreach (var child in Children)
        {
            yield return child;
            foreach (var nested in child.Descendants()) yield return nested;
        }
    }
}

/// <summary>
/// A top-level block with the blank lines that follow it. All offsets inside are relative to its start, so an edit
/// elsewhere in the document moves it without touching it. This is the unit of incremental parsing and of reuse.
/// </summary>
public sealed class TopBlock
{
    internal TopBlock(int length, int lineBreaks, Block[] children, List<LinkDefinition>? definitions)
    {
        Length = length;
        LineBreaks = lineBreaks;
        Children = children;
        Definitions = definitions;
        HasEmptyCodeEnds = Array.Exists(children, HasEmptyEnds);

        static bool HasEmptyEnds(Block block) => block.Kind == BlockKind.CodeBlock
            ? block is { IsFenced: true, IsClosed: true, Lines: [{ Length: 0 }, ..] or [.., { Length: 0 }] }
            : block.Children.Exists(HasEmptyEnds);
    }

    /// <summary>Whether code inside begins or ends with an empty line, which saving can remove. Known in advance, so that saving a large document does not visit all of its blocks.</summary>
    internal bool HasEmptyCodeEnds { get; }

    public int Length { get; }
    public int LineBreaks { get; }
    public Block[] Children { get; }
    public List<LinkDefinition>? Definitions { get; }

    public BlockKind Kind => Children.Length > 0 ? Children[0].Kind : BlockKind.Blank;

    /// <summary>True for text whose block structure a background parse still has to compute.</summary>
    public bool IsPending { get; init; }

    /// <summary>Height cache owned by the view. It lives and dies with the block, so reuse keeps the layout too.</summary>
    public object? ViewState { get; set; }

    /// <summary>Editor units with the position flags they were built for.</summary>
    internal (Editing.EditorUnit[] Units, int Flags)? Units { get; set; }

    /// <summary>Numbers and labels of the formulas inside, once <see cref="EquationNumbers"/> has looked at them.</summary>
    internal EquationInfo? Equations { get; set; }

    /// <summary>Statistics cache owned by <see cref="DocumentStatistics"/>.</summary>
    internal WordCount? Count { get; set; }

    internal static TopBlock Pending(int length, int lineBreaks) => new(length, lineBreaks, [], null) { IsPending = true };
}
