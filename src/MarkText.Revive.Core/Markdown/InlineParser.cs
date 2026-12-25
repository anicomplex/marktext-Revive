using System.Buffers;
using System.Globalization;
using System.Text;

namespace MarkText.Revive.Core.Markdown;

public enum InlineKind : byte
{
    Text, SoftBreak, HardBreak, Escape, Entity, Code, Emphasis, Strong, Strike, Highlight, Superscript, Subscript,
    Math, DisplayMath, Link, Image, AutoLink, BareLink, Html, Emoji, FootnoteReference, DiffAddition, DiffDeletion,
}

/// <summary>
/// Inline syntax node. Every offset points into the text that was parsed, and [Start, ContentStart) and [ContentEnd, End)
/// are the syntax markers, so the editor can hide or reveal them without changing the source.
/// </summary>
public sealed class InlineNode(InlineKind kind, int start, int end)
{
    public InlineKind Kind { get; internal set; } = kind;
    public int Start { get; internal set; } = start;
    public int End { get; internal set; } = end;
    public int ContentStart { get; internal set; } = start;
    public int ContentEnd { get; internal set; } = end;
    public InlineNode[] Children { get; internal set; } = [];

    /// <summary>Only a paragraph of nothing but "$$" formulas shows them on lines of their own.</summary>
    public static bool AreDisplayFormulas(IReadOnlyList<InlineNode> nodes, ReadOnlySpan<char> text)
    {
        foreach (var node in nodes)
            if (node.Kind is not (InlineKind.DisplayMath or InlineKind.SoftBreak or InlineKind.HardBreak) && (node.Kind != InlineKind.Text || !text[node.Start..node.End].IsWhiteSpace())) return false;
        return true;
    }

    /// <summary>Link target or image source, unescaped.</summary>
    public string? Url { get; internal set; }
    public string? Title { get; internal set; }

    /// <summary>Decoded text of entities, escapes, emoji, code, formulas and footnote labels.</summary>
    public string? Literal { get; internal set; }

    /// <summary>True for [text][label], [label][] and [label].</summary>
    public bool IsReference { get; internal set; }

    internal InlineNode? Prev, Next, First, Last;

    internal void Append(InlineNode node)
    {
        node.Prev = Last;
        node.Next = null;
        if (Last is null) First = node;
        else Last.Next = node;
        Last = node;
    }

    internal static void InsertAfter(InlineNode parent, InlineNode at, InlineNode node)
    {
        node.Prev = at;
        node.Next = at.Next;
        if (at.Next is null) parent.Last = node;
        else at.Next.Prev = node;
        at.Next = node;
    }

    internal static void Unlink(InlineNode parent, InlineNode node)
    {
        if (node.Prev is null) parent.First = node.Next;
        else node.Prev.Next = node.Next;
        if (node.Next is null) parent.Last = node.Prev;
        else node.Next.Prev = node.Prev;
        node.Prev = node.Next = null;
    }
}

public interface ILinkResolver
{
    LinkDefinition? Resolve(string normalizedLabel);
}

public sealed class LinkMap : ILinkResolver
{
    private readonly Dictionary<string, LinkDefinition> _map = [];
    public int Count => _map.Count;
    public void Add(LinkDefinition definition) => _map.TryAdd(LinkSyntax.NormalizeLabel(definition.Label), definition);
    public LinkDefinition? Resolve(string normalizedLabel) => _map.GetValueOrDefault(normalizedLabel);
}

/// <summary>CommonMark inline parser (delimiter stack algorithm) with the GFM and MarkText extensions.</summary>
public ref struct InlineParser
{
    private sealed class Delimiter
    {
        public required char Char;
        public required int OriginalCount;
        public required InlineNode Node;
        public bool CanOpen, CanClose;
        public Delimiter? Previous, Next;
        public int Position;
        public int Count => Node.End - Node.Start;
    }

    private sealed class Bracket
    {
        public required InlineNode Node;
        public required Delimiter? PreviousDelimiter;
        public required Bracket? Previous;
        public bool Image, Active = true, BracketAfter;
    }

    private const string Specials = "\n\\`*_[]!<&";

    private readonly string _text;
    private readonly ReadOnlySpan<char> _s;
    private readonly MarkdownOptions _options;
    private readonly ILinkResolver? _links;
    private readonly SearchValues<char> _special;
    private InlineNode _root;
    private Delimiter? _delimiters;
    private Bracket? _brackets;
    private int _pos;
    private readonly int _end;

    // A run length whose closer was searched once and not found has none further on either. Keeps scanning linear.
    private ulong _missingBackticks;
    private bool _missingDollar, _missingDoubleDollar;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SearchValues<char>> s_specials = new();

    private InlineParser(string text, int start, int end, MarkdownOptions options, ILinkResolver? links)
    {
        _text = text;
        _s = text.AsSpan(0, end);
        _pos = start;
        _end = end;
        _options = options;
        _links = links;
        _root = new InlineNode(InlineKind.Text, start, end);
        string set = Specials + "~";
        if (options.TexMathDollars || options.TexMathGfm) set += "$";
        if (options.Highlight) set += "=";
        if (options.SuperSubScript) set += "^";
        if (options.Emoji || options.ExtendedAutolinks) set += ":";
        if (options.InlineDiff) set += "{";
        _special = s_specials.GetOrAdd(set, static s => SearchValues.Create(s));
    }

    public static InlineNode[] Parse(string text, MarkdownOptions options, ILinkResolver? links = null) =>
        text.Length == 0 ? [] : ParseRange(text, 0, text.Length, options, links);

    /// <summary>Parses a part of a text. Node offsets count from the start of the whole text.</summary>
    public static InlineNode[] ParseRange(string text, int start, int end, MarkdownOptions options, ILinkResolver? links)
    {
        var parser = new InlineParser(text, start, end, options, links);
        parser.Run();
        return parser.Finish(parser._root, insideLink: false);
    }

    private void Run()
    {
        while (_pos < _end)
        {
            int skip = _s[_pos..].IndexOfAny(_special);
            if (skip != 0)
            {
                int next = skip < 0 ? _end : _pos + skip;
                AddText(_pos, next);
                _pos = next;
                if (_pos >= _end) break;
            }
            int before = _pos;
            Step(_s[_pos]);
            if (_pos == before)
            {
                AddText(_pos, _pos + 1);
                _pos++;
            }
        }
        ProcessEmphasis(null);
    }

    private readonly void AddText(int start, int end)
    {
        if (end <= start) return;
        if (_root.Last is { Kind: InlineKind.Text } last && last.End == start && last.Literal is null)
        {
            last.End = last.ContentEnd = end;
            return;
        }
        _root.Append(new InlineNode(InlineKind.Text, start, end));
    }

    private readonly InlineNode Add(InlineKind kind, int start, int end, int contentStart, int contentEnd)
    {
        var node = new InlineNode(kind, start, end) { ContentStart = contentStart, ContentEnd = contentEnd };
        _root.Append(node);
        return node;
    }

    private void Step(char c)
    {
        switch (c)
        {
            case '\n': ParseNewline(); break;
            case '\\': ParseBackslash(); break;
            case '`': ParseCode(); break;
            case '*' or '_': ParseDelimiterRun(c); break;
            case '~': ParseTilde(); break;
            case '=':
                if (RunLength('=') == 2) ParseDelimiterRun('=');
                else SkipRun('=');
                break;
            case '^':
                if (!ParseScript('^', InlineKind.Superscript)) SkipRun('^');
                break;
            case '[':
                if (_options.InlineDiff && ParseDiff('[', ']')) break;
                if (_options.Footnotes && ParseFootnoteReference()) break;
                PushBracket(image: false);
                break;
            case '!':
                if (_pos + 1 < _end && _s[_pos + 1] == '[') PushBracket(image: true);
                break;
            case ']': ParseCloseBracket(); break;
            case '<': ParseLessThan(); break;
            case '&':
            {
                int length = InlineText.DecodeEntity(_s, _pos, out string decoded);
                if (length == 0) break;
                Add(InlineKind.Entity, _pos, _pos + length, _pos, _pos + length).Literal = decoded;
                _pos += length;
                break;
            }
            case '$': ParseDollar(); break;
            case ':': ParseColon(); break;
            case '{': ParseDiff('{', '}'); break;
        }
    }

    private readonly int RunLength(char c)
    {
        int i = _pos;
        while (i < _end && _s[i] == c) i++;
        return i - _pos;
    }

    private void SkipRun(char c)
    {
        int length = RunLength(c);
        AddText(_pos, _pos + length);
        _pos += length;
    }

    private void ParseNewline()
    {
        int start = _pos;
        bool hard = false;
        // Trailing blanks of the line belong to the break. They were added as text before the newline was seen.
        if (_root.Last is { Kind: InlineKind.Text } last && last.End == _pos)
        {
            int trimmed = last.End;
            while (trimmed > last.Start && _s[trimmed - 1] is ' ' or '\t') trimmed--;
            if (trimmed < last.End)
            {
                hard = last.End - trimmed >= 2 && _s[last.End - 1] == ' ' && _s[last.End - 2] == ' ';
                start = trimmed;
                if (trimmed == last.Start) InlineNode.Unlink(_root, last);
                else last.End = last.ContentEnd = trimmed;
            }
        }
        _pos++;
        Add(hard ? InlineKind.HardBreak : InlineKind.SoftBreak, start, _pos, start, _pos);
    }

    private void ParseBackslash()
    {
        if (_pos + 1 >= _end) return;
        char next = _s[_pos + 1];
        if (next == '\n')
        {
            Add(InlineKind.HardBreak, _pos, _pos + 2, _pos, _pos + 2);
            _pos += 2;
            return;
        }
        if (_options.TexMathDoubleBackslash && next == '\\' && _pos + 2 < _end && _s[_pos + 2] is '(' or '[')
        {
            bool display = _s[_pos + 2] == '[';
            int close = _s[(_pos + 3)..].IndexOf(display ? @"\\]" : @"\\)");
            if (close > 0)
            {
                AddMath(display, _pos, 3, _pos + 3 + close, 3);
                return;
            }
        }
        if (_options.TexMathSingleBackslash && next is '(' or '[')
        {
            char closer = next == '(' ? ')' : ']';
            for (int i = _pos + 2; i + 1 < _end; i++)
            {
                if (_s[i] != '\\') continue;
                if (_s[i + 1] == closer)
                {
                    if (i == _pos + 2) break;
                    AddMath(next == '[', _pos, 2, i, 2);
                    return;
                }
                i++;
            }
        }
        if (!LinkSyntax.IsEscapable(next)) return;
        Add(InlineKind.Escape, _pos, _pos + 2, _pos + 1, _pos + 2).Literal = next.ToString();
        _pos += 2;
    }

    private void AddMath(bool display, int start, int openLength, int contentEnd, int closeLength)
    {
        var node = Add(display ? InlineKind.DisplayMath : InlineKind.Math, start, contentEnd + closeLength, start + openLength, contentEnd);
        node.Literal = _text.Substring(node.ContentStart, node.ContentEnd - node.ContentStart);
        _pos = node.End;
    }

    private void ParseCode()
    {
        int length = RunLength('`');
        int after = _pos + length;
        if (length >= 64 || (_missingBackticks & (1UL << length)) == 0)
        {
            int i = after;
            while (i < _end)
            {
                int found = _s[i..].IndexOf('`');
                if (found < 0) break;
                i += found;
                int run = i;
                while (run < _end && _s[run] == '`') run++;
                if (run - i == length)
                {
                    var node = Add(InlineKind.Code, _pos, run, after, i);
                    string code = _text.Substring(after, i - after).Replace('\n', ' ');
                    if (code.Length >= 2 && code[0] == ' ' && code[^1] == ' ' && code.AsSpan().ContainsAnyExcept(' ')) code = code[1..^1];
                    node.Literal = code;
                    _pos = run;
                    return;
                }
                i = run;
            }
            if (length < 64) _missingBackticks |= 1UL << length;
        }
        AddText(_pos, after);
        _pos = after;
    }

    // ---- Emphasis ----------------------------------------------------------------------------------------------

    private static bool IsCjk(Rune r) => r.Value is >= 0x2E80 and <= 0x9FFF or >= 0xAC00 and <= 0xD7AF or >= 0xF900 and <= 0xFAFF
        or >= 0xFE30 and <= 0xFE4F or >= 0xFF00 and <= 0xFFEF or >= 0x20000 and <= 0x3FFFF;

    private static bool IsPunctuation(Rune r) => Rune.GetUnicodeCategory(r) is
        UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation
        or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation
        or UnicodeCategory.OtherPunctuation or UnicodeCategory.MathSymbol or UnicodeCategory.CurrencySymbol
        or UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol;

    private void ParseDelimiterRun(char c)
    {
        int length = RunLength(c), after = _pos + length;
        var newline = new Rune('\n');
        if (_pos == 0 || Rune.DecodeLastFromUtf16(_s[.._pos], out var previous, out _) != OperationStatus.Done) previous = newline;
        if (after >= _end || Rune.DecodeFromUtf16(_s[after..], out var next, out _) != OperationStatus.Done) next = newline;

        bool previousSpace = Rune.IsWhiteSpace(previous), nextSpace = Rune.IsWhiteSpace(next);
        bool previousPunctuation = IsPunctuation(previous), nextPunctuation = IsPunctuation(next);
        bool cjk = _options.CjkEmphasis;
        bool leftFlanking = !nextSpace && (!nextPunctuation || previousSpace || previousPunctuation || (cjk && (IsCjk(previous) || IsCjk(next))));
        bool rightFlanking = !previousSpace && (!previousPunctuation || nextSpace || nextPunctuation || (cjk && (IsCjk(next) || IsCjk(previous))));

        bool canOpen, canClose;
        if (c == '_')
        {
            canOpen = leftFlanking && (!rightFlanking || previousPunctuation);
            canClose = rightFlanking && (!leftFlanking || nextPunctuation);
        }
        else
        {
            canOpen = leftFlanking;
            canClose = rightFlanking;
        }

        var node = new InlineNode(InlineKind.Text, _pos, after) { Literal = string.Empty };
        _root.Append(node);
        if (canOpen || canClose)
        {
            var delimiter = new Delimiter
            {
                Char = c, OriginalCount = length, Node = node, CanOpen = canOpen, CanClose = canClose, Previous = _delimiters, Position = _pos,
            };
            if (_delimiters is not null) _delimiters.Next = delimiter;
            _delimiters = delimiter;
        }
        _pos = after;
    }

    private void ParseTilde()
    {
        int length = RunLength('~');
        if (length == 1 && _options.SuperSubScript)
        {
            if (!ParseScript('~', InlineKind.Subscript)) SkipRun('~');
        }
        else if (length <= 2) ParseDelimiterRun('~');
        else SkipRun('~');
    }

    /// <summary>^sup^ and ~sub~ hold no blanks unless they are escaped.</summary>
    private bool ParseScript(char marker, InlineKind kind)
    {
        if (RunLength(marker) != 1) return false;
        for (int i = _pos + 1; i < _end; i++)
        {
            char c = _s[i];
            if (c == '\\' && i + 1 < _end) { i++; continue; }
            if (char.IsWhiteSpace(c)) return false;
            if (c != marker) continue;
            if (i == _pos + 1 || (i + 1 < _end && _s[i + 1] == marker)) return false;
            var node = Add(kind, _pos, i + 1, _pos + 1, i);
            node.Children = ParseRange(_text, _pos + 1, i, _options, _links);
            _pos = i + 1;
            return true;
        }
        return false;
    }

    private void RemoveDelimiter(Delimiter d)
    {
        if (d.Previous is not null) d.Previous.Next = d.Next;
        if (d.Next is null) _delimiters = d.Previous;
        else d.Next.Previous = d.Previous;
    }

    private void ProcessEmphasis(Delimiter? bottom)
    {
        // Lower bounds per closer class: character × can-open × length mod 3.
        Span<int> floor = stackalloc int[4 * 6];
        int low = bottom is null ? -1 : bottom.Position;
        floor.Fill(low);

        var closer = _delimiters;
        while (closer is not null && closer.Previous != bottom) closer = closer.Previous;

        while (closer is not null)
        {
            if (!closer.CanClose)
            {
                closer = closer.Next;
                continue;
            }
            int slot = (closer.Char switch { '*' => 0, '_' => 1, '~' => 2, _ => 3 }) * 6 + (closer.CanOpen ? 3 : 0) + closer.OriginalCount % 3;
            var opener = closer.Previous;
            bool found = false;
            while (opener is not null && opener != bottom && opener.Position > floor[slot])
            {
                if (opener.CanOpen && opener.Char == closer.Char)
                {
                    if (closer.Char is '~' or '=')
                    {
                        if (opener.Count == closer.Count) { found = true; break; }
                    }
                    else if (!((closer.CanOpen || opener.CanClose) && closer.OriginalCount % 3 != 0 && (opener.OriginalCount + closer.OriginalCount) % 3 == 0))
                    {
                        found = true;
                        break;
                    }
                }
                opener = opener.Previous;
            }

            var old = closer;
            if (!found)
            {
                floor[slot] = old.Previous is null || old.Previous == bottom ? low : old.Previous.Position;
                closer = closer.Next;
                if (!old.CanOpen) RemoveDelimiter(old);
                continue;
            }

            int use;
            InlineKind kind;
            if (closer.Char == '~') { use = closer.Count; kind = InlineKind.Strike; }
            else if (closer.Char == '=') { use = 2; kind = InlineKind.Highlight; }
            else
            {
                use = closer.Count >= 2 && opener!.Count >= 2 ? 2 : 1;
                kind = use == 2 ? InlineKind.Strong : InlineKind.Emphasis;
            }

            var openNode = opener!.Node;
            var closeNode = closer.Node;
            var node = new InlineNode(kind, openNode.End - use, closeNode.Start + use) { ContentStart = openNode.End, ContentEnd = closeNode.Start };
            openNode.End -= use;
            openNode.ContentEnd = openNode.End;
            closeNode.Start += use;
            closeNode.ContentStart = closeNode.Start;

            var move = openNode.Next;
            while (move is not null && move != closeNode)
            {
                var next = move.Next;
                InlineNode.Unlink(_root, move);
                node.Append(move);
                move = next;
            }
            InlineNode.InsertAfter(_root, openNode, node);

            for (var between = closer.Previous; between is not null && between != opener;)
            {
                var previous = between.Previous;
                RemoveDelimiter(between);
                between = previous;
            }
            if (openNode.End == openNode.Start)
            {
                InlineNode.Unlink(_root, openNode);
                RemoveDelimiter(opener);
            }
            if (closeNode.End == closeNode.Start)
            {
                InlineNode.Unlink(_root, closeNode);
                var next = closer.Next;
                RemoveDelimiter(closer);
                closer = next;
            }
        }
        while (_delimiters is not null && _delimiters != bottom) RemoveDelimiter(_delimiters);
    }

    // ---- Links and images --------------------------------------------------------------------------------------

    private void PushBracket(bool image)
    {
        int length = image ? 2 : 1;
        var node = new InlineNode(InlineKind.Text, _pos, _pos + length) { Literal = string.Empty };
        _root.Append(node);
        if (_brackets is not null) _brackets.BracketAfter = true;
        _brackets = new Bracket { Node = node, PreviousDelimiter = _delimiters, Previous = _brackets, Image = image };
        _pos += length;
    }

    private void ParseCloseBracket()
    {
        int start = _pos;
        var opener = _brackets;
        if (opener is null) return;
        if (!opener.Active)
        {
            _brackets = opener.Previous;
            return;
        }

        int after = start + 1, contentStart = opener.Node.End;
        string? url = null, title = null;
        bool reference = false;
        int end = -1;

        if (after < _end && _s[after] == '(')
        {
            int i = LinkSyntax.SkipSpaceAndNewline(_s, after + 1);
            int destinationEnd = LinkSyntax.ScanDestination(_s, i, out int from, out int to);
            if (destinationEnd >= 0)
            {
                int j = LinkSyntax.SkipSpaceAndNewline(_s, destinationEnd);
                if (j > destinationEnd)
                {
                    int titleEnd = LinkSyntax.ScanTitle(_s, j);
                    if (titleEnd > 0)
                    {
                        title = InlineText.Unescape(_text.Substring(j + 1, titleEnd - j - 2));
                        j = LinkSyntax.SkipSpaceAndNewline(_s, titleEnd);
                    }
                }
                if (j < _end && _s[j] == ')')
                {
                    url = InlineText.Unescape(_text[from..to]);
                    end = j + 1;
                }
                else title = null;
            }
        }

        if (end < 0)
        {
            int labelEnd = LinkSyntax.ScanLabel(_s, after);
            ReadOnlySpan<char> label = default;
            int referenceEnd = after;
            if (labelEnd > after + 2)
            {
                label = _s[(after + 1)..(labelEnd - 1)];
                referenceEnd = labelEnd;
            }
            else if (!opener.BracketAfter && start - contentStart <= LinkSyntax.MaxLabel)
            {
                label = _s[contentStart..start];
                if (labelEnd == after + 2) referenceEnd = labelEnd;
            }
            if (label.Length > 0 && !label.IsWhiteSpace() && _links?.Resolve(LinkSyntax.NormalizeLabel(label)) is { } definition)
            {
                url = definition.Url;
                title = definition.Title;
                reference = true;
                end = referenceEnd;
            }
        }

        if (end < 0)
        {
            _brackets = opener.Previous;
            return;
        }

        var node = new InlineNode(opener.Image ? InlineKind.Image : InlineKind.Link, opener.Node.Start, end)
        {
            ContentStart = contentStart, ContentEnd = start, Url = url, Title = title, IsReference = reference,
        };
        // Emphasis inside the brackets is resolved before the content moves into the link.
        ProcessEmphasis(opener.PreviousDelimiter);
        for (var move = opener.Node.Next; move is not null;)
        {
            var next = move.Next;
            InlineNode.Unlink(_root, move);
            node.Append(move);
            move = next;
        }
        InlineNode.Unlink(_root, opener.Node);
        _root.Append(node);
        _brackets = opener.Previous;
        if (!opener.Image)
        {
            for (var b = _brackets; b is not null; b = b.Previous)
                if (!b.Image) b.Active = false;
        }
        _pos = end;
    }

    private bool ParseFootnoteReference()
    {
        if (_pos + 3 >= _end || _s[_pos + 1] != '^') return false;
        int close = _s[(_pos + 2)..].IndexOfAny(" \t\n[]^");
        if (close <= 0 || _s[_pos + 2 + close] != ']') return false;
        int end = _pos + 3 + close;
        Add(InlineKind.FootnoteReference, _pos, end, _pos + 2, end - 1).Literal = _text.Substring(_pos + 2, close);
        _pos = end;
        return true;
    }

    private bool ParseDiff(char open, char close)
    {
        if (_pos + 4 >= _end || _s[_pos + 1] is not ('+' or '-')) return false;
        char mark = _s[_pos + 1];
        ReadOnlySpan<char> closer = [mark, close];
        int length = _s[(_pos + 2)..].IndexOf(closer);
        if (length <= 0) return false;
        var content = _s.Slice(_pos + 2, length);
        if (content.IsWhiteSpace() || content.Contains('\n')) return false;
        var node = Add(mark == '+' ? InlineKind.DiffAddition : InlineKind.DiffDeletion, _pos, _pos + 4 + length, _pos + 2, _pos + 2 + length);
        node.Children = ParseRange(_text, node.ContentStart, node.ContentEnd, _options, _links);
        _pos = node.End;
        return true;
    }

    // ---- Angle brackets, math, emoji, URLs ---------------------------------------------------------------------

    private void ParseLessThan()
    {
        int length = AngleLinkLength(_s[_pos..], out bool mail);
        if (length > 0)
        {
            var node = Add(InlineKind.AutoLink, _pos, _pos + length, _pos + 1, _pos + length - 1);
            node.Literal = _text.Substring(node.ContentStart, length - 2);
            node.Url = mail ? "mailto:" + node.Literal : node.Literal;
            _pos += length;
            return;
        }
        length = HtmlSyntax.InlineLength(_s[_pos..]);
        if (length == 0) return;
        Add(InlineKind.Html, _pos, _pos + length, _pos, _pos + length).Literal = _text.Substring(_pos, length);
        _pos += length;
    }

    private static int AngleLinkLength(ReadOnlySpan<char> s, out bool mail)
    {
        mail = false;
        int close = s.IndexOfAny("> \n\t");
        if (close < 3 || s[close] != '>') return 0;
        var body = s[1..close];
        int colon = body.IndexOf(':');
        if (colon is >= 2 and <= 32 && char.IsAsciiLetter(body[0]) && !body.Contains('<'))
        {
            bool scheme = true;
            foreach (char c in body[..colon]) scheme &= char.IsAsciiLetterOrDigit(c) || c is '+' or '.' or '-';
            if (scheme) return close + 1;
        }
        int at = body.IndexOf('@');
        if (at <= 0) return 0;
        foreach (char c in body[..at]) if (!IsMailLocal(c)) return 0;
        if (!IsDomain(body[(at + 1)..])) return 0;
        mail = true;
        return close + 1;
    }

    private static bool IsMailLocal(char c) => char.IsAsciiLetterOrDigit(c) || ".!#$%&'*+/=?^_`{|}~-".Contains(c);

    private static bool IsDomain(ReadOnlySpan<char> domain)
    {
        foreach (var range in MemoryExtensions.Split(domain, '.'))
        {
            var part = domain[range];
            if (part.Length is 0 or > 63 || part[0] == '-' || part[^1] == '-') return false;
            foreach (char c in part) if (!char.IsAsciiLetterOrDigit(c) && c != '-') return false;
        }
        return domain.Length > 0;
    }

    private void ParseDollar()
    {
        int length = RunLength('$');
        if (_options.TexMathGfm && length == 1 && _pos + 1 < _end && _s[_pos + 1] == '`')
        {
            int close = _s[(_pos + 2)..].IndexOf("`$");
            if (close > 0)
            {
                AddMath(false, _pos, 2, _pos + 2 + close, 2);
                return;
            }
        }
        if (!_options.TexMathDollars || length > 2) { SkipRun('$'); return; }

        if (length == 2)
        {
            if (!_missingDoubleDollar)
            {
                for (int i = _pos + 2; i + 1 < _end; i++)
                {
                    if (_s[i] == '\\') { i++; continue; }
                    if (_s[i] != '$' || _s[i + 1] != '$') continue;
                    if (i > _pos + 2 && !(i + 2 < _end && _s[i + 2] == '$'))
                    {
                        AddMath(true, _pos, 2, i, 2);
                        return;
                    }
                    break;
                }
                _missingDoubleDollar = true;
            }
            SkipRun('$');
            return;
        }

        // pandoc's rules keep prices such as "$13B to $24B" out: no blank inside either dollar, no digit after the closer.
        if (_missingDollar || _pos + 1 >= _end || char.IsWhiteSpace(_s[_pos + 1])) return;
        for (int i = _pos + 1; i < _end; i++)
        {
            if (_s[i] == '\\') { i++; continue; }
            if (_s[i] != '$') continue;
            if (char.IsWhiteSpace(_s[i - 1])) return;
            if (i + 1 < _end && (char.IsAsciiDigit(_s[i + 1]) || _s[i + 1] == '$')) return;
            AddMath(false, _pos, 1, i, 1);
            return;
        }
        _missingDollar = true;
    }

    private void ParseColon()
    {
        if (_options.Emoji && (_pos == 0 || !char.IsAsciiLetterOrDigit(_s[_pos - 1])))
        {
            int i = _pos + 1;
            while (i < _end && i - _pos < 48 && (char.IsAsciiLetterLower(_s[i]) || char.IsAsciiDigit(_s[i]) || _s[i] is '_' or '+' or '-')) i++;
            if (i < _end && _s[i] == ':' && i > _pos + 1 && InlineText.EmojiFor(_s[(_pos + 1)..i]) is { } emoji)
            {
                Add(InlineKind.Emoji, _pos, i + 1, _pos + 1, i).Literal = emoji;
                _pos = i + 1;
                return;
            }
        }
        if (!_options.ExtendedAutolinks || _brackets is not null || _pos + 3 >= _end || _s[_pos + 1] != '/' || _s[_pos + 2] != '/') return;
        if (_root.Last is not { Kind: InlineKind.Text } last || last.End != _pos) return;
        int schemeLength = SchemeBefore(_s[last.Start.._pos]);
        if (schemeLength == 0) return;
        int start = _pos - schemeLength;
        int end = BareUrlEnd(_s, _pos + 3, requireDot: false);
        if (end < 0) return;
        if (start == last.Start) InlineNode.Unlink(_root, last);
        else last.End = last.ContentEnd = start;
        var node = Add(InlineKind.BareLink, start, end, start, end);
        node.Url = node.Literal = _text[start..end];
        _pos = end;
    }

    private static readonly string[] s_schemes = ["https", "http", "ftp"];

    private static int SchemeBefore(ReadOnlySpan<char> s)
    {
        foreach (string scheme in s_schemes)
        {
            if (!s.EndsWith(scheme, StringComparison.OrdinalIgnoreCase)) continue;
            if (s.Length == scheme.Length || !char.IsAsciiLetterOrDigit(s[s.Length - scheme.Length - 1])) return scheme.Length;
        }
        return 0;
    }

    /// <summary>End of a GFM extended autolink whose host starts at <paramref name="host"/>, or -1.</summary>
    private static int BareUrlEnd(ReadOnlySpan<char> s, int host, bool requireDot)
    {
        int i = host, lastDot = -1, underscoreAt = -1, previousDot = -1;
        while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '-' or '_' or '.'))
        {
            if (s[i] == '.') { previousDot = lastDot; lastDot = i; }
            else if (s[i] == '_') underscoreAt = i;
            i++;
        }
        if (i == host || s[host] == '.') return -1;
        while (i > host && s[i - 1] == '.') i--;
        if (requireDot && s[host..i].IndexOf('.') < 0) return -1;
        // No underscore in the last two labels of the host.
        if (underscoreAt > Math.Max(previousDot, -1) && underscoreAt >= 0) return -1;

        int end = i;
        while (end < s.Length && !char.IsWhiteSpace(s[end]) && s[end] != '<' && !IsUrlStop(s[end])) end++;
        while (end > host)
        {
            char c = s[end - 1];
            if (c is '?' or '!' or '.' or ',' or ':' or '*' or '_' or '~' or '\'' or '"') { end--; continue; }
            if (c == ')')
            {
                var url = s[host..end];
                if (url.Count(')') > url.Count('(')) { end--; continue; }
            }
            if (c == ';')
            {
                int amp = end - 2;
                while (amp > host && char.IsAsciiLetterOrDigit(s[amp])) amp--;
                if (s[amp] == '&' && amp < end - 2) { end = amp; continue; }
                end--;
                continue;
            }
            break;
        }
        return end;
    }

    // Full-width punctuation ends a URL in Chinese and Japanese prose, where no blank separates the two.
    private static bool IsUrlStop(char c) => c is '，' or '。' or '、' or '；' or '：' or '？' or '！' or '（' or '）' or '《' or '》' or '“' or '”' or '「' or '」' or '【' or '】';

    // ---- Result ------------------------------------------------------------------------------------------------

    private readonly InlineNode[] Finish(InlineNode parent, bool insideLink)
    {
        var result = new List<InlineNode>();
        InlineNode? text = null;
        for (var node = parent.First; node is not null; node = node.Next)
        {
            if (node.Kind == InlineKind.Text)
            {
                if (node.Start == node.End) continue;
                node.Literal = null;
                if (text is not null && text.End == node.Start)
                {
                    text.End = text.ContentEnd = node.End;
                    continue;
                }
                FlushText(result, ref text, insideLink);
                text = node;
                continue;
            }
            FlushText(result, ref text, insideLink);
            if (node.First is not null) node.Children = Finish(node, insideLink || node.Kind is InlineKind.Link or InlineKind.Image);
            result.Add(node);
        }
        FlushText(result, ref text, insideLink);
        return [.. result];
    }

    private readonly void FlushText(List<InlineNode> into, ref InlineNode? text, bool insideLink)
    {
        if (text is null) return;
        var node = text;
        text = null;
        if (insideLink || !_options.ExtendedAutolinks || !MayHoldLink(_s[node.Start..node.End]))
        {
            into.Add(node);
            return;
        }
        int from = node.Start, at = node.Start;
        while (at < node.End)
        {
            int next = _s[at..node.End].IndexOfAny("wW@:");
            if (next < 0) break;
            at += next;
            int start = -1, end = -1;
            string prefix = string.Empty;
            if (_s[at] is 'w' or 'W')
            {
                if (_s[at..node.End].StartsWith("www.", StringComparison.OrdinalIgnoreCase) && IsLinkBoundary(at))
                {
                    end = Math.Min(BareUrlEnd(_s[..node.End], at + 4, requireDot: false), node.End);
                    start = at;
                    prefix = "http://";
                }
            }
            else if (_s[at] == '@')
            {
                (start, end) = MailAround(at, from, node.End);
                prefix = "mailto:";
            }
            else if (at + 3 < node.End && _s[at + 1] == '/' && _s[at + 2] == '/')
            {
                int scheme = SchemeBefore(_s[from..at]);
                if (scheme > 0)
                {
                    start = at - scheme;
                    end = BareUrlEnd(_s[..node.End], at + 3, requireDot: false);
                }
            }
            if (end <= start || start < 0) { at++; continue; }
            if (start > from) into.Add(new InlineNode(InlineKind.Text, from, start));
            string literal = _text[start..end];
            into.Add(new InlineNode(InlineKind.BareLink, start, end) { Literal = literal, Url = prefix + literal });
            from = at = end;
        }
        if (from == node.Start) into.Add(node);
        else if (from < node.End) into.Add(new InlineNode(InlineKind.Text, from, node.End));
    }

    private static bool MayHoldLink(ReadOnlySpan<char> s) =>
        s.Contains('@') || s.Contains("://", StringComparison.Ordinal) || s.Contains("www.", StringComparison.OrdinalIgnoreCase);

    private readonly bool IsLinkBoundary(int at) => at == 0 || char.IsWhiteSpace(_s[at - 1]) || _s[at - 1] is '*' or '_' or '~' or '(' || _s[at - 1] > 127;

    private readonly (int Start, int End) MailAround(int at, int low, int high)
    {
        int start = at;
        while (start > low && (char.IsAsciiLetterOrDigit(_s[start - 1]) || _s[start - 1] is '.' or '-' or '_' or '+')) start--;
        if (start == at) return (-1, -1);
        int end = at + 1, dots = 0;
        while (end < high && (char.IsAsciiLetterOrDigit(_s[end]) || _s[end] is '-' or '_' or '.'))
        {
            if (_s[end] == '.')
            {
                if (end + 1 >= high || !char.IsAsciiLetterOrDigit(_s[end + 1])) break;
                dots++;
            }
            end++;
        }
        if (dots == 0 || _s[end - 1] is '-' or '_') return (-1, -1);
        return (start, end);
    }
}
