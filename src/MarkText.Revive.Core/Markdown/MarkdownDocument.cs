using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Markdown;

public sealed class BlocksChangedEventArgs(int index, IReadOnlyList<TopBlock> removed, IReadOnlyList<TopBlock> added, TextChange? change, int removedStart) : EventArgs
{
    /// <summary>First replaced index.</summary>
    public int Index { get; } = index;
    public IReadOnlyList<TopBlock> Removed { get; } = removed;
    public IReadOnlyList<TopBlock> Added { get; } = added;

    /// <summary>The edit that caused the update, or null when a background parse delivered blocks for unchanged text.</summary>
    public TextChange? Change { get; } = change;

    /// <summary>Document offset at which both the removed and the added blocks start.</summary>
    public int Start { get; } = removedStart;
}

public sealed record Heading(int Level, string Text, int Offset, string Slug);

/// <summary>
/// Keeps the block structure of a <see cref="TextDocument"/> up to date. An edit reparses from the block it touches until
/// the parser reaches a position where an old block started after the edit. From there on the old blocks are reused.
/// </summary>
public sealed class MarkdownDocument
{
    private readonly List<TopBlock> _blocks;
    private int[] _starts = [];
    private int _validStarts;
    private MarkdownOptions _options;
    private TopBlock? _pending;
    private CancellationTokenSource? _background;
    private bool _hasDefinitions;

    /// <param name="post">Runs a callback on the thread that owns the document. When null, all parsing is synchronous.</param>
    public MarkdownDocument(TextDocument document, MarkdownOptions options, Action<Action>? post = null, IReadOnlyList<TopBlock>? parsed = null)
    {
        Document = document;
        _options = options;
        Post = post;
        _blocks = parsed is null ? [] : [.. parsed];
        document.Changed += (_, e) => Update(e);
        if (parsed is null) ParseEverything();
        else RebuildLinks();
    }

    private Action<Action>? Post { get; }

    /// <summary>Characters parsed on the calling thread per edit before the rest moves to the background (about 10 ms of work).</summary>
    public int SynchronousBudget { get; set; } = 1_000_000;

    /// <summary>Characters a background parse covers between two deliveries.</summary>
    public int BackgroundSlice { get; set; } = 2_000_000;

    public TextDocument Document { get; }
    public Rope Text => Document.Text;
    public IReadOnlyList<TopBlock> Blocks => _blocks;
    public LinkMap Links { get; private set; } = new();

    /// <summary>Changes whenever a link definition appears, disappears or changes, which can restyle any block.</summary>
    public int LinksVersion { get; private set; }

    public bool IsParsing => _pending is not null;

    /// <summary>Characters handed to the parser by the last edit. Tests use it to prove that updates stay local.</summary>
    public int LastParsedLength { get; private set; }

    public event EventHandler<BlocksChangedEventArgs>? BlocksChanged;

    public MarkdownOptions Options
    {
        get => _options;
        set
        {
            if (_options == value) return;
            _options = value;
            var removed = _blocks.ToArray();
            ParseEverything();
            BlocksChanged?.Invoke(this, new BlocksChangedEventArgs(0, removed, [.. _blocks], null, 0));
        }
    }

    // ---- Positions ---------------------------------------------------------------------------------------------

    public int StartOf(int index)
    {
        EnsureStarts(index);
        return _starts[index];
    }

    private void EnsureStarts(int index)
    {
        if (_starts.Length < _blocks.Count + 1) Array.Resize(ref _starts, Math.Max(_blocks.Count + 1, _starts.Length * 2));
        if (_validStarts == 0)
        {
            _starts[0] = 0;
            _validStarts = 1;
        }
        // Filling a little beyond the request amortises the usual forward walks.
        int target = Math.Min(_blocks.Count, Math.Max(index, Math.Min(_validStarts + 64, _blocks.Count)));
        for (int i = _validStarts; i <= target; i++) _starts[i] = _starts[i - 1] + _blocks[i - 1].Length;
        _validStarts = Math.Max(_validStarts, target + 1);
    }

    /// <summary>Index of the block that contains an offset. The end of the document belongs to the last block.</summary>
    public int IndexOf(int offset)
    {
        EnsureStarts(_blocks.Count);
        int found = Array.BinarySearch(_starts, 0, _blocks.Count, offset);
        if (found < 0) found = ~found - 1;
        // An empty trailing block shares its start with the end of the text and never with another block.
        return Math.Clamp(found, 0, _blocks.Count - 1);
    }

    // ---- Parsing -----------------------------------------------------------------------------------------------

    private void ParseEverything()
    {
        CancelBackground();
        _blocks.Clear();
        _validStarts = 0;
        var added = new List<TopBlock>();
        Parse(new BlockParser(Text, _options), added);
        _blocks.AddRange(added.Count > 0 ? added : [BlockParser.EmptyDocument()]);
        RebuildLinks();
        StartBackground();
    }

    private bool OverBudget(int parsed) => Post is not null && parsed >= SynchronousBudget;

    private void Parse(BlockParser parser, List<TopBlock> into)
    {
        int from = parser.Position;
        while (parser.Next() is { } block)
        {
            into.Add(block);
            if (OverBudget(parser.Position - from) && Text.Length - parser.Position > SynchronousBudget / 4)
            {
                AppendPending(parser.Position, into);
                break;
            }
        }
        LastParsedLength = parser.Position - from;
    }

    private void AppendPending(int position, List<TopBlock> into)
    {
        _pending = TopBlock.Pending(Text.Length - position, Text.LineBreaks - Text.LineOf(position));
        into.Add(_pending);
    }

    private void Update(TextChangedEventArgs e)
    {
        var change = e.Change;
        int first = IndexOf(change.Offset);
        int firstStart = StartOf(first);
        if (WithinLongLine(e, _blocks[first], firstStart) is { } longer)
        {
            var before = _blocks[first];
            LastParsedLength = 0;
            Splice(first, 1, [longer]);
            BlocksChanged?.Invoke(this, new BlocksChangedEventArgs(first, [before], [longer], change, firstStart));
            return;
        }
        // Text on the first line of a block can turn it into a continuation of the block above.
        if (first > 0 && change.Offset <= e.Before.LineEnd(e.Before.LineOf(firstStart))) first--;
        if (first > 0 && _options.FrontMatter && _blocks[0].Kind != BlockKind.FrontMatter && MayCompleteFrontMatter(e)) first = 0;
        if (first > 0 && _options.MultilineQuotes && TouchesQuoteFence(e)) first = 0;
        firstStart = StartOf(first);

        int changeEnd = change.Offset + change.InsertedLength;
        int oldChangeEnd = change.Offset + change.RemovedLength;
        int resume = first;
        var added = new List<TopBlock>();
        var parser = new BlockParser(e.After, _options, firstStart);
        EnsureStarts(_blocks.Count);
        var pendingBefore = _pending;

        while (true)
        {
            int position = parser.Position;
            if (position >= changeEnd && !(position == 0 && _options.FrontMatter && change.Delta != 0))
            {
                int old = position - change.Delta;
                while (resume < _blocks.Count && (_starts[resume] < old || _starts[resume] < oldChangeEnd)) resume++;
                if (resume < _blocks.Count && _starts[resume] == old && _blocks[resume].Length > 0) break;
            }
            if (parser.Next() is not { } block)
            {
                resume = _blocks.Count;
                break;
            }
            added.Add(block);
            if (OverBudget(parser.Position - firstStart) && e.After.Length - parser.Position > SynchronousBudget / 4)
            {
                CancelBackground();
                AppendPending(parser.Position, added);
                resume = _blocks.Count;
                break;
            }
        }
        LastParsedLength = parser.Position - firstStart;

        var removed = _blocks.GetRange(first, resume - first);
        if (added.Count == 0 && removed.Count == _blocks.Count) added.Add(BlockParser.EmptyDocument());
        if (pendingBefore is not null && ReferenceEquals(_pending, pendingBefore) && removed.Contains(pendingBefore)) CancelBackground();

        Splice(first, removed.Count, added);
        if (HasDefinitions(removed) || HasDefinitions(added)) RebuildLinks();
        if (_pending is not null && !ReferenceEquals(_pending, pendingBefore)) StartBackground();
        BlocksChanged?.Invoke(this, new BlocksChangedEventArgs(first, removed, added, change, firstStart));
    }

    /// <summary>
    /// Text in the middle of a very long line that starts with a letter cannot change what the line is, so the paragraph
    /// only becomes longer or shorter. Without this, every key pressed in a line of a megabyte would read it anew.
    /// </summary>
    private static TopBlock? WithinLongLine(TextChangedEventArgs e, TopBlock block, int start)
    {
        const int LongBlock = 20_000, Decisive = 1000;
        var change = e.Change;
        if (block.Length < LongBlock || block.Kind != BlockKind.Paragraph || block.Definitions is not null || change.RemovedLength + change.InsertedLength > LongBlock) return null;
        int from = change.Offset - start, to = from + change.RemovedLength;
        var paragraph = block.Children[0];
        for (int i = 1; i < block.Children.Length; i++) if (block.Children[i].Kind != BlockKind.Blank) return null;
        if (!paragraph.Lines.Exists(l => l.Start + Decisive < from && to < l.End) || !char.IsLetter(e.After[LineOf(paragraph)]) || !IsPlain(e.Before, change.RemovedLength) || !IsPlain(e.After, change.InsertedLength)) return null;

        var moved = new Block[block.Children.Length];
        for (int i = 0; i < moved.Length; i++)
        {
            var old = block.Children[i];
            moved[i] = new Block(old.Kind, old.Parent, old.Start <= from ? old.Start : old.Start + change.Delta) { End = old.End + change.Delta, Open = false, HasCaretLine = old.HasCaretLine };
            foreach (var line in old.Lines) moved[i].Lines.Add(line.End <= from ? line : line.Start > from ? line with { Start = line.Start + change.Delta } : line with { Length = line.Length + change.Delta });
        }
        return new TopBlock(block.Length + change.Delta, block.LineBreaks, moved, null);

        int LineOf(Block leaf) => start + leaf.Lines.Find(l => to < l.End).Start;
        bool IsPlain(Rope text, int length) => length == 0 || text.ToString(change.Offset, length).AsSpan().IndexOfAny("\r\n|\\`") < 0;
    }

    private static bool MayCompleteFrontMatter(TextChangedEventArgs e)
    {
        var text = e.After;
        int end = text.LineEnd(0);
        return end is > 0 and < 16 && BlockParser.IsFrontMatterOpener(text.ToString(0, end))
            && text.LineOf(Math.Min(e.Change.Offset, text.Length)) < BlockParser.MaxFrontMatterLines;
    }

    /// <summary>A line of "&gt;&gt;&gt;" may close a quote that opens anywhere above.</summary>
    private static bool TouchesQuoteFence(TextChangedEventArgs e)
    {
        var change = e.Change;
        return Has(e.Before, change.Offset, change.RemovedLength) || Has(e.After, change.Offset, change.InsertedLength);

        static bool Has(Rope text, int offset, int length)
        {
            int start = text.LineStart(text.LineOf(offset)), end = text.LineEnd(text.LineOf(offset + length));
            return text.ToString(start, end - start).Contains(">>>", StringComparison.Ordinal);
        }
    }

    private void Splice(int index, int removed, List<TopBlock> added)
    {
        _blocks.RemoveRange(index, removed);
        _blocks.InsertRange(index, added);
        _validStarts = Math.Min(_validStarts, index + 1);
    }

    // ---- Background --------------------------------------------------------------------------------------------

    private void CancelBackground()
    {
        _background?.Cancel();
        _background = null;
        _pending = null;
    }

    private void StartBackground()
    {
        if (_pending is null || Post is null) return;
        _background?.Cancel();
        var cancel = _background = new CancellationTokenSource();
        var token = cancel.Token;
        var expected = _pending;
        var text = Text;
        var options = _options;
        int position = text.Length - expected.Length;
        int slice = BackgroundSlice;
        Task.Run(() =>
        {
            var parser = new BlockParser(text, options, position);
            var batch = new List<TopBlock>();
            int from = position;
            while (!token.IsCancellationRequested && parser.Next() is { } block)
            {
                batch.Add(block);
                if (parser.Position - from < slice) continue;
                Deliver(batch, parser.Position);
                batch = [];
                from = parser.Position;
            }
            if (!token.IsCancellationRequested) Deliver(batch, text.Length);
        }, token);

        void Deliver(List<TopBlock> blocks, int upTo)
        {
            int remaining = text.Length - upTo;
            var rest = remaining > 0 ? TopBlock.Pending(remaining, text.LineBreaks - text.LineOf(upTo)) : null;
            Post!(() =>
            {
                // An edit inside the pending region cancelled this job and started another one.
                if (token.IsCancellationRequested || _pending is null || !ReferenceEquals(_background, cancel)) return;
                int index = _blocks.LastIndexOf(_pending);
                var removed = new[] { _pending };
                int start = StartOf(index);
                if (rest is not null) blocks.Add(rest);
                _pending = rest;
                Splice(index, 1, blocks);
                if (HasDefinitions(blocks)) RebuildLinks();
                BlocksChanged?.Invoke(this, new BlocksChangedEventArgs(index, removed, blocks, null, start));
            });
        }
    }

    // ---- Derived data ------------------------------------------------------------------------------------------

    private static bool HasDefinitions(IReadOnlyList<TopBlock> blocks)
    {
        foreach (var block in blocks) if (block.Definitions is not null) return true;
        return false;
    }

    private void RebuildLinks()
    {
        bool any = HasDefinitions(_blocks);
        if (!any && !_hasDefinitions) return;
        _hasDefinitions = any;
        var links = new LinkMap();
        foreach (var block in _blocks)
            if (block.Definitions is { } definitions) foreach (var definition in definitions) links.Add(definition);
        Links = links;
        LinksVersion++;
    }

    public string TextOf(int blockStart, IReadOnlyList<Segment> lines) => BlockText.Compose(Text, blockStart, lines);

    public WordCount Count() => DocumentStatistics.Count(Text, _blocks);

    public List<Heading> Outline() => Outline(Text, _blocks, _options);

    public static List<Heading> Outline(Rope text, IReadOnlyList<TopBlock> blocks, MarkdownOptions options)
    {
        var result = new List<Heading>();
        var slugs = new SlugGenerator();
        int start = 0;
        foreach (var top in blocks)
        {
            foreach (var block in top.Children)
            {
                if (block.Kind != BlockKind.Heading) continue;
                string source = BlockText.Compose(text, start, block.Lines);
                string plain = BlockText.PlainText(InlineParser.Parse(source, options), source).Trim();
                result.Add(new Heading(block.Level, plain, start + block.Start, slugs.Next(plain)));
            }
            start += top.Length;
        }
        return result;
    }
}

/// <summary>GitHub-style heading anchors, unique within one document.</summary>
public sealed class SlugGenerator
{
    private readonly Dictionary<string, int> _used = [];

    public static string Slug(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var rune in text.Trim().ToLowerInvariant().EnumerateRunes())
        {
            bool keep = System.Text.Rune.IsLetterOrDigit(rune) || rune.Value is '_' or '-' ||
                System.Text.Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.NonSpacingMark
                    or System.Globalization.UnicodeCategory.SpacingCombiningMark or System.Globalization.UnicodeCategory.EnclosingMark
                    or System.Globalization.UnicodeCategory.ConnectorPunctuation or System.Globalization.UnicodeCategory.OtherNumber
                    or System.Globalization.UnicodeCategory.LetterNumber;
            if (keep && !(rune.Value == '-' && builder.Length > 0 && builder[^1] == '-')) builder.Append(rune.ToString());
            else if (System.Text.Rune.IsWhiteSpace(rune) && (builder.Length == 0 || builder[^1] != '-')) builder.Append('-');
        }
        return builder.ToString();
    }

    public string Next(string text)
    {
        string slug = Slug(text);
        if (_used.TryGetValue(slug, out int count))
        {
            string unique;
            do unique = $"{slug}-{count++}"; while (_used.ContainsKey(unique));
            _used[slug] = count;
            _used[unique] = 1;
            return unique;
        }
        _used[slug] = 1;
        return slug;
    }
}

public static class BlockText
{
    /// <summary>Joins the lines of a leaf block with '\n', leaving out container prefixes.</summary>
    public static string Compose(Rope text, int blockStart, IReadOnlyList<Segment> lines)
    {
        if (lines.Count == 0) return string.Empty;
        if (lines.Count == 1 && lines[0].Pad == 0) return text.ToString(blockStart + lines[0].Start, lines[0].Length);
        int length = lines.Count - 1;
        foreach (var line in lines) length += line.Length + line.Pad;
        return string.Create(length, (text, blockStart, lines), static (span, state) =>
        {
            int at = 0;
            for (int i = 0; i < state.lines.Count; i++)
            {
                if (i > 0) span[at++] = '\n';
                var line = state.lines[i];
                span.Slice(at, line.Pad).Fill(' ');
                at += line.Pad;
                state.text.CopyTo(state.blockStart + line.Start, span.Slice(at, line.Length));
                at += line.Length;
            }
        });
    }

    /// <summary>Text without any markup, for outlines, tooltips and image descriptions.</summary>
    public static string PlainText(IReadOnlyList<InlineNode> nodes, string source)
    {
        var builder = new System.Text.StringBuilder();
        Append(nodes);
        return builder.ToString();

        void Append(IReadOnlyList<InlineNode> list)
        {
            foreach (var node in list)
            {
                switch (node.Kind)
                {
                    case InlineKind.Text: builder.Append(source, node.Start, node.End - node.Start); break;
                    case InlineKind.SoftBreak or InlineKind.HardBreak: builder.Append(' '); break;
                    case InlineKind.Html or InlineKind.FootnoteReference: break;
                    default:
                        if (node.Children.Length > 0) Append(node.Children);
                        else if (node.Literal is not null) builder.Append(node.Literal);
                        break;
                }
            }
        }
    }
}
