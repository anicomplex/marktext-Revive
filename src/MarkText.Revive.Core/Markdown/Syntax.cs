using System.Buffers;
using System.Text;

namespace MarkText.Revive.Core.Markdown;

internal static class TableSyntax
{
    /// <summary>Returns null when the line is not a GFM delimiter row such as <c>| --- | :-: |</c>.</summary>
    public static ColumnAlignment[]? ParseDelimiterRow(ReadOnlySpan<char> line)
    {
        line = line.Trim(" \t");
        if (line.Length == 0) return null;
        if (line[0] == '|') line = line[1..];
        if (line.Length > 0 && line[^1] == '|') line = line[..^1];
        var result = new List<ColumnAlignment>(4);
        while (true)
        {
            int pipe = line.IndexOf('|');
            var cell = (pipe < 0 ? line : line[..pipe]).Trim(" \t");
            bool left = cell.Length > 0 && cell[0] == ':';
            if (left) cell = cell[1..];
            bool right = cell.Length > 0 && cell[^1] == ':';
            if (right) cell = cell[..^1];
            if (cell.Length == 0 || cell.ContainsAnyExcept('-')) return null;
            result.Add(left ? right ? ColumnAlignment.Center : ColumnAlignment.Left : right ? ColumnAlignment.Right : ColumnAlignment.None);
            if (pipe < 0) return [.. result];
            line = line[(pipe + 1)..];
        }
    }

    /// <summary>Splits a row on unescaped pipes into trimmed cells positioned from <paramref name="offset"/>.</summary>
    public static Segment[] SplitRow(string line, int offset)
    {
        int start = 0, end = line.Length;
        while (start < end && line[start] is ' ' or '\t') start++;
        while (end > start && line[end - 1] is ' ' or '\t') end--;
        if (start < end && line[start] == '|') start++;
        var cells = new List<Segment>(4);
        int from = start;
        for (int i = start; i < end; i++)
        {
            if (line[i] == '\\') { i++; continue; }
            if (line[i] != '|') continue;
            cells.Add(Trim(line, from, i, offset));
            from = i + 1;
        }
        if (from < end || cells.Count == 0) cells.Add(Trim(line, from, end, offset));
        return [.. cells];
    }

    private static Segment Trim(string line, int from, int to, int offset)
    {
        int start = from;
        while (start < to && line[start] is ' ' or '\t') start++;
        if (start == to)
        {
            // An empty cell keeps its caret one space after the pipe, where typed text reads naturally.
            int at = Math.Min(from + 1, to);
            return new Segment(offset + at, 0);
        }
        while (to > start && line[to - 1] is ' ' or '\t') to--;
        return new Segment(offset + start, to - start);
    }
}

internal static class HtmlSyntax
{
    private static readonly HashSet<string> s_blockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "base", "basefont", "blockquote", "body", "caption", "center", "col", "colgroup", "dd",
        "details", "dialog", "dir", "div", "dl", "dt", "fieldset", "figcaption", "figure", "footer", "form", "frame", "frameset",
        "h1", "h2", "h3", "h4", "h5", "h6", "head", "header", "hr", "html", "iframe", "legend", "li", "link", "main", "menu",
        "menuitem", "nav", "noframes", "ol", "optgroup", "option", "p", "param", "search", "section", "summary", "table", "tbody",
        "td", "tfoot", "th", "thead", "title", "tr", "track", "ul",
    };

    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> s_blockTagLookup =
        s_blockTags.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>Returns the CommonMark HTML block type (1-7) opened by the line, or 0.</summary>
    public static int StartsBlock(ReadOnlySpan<char> line, bool allowType7)
    {
        if (line.Length < 2) return 0;
        if (line.StartsWith("<!--")) return 2;
        if (line[1] == '?') return 3;
        if (line.StartsWith("<![CDATA[")) return 5;
        if (line[1] == '!') return line.Length > 2 && char.IsAsciiLetter(line[2]) ? 4 : 0;

        bool closing = line[1] == '/';
        int nameStart = closing ? 2 : 1, i = nameStart;
        while (i < line.Length && char.IsAsciiLetterOrDigit(line[i])) i++;
        if (i == nameStart) return 0;
        var name = line[nameStart..i];
        bool boundary = i == line.Length || line[i] is ' ' or '\t' or '>';
        if (!closing && boundary && (name.Equals("script", StringComparison.OrdinalIgnoreCase) || name.Equals("pre", StringComparison.OrdinalIgnoreCase)
            || name.Equals("style", StringComparison.OrdinalIgnoreCase) || name.Equals("textarea", StringComparison.OrdinalIgnoreCase))) return 1;
        if ((boundary || (line[i] == '/' && i + 1 < line.Length && line[i + 1] == '>')) && s_blockTagLookup.Contains(name)) return 6;
        if (!allowType7) return 0;
        int length = TagLength(line);
        return length > 0 && line[length..].Trim(" \t").Length == 0 ? 7 : 0;
    }

    public static bool EndsBlock(int type, ReadOnlySpan<char> line) => type switch
    {
        1 => line.Contains("</script>", StringComparison.OrdinalIgnoreCase) || line.Contains("</pre>", StringComparison.OrdinalIgnoreCase)
            || line.Contains("</style>", StringComparison.OrdinalIgnoreCase) || line.Contains("</textarea>", StringComparison.OrdinalIgnoreCase),
        2 => line.Contains("-->", StringComparison.Ordinal),
        3 => line.Contains("?>", StringComparison.Ordinal),
        4 => line.Contains('>'),
        5 => line.Contains("]]>", StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>Length of a complete open or closing tag at the start of the text, or 0.</summary>
    public static int TagLength(ReadOnlySpan<char> s)
    {
        if (s.Length < 3 || s[0] != '<') return 0;
        int i = 1;
        if (s[1] == '/')
        {
            i = 2;
            if (i >= s.Length || !char.IsAsciiLetter(s[i])) return 0;
            while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] == '-')) i++;
            i = SkipSpace(s, i);
            return i < s.Length && s[i] == '>' ? i + 1 : 0;
        }
        if (!char.IsAsciiLetter(s[i])) return 0;
        while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] == '-')) i++;
        while (true)
        {
            int before = i;
            i = SkipSpace(s, i);
            if (i >= s.Length) return 0;
            if (s[i] == '>') return i + 1;
            if (s[i] == '/') return i + 1 < s.Length && s[i + 1] == '>' ? i + 2 : 0;
            if (i == before) return 0;
            if (!(char.IsAsciiLetter(s[i]) || s[i] is '_' or ':')) return 0;
            while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] is '_' or '.' or ':' or '-')) i++;
            int afterName = i;
            i = SkipSpace(s, i);
            if (i >= s.Length || s[i] != '=') { i = afterName; continue; }
            i = SkipSpace(s, i + 1);
            if (i >= s.Length) return 0;
            if (s[i] is '"' or '\'')
            {
                int close = s[(i + 1)..].IndexOf(s[i]);
                if (close < 0) return 0;
                i += close + 2;
            }
            else
            {
                int start = i;
                while (i < s.Length && !(s[i] is ' ' or '\t' or '\n' or '"' or '\'' or '=' or '<' or '>' or '`')) i++;
                if (i == start) return 0;
            }
        }
    }

    /// <summary>Length of any inline HTML construct at the start of the text: tag, comment, instruction, declaration or CDATA.</summary>
    public static int InlineLength(ReadOnlySpan<char> s)
    {
        if (s.Length < 3 || s[0] != '<') return 0;
        if (s[1] == '!')
        {
            if (s.StartsWith("<!-->")) return 5;
            if (s.StartsWith("<!--->")) return 6;
            if (s.StartsWith("<!--"))
            {
                int close = s[4..].IndexOf("-->");
                return close < 0 ? 0 : close + 7;
            }
            if (s.StartsWith("<![CDATA["))
            {
                int close = s.IndexOf("]]>");
                return close < 0 ? 0 : close + 3;
            }
            if (char.IsAsciiLetter(s[2]))
            {
                int close = s.IndexOf('>');
                return close < 0 ? 0 : close + 1;
            }
            return 0;
        }
        if (s[1] == '?')
        {
            int close = s[2..].IndexOf("?>");
            return close < 0 ? 0 : close + 4;
        }
        return TagLength(s);
    }

    private static int SkipSpace(ReadOnlySpan<char> s, int i)
    {
        while (i < s.Length && s[i] is ' ' or '\t' or '\n' or '\r') i++;
        return i;
    }
}

internal static class LinkSyntax
{
    public const int MaxLabel = 999;

    public static bool IsEscapable(char c) => char.IsAscii(c) && (char.IsPunctuation(c) || char.IsSymbol(c));

    /// <summary>Case-folds and collapses whitespace so labels compare as CommonMark requires.</summary>
    public static string NormalizeLabel(ReadOnlySpan<char> label)
    {
        label = label.Trim(" \t\r\n");
        var builder = new StringBuilder(label.Length);
        bool space = false;
        foreach (char c in label)
        {
            if (c is ' ' or '\t' or '\r' or '\n') { space = true; continue; }
            if (space) builder.Append(' ');
            space = false;
            builder.Append(c);
        }
        // Lower-then-upper approximates full case folding; ß and ẞ both have to become SS.
        return builder.Replace("ẞ", "ß").ToString().ToLowerInvariant().ToUpperInvariant().Replace("ß", "SS");
    }

    /// <summary>Parses "[label]" at <paramref name="start"/>. Returns the index after "]", or -1.</summary>
    public static int ScanLabel(ReadOnlySpan<char> s, int start)
    {
        if (start >= s.Length || s[start] != '[') return -1;
        for (int i = start + 1; i < s.Length && i - start <= MaxLabel + 1; i++)
        {
            switch (s[i])
            {
                case '\\': i++; break;
                case '[': return -1;
                case ']': return i + 1;
            }
        }
        return -1;
    }

    /// <summary>Parses a link destination. Returns the index after it, or -1.</summary>
    public static int ScanDestination(ReadOnlySpan<char> s, int i, out int start, out int end)
    {
        start = end = i;
        if (i < s.Length && s[i] == '<')
        {
            start = i + 1;
            for (int j = start; j < s.Length; j++)
            {
                switch (s[j])
                {
                    case '\\': j++; break;
                    case '\n' or '<': return -1;
                    case '>': end = j; return j + 1;
                }
            }
            return -1;
        }
        int depth = 0, at = i;
        for (; at < s.Length; at++)
        {
            char c = s[at];
            if (c == '\\' && at + 1 < s.Length && IsEscapable(s[at + 1])) { at++; continue; }
            if (c == '(') { if (++depth > 32) return -1; }
            else if (c == ')') { if (depth-- == 0) break; }
            else if (c <= ' ' || c == 127) break;
        }
        if (depth > 0 && at >= s.Length) return -1;
        end = at;
        return at;
    }

    /// <summary>Parses a quoted link title. Returns the index after it, or -1.</summary>
    public static int ScanTitle(ReadOnlySpan<char> s, int i)
    {
        if (i >= s.Length) return -1;
        char open = s[i];
        if (open is not ('"' or '\'' or '(')) return -1;
        char close = open == '(' ? ')' : open;
        for (int j = i + 1; j < s.Length; j++)
        {
            if (s[j] == '\\') { j++; continue; }
            if (s[j] == close) return j + 1;
            if (open == '(' && s[j] == '(') return -1;
        }
        return -1;
    }

    public static int SkipSpaceAndNewline(ReadOnlySpan<char> s, int i)
    {
        bool newline = false;
        while (i < s.Length)
        {
            if (s[i] is ' ' or '\t' or '\r') i++;
            else if (s[i] == '\n' && !newline) { newline = true; i++; }
            else break;
        }
        return i;
    }

    /// <summary>Returns the characters consumed including the line terminator, or 0.</summary>
    public static int ParseDefinition(string text, int start, out LinkDefinition? definition)
    {
        definition = null;
        ReadOnlySpan<char> s = text;
        int labelEnd = ScanLabel(s, start);
        if (labelEnd < 0 || labelEnd >= s.Length || s[labelEnd] != ':') return 0;
        var label = s[(start + 1)..(labelEnd - 1)];
        if (label.IsWhiteSpace()) return 0;
        int i = SkipSpaceAndNewline(s, labelEnd + 1);
        int afterDestination = ScanDestination(s, i, out int from, out int to);
        if (afterDestination < 0 || (afterDestination == i)) return 0;

        int titleStart = SkipSpaceAndNewline(s, afterDestination);
        string? title = null;
        int end = -1;
        if (titleStart > afterDestination)
        {
            int titleEnd = ScanTitle(s, titleStart);
            if (titleEnd > 0 && RestIsBlank(s, titleEnd, out int lineEnd))
            {
                title = InlineText.Unescape(text.Substring(titleStart + 1, titleEnd - titleStart - 2));
                end = lineEnd;
            }
        }
        if (end < 0 && !RestIsBlank(s, afterDestination, out end)) return 0;
        definition = new LinkDefinition(label.ToString(), InlineText.Unescape(text[from..to]), title);
        return end - start;
    }

    private static bool RestIsBlank(ReadOnlySpan<char> s, int i, out int lineEnd)
    {
        while (i < s.Length && s[i] is ' ' or '\t' or '\r') i++;
        lineEnd = i < s.Length ? i + 1 : i;
        return i >= s.Length || s[i] == '\n';
    }
}
