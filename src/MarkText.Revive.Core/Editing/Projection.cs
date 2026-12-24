using System.Text;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Editing;

[Flags]
public enum InlineStyle : uint
{
    None = 0, Bold = 1, Italic = 1 << 1, Strike = 1 << 2, Underline = 1 << 3, Code = 1 << 4, Link = 1 << 5, Highlight = 1 << 6,
    Superscript = 1 << 7, Subscript = 1 << 8, Marker = 1 << 9, Keyboard = 1 << 10, Addition = 1 << 11, Deletion = 1 << 12,
    MathSource = 1 << 13, Tag = 1 << 14, Small = 1 << 15, Definition = 1 << 16, Decoded = 1 << 17,
}

public enum InlineObject : byte { None, Image, Math, DisplayMath }

/// <summary>
/// A stretch of display text and the source text it stands for. When both lengths are equal the characters correspond
/// one to one. Otherwise the run is atomic: hidden syntax, a decoded entity, a picture or a formula.
/// </summary>
public readonly record struct ProjectionRun(
    int DisplayStart, int DisplayLength, int Start, int Length, InlineStyle Style,
    InlineNode? Node = null, InlineObject Object = InlineObject.None, string? Color = null)
{
    public int DisplayEnd => DisplayStart + DisplayLength;
    public int End => Start + Length;
    public bool IsIdentity => DisplayLength == Length && Object == InlineObject.None && (Style & InlineStyle.Decoded) == 0;
}

public readonly record struct ProjectionOptions(bool SoftBreakAsSpace = false, bool ShowAllMarkers = false, bool RenderHtml = true, bool IsTableCell = false);

/// <summary>
/// What the reader sees of one piece of source text: syntax markers are hidden unless a caret touches their token. Offsets
/// called "index" count in the source text of the unit, offsets called "display" count in <see cref="Display"/>.
/// </summary>
public sealed class Projection
{
    public const char ObjectCharacter = '\uFFFC';

    private readonly List<(int Start, int End)> _tokens;

    private Projection(string source, string display, ProjectionRun[] runs, List<(int, int)> tokens, long revealed)
    {
        Source = source;
        Display = display;
        Runs = runs;
        _tokens = tokens;
        Revealed = revealed;
    }

    public string Source { get; }
    public string Display { get; }
    public ProjectionRun[] Runs { get; }

    /// <summary>Identifies which tokens show their markers. Equal keys for equal text mean an equal projection.</summary>
    public long Revealed { get; }

    public long RevealKey(int caretA, int caretB)
    {
        long key = 17;
        foreach (var (start, end) in _tokens)
            if (Touches(start, end, caretA, caretB)) key = key * 1_000_003 + start * 31L + end;
        return key;
    }

    private static bool Touches(int start, int end, int a, int b) => (a >= start && a <= end) || (b >= start && b <= end);

    /// <summary>Text shown exactly as written.</summary>
    public static Projection Plain(string text, InlineStyle style = InlineStyle.None) =>
        new(text, text, [new ProjectionRun(0, text.Length, 0, text.Length, style)], [], 17);

    /// <summary>Text shown as written with styles from a highlighter. Runs must cover the text in order.</summary>
    public static Projection Styled(string text, ProjectionRun[] runs) => new(text, text, runs, [], 17);

    /// <param name="nodes">Inline nodes of [contentStart, contentEnd). What surrounds them is block syntax, such as the "## " of a heading.</param>
    /// <param name="caretA">Caret positions that reveal the markers they touch, or -1.</param>
    /// <param name="caretB">Second position, for the other end of a selection.</param>
    public static Projection Inline(string text, IReadOnlyList<InlineNode> nodes, int contentStart, int contentEnd,
        int caretA, int caretB, ProjectionOptions options)
    {
        var builder = new Builder(text, caretA, caretB, options);
        if (contentStart > 0) builder.Marker(0, contentStart, 0, contentStart);
        builder.Root(nodes, contentEnd);
        if (contentEnd < text.Length)
        {
            if (string.IsNullOrWhiteSpace(text[contentEnd..])) builder.Identity(contentEnd, text.Length, InlineStyle.None, null, null);
            else builder.Marker(contentEnd, text.Length, contentEnd, text.Length);
        }
        return builder.Finish();
    }

    // ---- Mapping -----------------------------------------------------------------------------------------------

    public int ToDisplay(int index)
    {
        int low = 0, high = Runs.Length - 1;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (Runs[middle].End < index) low = middle + 1;
            else high = middle;
        }
        if (Runs.Length == 0) return 0;
        var run = Runs[low];
        if (run.IsIdentity) return run.DisplayStart + Math.Clamp(index - run.Start, 0, run.Length);
        return index <= run.Start ? run.DisplayStart : run.DisplayEnd;
    }

    /// <summary>Lowest and highest source index shown at a display position. They differ where hidden markers sit.</summary>
    public (int Low, int High) ToSource(int display)
    {
        int low = -1, high = -1;
        foreach (var run in Runs)
        {
            if (run.DisplayEnd < display) continue;
            if (run.DisplayStart > display) break;
            int first, last;
            if (run.IsIdentity) first = last = run.Start + display - run.DisplayStart;
            else if (run.DisplayLength == 0) (first, last) = (run.Start, run.End);
            else first = last = display == run.DisplayStart ? run.Start : run.End;
            if (low < 0) low = first;
            low = Math.Min(low, first);
            high = Math.Max(high, last);
        }
        return low < 0 ? (Source.Length, Source.Length) : (low, high);
    }

    /// <summary>Source index for a click: next to the character that was hit.</summary>
    /// <param name="trailing">The click was on the right half of the character before <paramref name="display"/>.</param>
    public int ToSourceAtHit(int display, bool trailing)
    {
        foreach (var run in Runs)
        {
            if (run.DisplayLength == 0) continue;
            if (trailing ? display > run.DisplayStart && display <= run.DisplayEnd : display >= run.DisplayStart && display < run.DisplayEnd)
                return run.IsIdentity ? run.Start + display - run.DisplayStart : display == run.DisplayStart ? run.Start : run.End;
        }
        var (low, high) = ToSource(display);
        return trailing ? low : high;
    }

    public ProjectionRun? RunAt(int display)
    {
        foreach (var run in Runs) if (display >= run.DisplayStart && display < run.DisplayEnd) return run;
        return null;
    }

    // ---- Construction ------------------------------------------------------------------------------------------

    private struct Builder(string text, int caretA, int caretB, ProjectionOptions options)
    {
        private readonly StringBuilder _display = new(text.Length);
        private readonly List<ProjectionRun> _runs = [];
        private readonly List<(int, int)> _tokens = [];
        private long _revealed = 17;
        private int _position;
        private bool _isAllDisplayMath;

        public readonly Projection Finish() => new(text, _display.ToString(), [.. _runs], _tokens, _revealed);

        private bool Token(int start, int end)
        {
            _tokens.Add((start, end));
            if (!Touches(start, end, caretA, caretB)) return options.ShowAllMarkers;
            _revealed = _revealed * 1_000_003 + start * 31L + end;
            return true;
        }

        public void Identity(int start, int end, InlineStyle style, InlineNode? node, string? color)
        {
            if (end <= start) return;
            _runs.Add(new ProjectionRun(_display.Length, end - start, start, end - start, style, node, Color: color));
            _display.Append(text, start, end - start);
            _position = end;
        }

        private void Hidden(int start, int end)
        {
            if (end <= start) return;
            _runs.Add(new ProjectionRun(_display.Length, 0, start, end - start, InlineStyle.Marker));
            _position = end;
        }

        private void Replaced(int start, int end, string shown, InlineStyle style, InlineNode node, InlineObject kind = InlineObject.None, string? color = null)
        {
            _runs.Add(new ProjectionRun(_display.Length, shown.Length, start, end - start, style | InlineStyle.Decoded, node, kind, color));
            _display.Append(shown);
            _position = Math.Max(_position, end);
        }

        private void Syntax(int start, int end, bool shown, InlineStyle style = InlineStyle.None)
        {
            if (shown) Identity(start, end, style | InlineStyle.Marker, null, null);
            else Hidden(start, end);
        }

        public void Marker(int start, int end, int tokenStart, int tokenEnd) => Syntax(start, end, Token(tokenStart, tokenEnd));

        /// <summary>The display style is used only in paragraphs that hold nothing but such formulas, as the original does.</summary>
        public void Root(IReadOnlyList<InlineNode> nodes, int end)
        {
            _isAllDisplayMath = !options.IsTableCell;
            foreach (var node in nodes)
                _isAllDisplayMath &= node.Kind is InlineKind.DisplayMath or InlineKind.SoftBreak or InlineKind.HardBreak || node.Kind == InlineKind.Text && text.AsSpan(node.Start, node.End - node.Start).IsWhiteSpace();
            Nodes(nodes, end, InlineStyle.None, null);
        }

        public void Nodes(IReadOnlyList<InlineNode> nodes, int end, InlineStyle style, string? color)
        {
            List<(int Open, int Close, HtmlTag Tag)>? pairs = options.RenderHtml ? PairTags(nodes) : null;
            var restore = new Stack<(int Close, InlineStyle Style, string? Color, bool Shown, string? Url, int FirstRun)>();
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                Identity(_position, node.Start, style, null, color);
                if (node.Kind == InlineKind.Html && options.RenderHtml)
                {
                    if (restore.Count > 0 && restore.Peek().Close == i)
                    {
                        var outer = restore.Pop();
                        Syntax(node.Start, node.End, outer.Shown, InlineStyle.Tag);
                        (style, color) = (outer.Style, outer.Color);
                        if (outer.Url is not null) AttachLink(outer.FirstRun, new InlineNode(InlineKind.Link, node.Start, node.End) { Url = outer.Url });
                        continue;
                    }
                    int pair = pairs is null ? -1 : pairs.FindIndex(p => p.Open == i);
                    if (pair >= 0)
                    {
                        var (_, close, tag) = pairs![pair];
                        bool shown = Token(node.Start, nodes[close].End);
                        restore.Push((close, style, color, shown, tag.Name == "a" ? tag["href"] : null, _runs.Count));
                        Syntax(node.Start, node.End, shown, InlineStyle.Tag);
                        (style, color) = (style | StyleOf(tag), ColorOf(tag) ?? color);
                        continue;
                    }
                }
                Node(node, style, color);
            }
            Identity(_position, end, style, null, color);
        }

        private void Node(InlineNode node, InlineStyle style, string? color)
        {
            switch (node.Kind)
            {
                case InlineKind.Text:
                    Identity(node.Start, node.End, style, null, color);
                    break;
                case InlineKind.SoftBreak:
                    if (options.SoftBreakAsSpace) Replaced(node.Start, node.End, " ", style, node);
                    else Identity(node.Start, node.End, style, null, color);
                    break;
                case InlineKind.HardBreak:
                    int newline = text.IndexOf('\n', node.Start);
                    if (text[node.Start] == '\\') Syntax(node.Start, newline, Token(node.Start, newline));
                    else Identity(node.Start, newline, style, null, color);
                    Identity(newline, node.End, style, null, color);
                    break;
                case InlineKind.Escape:
                    Syntax(node.Start, node.Start + 1, Token(node.Start, node.End));
                    Identity(node.Start + 1, node.End, style, null, color);
                    break;
                case InlineKind.Entity or InlineKind.Emoji:
                    if (Token(node.Start, node.End) || string.IsNullOrEmpty(node.Literal))
                        Identity(node.Start, node.End, style | InlineStyle.Marker, null, null);
                    else Replaced(node.Start, node.End, node.Literal, style, node, color: color);
                    break;
                case InlineKind.Code:
                    CodeSpan(node, style | InlineStyle.Code, color);
                    break;
                case InlineKind.Emphasis: Wrapped(node, style | InlineStyle.Italic, color); break;
                case InlineKind.Strong: Wrapped(node, style | InlineStyle.Bold, color); break;
                case InlineKind.Strike: Wrapped(node, style | InlineStyle.Strike, color); break;
                case InlineKind.Highlight: Wrapped(node, style | InlineStyle.Highlight, color); break;
                case InlineKind.Superscript: Wrapped(node, style | InlineStyle.Superscript, color); break;
                case InlineKind.Subscript: Wrapped(node, style | InlineStyle.Subscript, color); break;
                case InlineKind.DiffAddition: Wrapped(node, style | InlineStyle.Addition, color); break;
                case InlineKind.DiffDeletion: Wrapped(node, style | InlineStyle.Deletion, color); break;
                case InlineKind.Math or InlineKind.DisplayMath:
                    if (Token(node.Start, node.End) || string.IsNullOrWhiteSpace(node.Literal))
                    {
                        Identity(node.Start, node.ContentStart, InlineStyle.Marker | InlineStyle.MathSource, node, null);
                        Identity(node.ContentStart, node.ContentEnd, InlineStyle.MathSource, node, null);
                        Identity(node.ContentEnd, node.End, InlineStyle.Marker | InlineStyle.MathSource, node, null);
                    }
                    else
                    {
                        var kind = _isAllDisplayMath ? InlineObject.DisplayMath : InlineObject.Math;
                        Replaced(node.Start, node.End, ObjectText, style, node, kind, color);
                    }
                    break;
                case InlineKind.Image: Image(node, style); break;
                case InlineKind.Link:
                {
                    bool shown = Token(node.Start, node.End) || node.ContentStart == node.ContentEnd;
                    Syntax(node.Start, node.ContentStart, shown);
                    Nodes(node.Children, node.ContentEnd, style | InlineStyle.Link, color, node);
                    Syntax(node.ContentEnd, node.End, shown);
                    break;
                }
                case InlineKind.AutoLink:
                {
                    bool shown = Token(node.Start, node.End);
                    Syntax(node.Start, node.Start + 1, shown);
                    Identity(node.Start + 1, node.End - 1, style | InlineStyle.Link, node, color);
                    Syntax(node.End - 1, node.End, shown);
                    break;
                }
                case InlineKind.BareLink:
                    Identity(node.Start, node.End, style | InlineStyle.Link, node, color);
                    break;
                case InlineKind.FootnoteReference:
                {
                    bool shown = Token(node.Start, node.End);
                    var raised = style | InlineStyle.Superscript | InlineStyle.Link;
                    Syntax(node.Start, node.ContentStart, shown, InlineStyle.Superscript);
                    Identity(node.ContentStart, node.ContentEnd, raised, node, color);
                    Syntax(node.ContentEnd, node.End, shown, InlineStyle.Superscript);
                    break;
                }
                case InlineKind.Html: Html(node, style); break;
            }
        }

        private static readonly string ObjectText = ObjectCharacter.ToString();

        private void Nodes(IReadOnlyList<InlineNode> nodes, int end, InlineStyle style, string? color, InlineNode link)
        {
            int first = _runs.Count;
            Nodes(nodes, end, style, color);
            AttachLink(first, link);
        }

        /// <summary>Runs inside a link lead to the link, so clicks and tooltips need no second lookup.</summary>
        private readonly void AttachLink(int firstRun, InlineNode link)
        {
            for (int i = firstRun; i < _runs.Count; i++) if (_runs[i].Node is null) _runs[i] = _runs[i] with { Node = link };
        }

        private void Wrapped(InlineNode node, InlineStyle style, string? color)
        {
            bool shown = Token(node.Start, node.End);
            Syntax(node.Start, node.ContentStart, shown);
            Nodes(node.Children, node.ContentEnd, style, color);
            Syntax(node.ContentEnd, node.End, shown);
        }

        private void CodeSpan(InlineNode node, InlineStyle style, string? color)
        {
            bool shown = Token(node.Start, node.End);
            Syntax(node.Start, node.ContentStart, shown, InlineStyle.Code);
            if (shown || node.Literal is null || node.Literal.Length >= node.ContentEnd - node.ContentStart)
            {
                Identity(node.ContentStart, node.ContentEnd, style, node, color);
            }
            else
            {
                // The literal lost its padding spaces, or the backslash of "\|" inside a table.
                int from = node.ContentStart, to = node.ContentEnd;
                if (text[from] == ' ' && node.Literal[0] != ' ')
                {
                    Hidden(from, from + 1);
                    from++;
                    to--;
                }
                for (int at = from; at < to;)
                {
                    int escape = text.IndexOf("\\|", at, to - at, StringComparison.Ordinal);
                    if (escape < 0 || !options.IsTableCell)
                    {
                        Identity(at, to, style, node, color);
                        break;
                    }
                    Identity(at, escape, style, node, color);
                    Hidden(escape, escape + 1);
                    Identity(escape + 1, escape + 2, style, node, color);
                    at = escape + 2;
                }
                if (to < node.ContentEnd) Hidden(to, node.ContentEnd);
            }
            Syntax(node.ContentEnd, node.End, shown, InlineStyle.Code);
        }

        private void Image(InlineNode node, InlineStyle style)
        {
            if (Token(node.Start, node.End))
            {
                Identity(node.Start, node.End, InlineStyle.Marker, null, null);
                Replaced(node.End, node.End, ObjectText, style, node, InlineObject.Image);
            }
            else Replaced(node.Start, node.End, ObjectText, style, node, InlineObject.Image);
        }

        private void Html(InlineNode node, InlineStyle style)
        {
            var tag = options.RenderHtml ? HtmlTag.Parse(node.Literal) : null;
            bool shown = Token(node.Start, node.End);
            switch (tag)
            {
                case { Name: "br" }:
                    if (shown) Identity(node.Start, node.End, InlineStyle.Marker | InlineStyle.Tag, null, null);
                    if (shown) Replaced(node.End, node.End, "\n", style, node);
                    else Replaced(node.Start, node.End, "\n", style, node);
                    break;
                case { Name: "img", IsClosing: false }:
                    if (shown) Identity(node.Start, node.End, InlineStyle.Marker | InlineStyle.Tag, null, null);
                    if (shown) Replaced(node.End, node.End, ObjectText, style, node, InlineObject.Image);
                    else Replaced(node.Start, node.End, ObjectText, style, node, InlineObject.Image);
                    break;
                case null when options.RenderHtml && node.Literal!.StartsWith("<!--", StringComparison.Ordinal):
                    Syntax(node.Start, node.End, shown, InlineStyle.Tag);
                    break;
                default:
                    Identity(node.Start, node.End, InlineStyle.Marker | InlineStyle.Tag, null, null);
                    break;
            }
        }

        private static List<(int, int, HtmlTag)>? PairTags(IReadOnlyList<InlineNode> nodes)
        {
            List<(int, int, HtmlTag)>? pairs = null;
            List<(int Index, HtmlTag Tag)>? open = null;
            for (int i = 0; i < nodes.Count; i++)
            {
                if (nodes[i].Kind != InlineKind.Html || HtmlTag.Parse(nodes[i].Literal) is not { } tag || tag.IsSelfClosing) continue;
                if (!tag.IsClosing)
                {
                    if (IsRendered(tag.Name)) (open ??= []).Add((i, tag));
                    continue;
                }
                int match = open?.FindLastIndex(o => o.Tag.Name == tag.Name) ?? -1;
                if (match < 0) continue;
                (pairs ??= []).Add((open![match].Index, i, open[match].Tag));
                open.RemoveRange(match, open.Count - match);
            }
            return pairs;
        }

        private static bool IsRendered(string tag) => tag is "u" or "ins" or "b" or "strong" or "i" or "em" or "cite" or "dfn" or "var"
            or "s" or "del" or "strike" or "sub" or "sup" or "mark" or "kbd" or "code" or "samp" or "tt" or "small" or "a" or "span"
            or "font" or "q" or "abbr" or "big" or "bdo" or "bdi" or "label" or "center" or "ruby" or "rb" or "rt" or "rp" or "time" or "data";

        private static InlineStyle StyleOf(HtmlTag tag) => tag.Name switch
        {
            "u" or "ins" => InlineStyle.Underline,
            "b" or "strong" => InlineStyle.Bold,
            "i" or "em" or "cite" or "dfn" or "var" => InlineStyle.Italic,
            "s" or "del" or "strike" => InlineStyle.Strike,
            "sub" => InlineStyle.Subscript,
            "sup" or "rt" => InlineStyle.Superscript,
            "mark" => InlineStyle.Highlight,
            "kbd" => InlineStyle.Keyboard,
            "code" or "samp" or "tt" => InlineStyle.Code,
            "small" => InlineStyle.Small,
            "a" => InlineStyle.Link,
            _ => InlineStyle.None,
        };

        private static string? ColorOf(HtmlTag tag)
        {
            if (tag["color"] is { } color) return color;
            if (tag["style"] is not { } css) return null;
            foreach (var declaration in css.Split(';'))
            {
                int colon = declaration.IndexOf(':');
                if (colon > 0 && declaration.AsSpan(0, colon).Trim().Equals("color", StringComparison.OrdinalIgnoreCase))
                    return declaration[(colon + 1)..].Trim();
            }
            return null;
        }
    }
}
