using System.Text;

namespace MarkText.Revive.Core.Markdown;

public readonly record struct HtmlTag(string Name, bool IsClosing, bool IsSelfClosing, IReadOnlyList<KeyValuePair<string, string>> Attributes)
{
    public string? this[string name]
    {
        get
        {
            foreach (var pair in Attributes) if (pair.Key == name) return pair.Value;
            return null;
        }
    }

    /// <summary>Parses one complete tag. Attribute names come back in lower case and values decoded.</summary>
    public static HtmlTag? Parse(ReadOnlySpan<char> tag)
    {
        if (HtmlSyntax.TagLength(tag) != tag.Length) return null;
        bool closing = tag[1] == '/';
        int i = closing ? 2 : 1, start = i;
        while (i < tag.Length && (char.IsAsciiLetterOrDigit(tag[i]) || tag[i] == '-')) i++;
        string name = tag[start..i].ToString().ToLowerInvariant();
        var attributes = new List<KeyValuePair<string, string>>();
        while (i < tag.Length && !closing)
        {
            while (i < tag.Length && char.IsWhiteSpace(tag[i])) i++;
            if (i >= tag.Length || tag[i] is '>' or '/') break;
            start = i;
            while (i < tag.Length && !char.IsWhiteSpace(tag[i]) && tag[i] is not ('=' or '>' or '/')) i++;
            string key = tag[start..i].ToString().ToLowerInvariant();
            int after = i;
            while (after < tag.Length && char.IsWhiteSpace(tag[after])) after++;
            string value = string.Empty;
            if (after < tag.Length && tag[after] == '=')
            {
                i = after + 1;
                while (char.IsWhiteSpace(tag[i])) i++;
                if (tag[i] is '"' or '\'')
                {
                    int length = tag[(i + 1)..].IndexOf(tag[i]);
                    value = tag.Slice(i + 1, length).ToString();
                    i += length + 2;
                }
                else
                {
                    start = i;
                    while (i < tag.Length && !char.IsWhiteSpace(tag[i]) && tag[i] != '>') i++;
                    value = tag[start..i].ToString();
                }
                if (value.Contains('&')) value = System.Net.WebUtility.HtmlDecode(value);
            }
            attributes.Add(new(key, value));
        }
        return new HtmlTag(name, closing, tag.Length > 1 && tag[^2] == '/', attributes);
    }
}

/// <summary>Allow-list sanitizer for raw HTML from documents. Unknown tags lose their tag but keep their text.</summary>
public static class HtmlSanitizer
{
    private static readonly HashSet<string> s_tags =
    [
        "a", "abbr", "address", "article", "aside", "audio", "b", "bdi", "bdo", "big", "blockquote", "br", "caption", "center", "cite",
        "code", "col", "colgroup", "dd", "del", "details", "dfn", "div", "dl", "dt", "em", "figcaption", "figure", "font", "footer",
        "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "i", "img", "ins", "kbd", "li", "main", "mark", "nav", "ol", "p",
        "picture", "pre", "q", "rp", "rt", "ruby", "s", "samp", "section", "small", "source", "span", "strike", "strong", "sub",
        "summary", "sup", "table", "tbody", "td", "tfoot", "th", "thead", "time", "tr", "tt", "u", "ul", "var", "video", "wbr",
    ];

    private static readonly HashSet<string> s_dropContent = ["script", "style", "iframe", "object", "embed", "noscript", "template", "textarea", "title", "svg", "math"];

    private static readonly HashSet<string> s_attributes =
    [
        "align", "alt", "border", "cellpadding", "cellspacing", "cite", "class", "color", "cols", "colspan", "controls", "datetime",
        "dir", "face", "height", "href", "id", "lang", "loop", "muted", "name", "open", "poster", "rel", "reversed", "rowspan",
        "rows", "scope", "size", "span", "src", "srcset", "start", "summary", "target", "title", "type", "valign", "value", "width", "style",
    ];

    public static bool IsSafeUrl(string url)
    {
        // Browsers ignore control characters and blanks inside a scheme, so "java\nscript:" must not slip through.
        var compact = new StringBuilder(url.Length);
        foreach (char c in url) if (c > ' ' && c != 127) compact.Append(char.ToLowerInvariant(c));
        string value = compact.ToString();
        int colon = value.IndexOf(':');
        if (colon < 0 || value.AsSpan(0, colon).IndexOfAny('/', '?', '#') >= 0) return true;
        string scheme = value[..colon];
        if (scheme is "http" or "https" or "mailto" or "file" or "ftp" or "tel") return true;
        if (scheme.Length == 1) return true;
        return scheme == "data" && value.StartsWith("data:image/", StringComparison.Ordinal) && !value.StartsWith("data:image/svg", StringComparison.Ordinal);
    }

    public static string Sanitize(string html)
    {
        var result = new StringBuilder(html.Length);
        int i = 0;
        while (i < html.Length)
        {
            int open = html.IndexOf('<', i);
            if (open < 0)
            {
                result.Append(html, i, html.Length - i);
                break;
            }
            result.Append(html, i, open - i);
            int length = HtmlSyntax.InlineLength(html.AsSpan(open));
            if (length == 0)
            {
                result.Append("&lt;");
                i = open + 1;
                continue;
            }
            i = open + length;
            if (HtmlTag.Parse(html.AsSpan(open, length)) is not { } tag) continue;
            if (s_dropContent.Contains(tag.Name))
            {
                if (!tag.IsClosing && !tag.IsSelfClosing)
                {
                    int close = html.IndexOf("</" + tag.Name, i, StringComparison.OrdinalIgnoreCase);
                    int end = close < 0 ? -1 : html.IndexOf('>', close);
                    i = end < 0 ? html.Length : end + 1;
                }
                continue;
            }
            if (!s_tags.Contains(tag.Name)) continue;
            if (tag.IsClosing)
            {
                result.Append("</").Append(tag.Name).Append('>');
                continue;
            }
            result.Append('<').Append(tag.Name);
            foreach (var (key, value) in tag.Attributes)
            {
                if (!s_attributes.Contains(key)) continue;
                if (key is "href" or "src" or "poster" or "cite" && !IsSafeUrl(value)) continue;
                if (key == "srcset" && value.Contains(':') && !value.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                if (key == "style" && (value.Contains("url(", StringComparison.OrdinalIgnoreCase) || value.Contains("expression", StringComparison.OrdinalIgnoreCase)
                    || value.Contains('\\') || value.Contains("position", StringComparison.OrdinalIgnoreCase))) continue;
                result.Append(' ').Append(key).Append("=\"").Append(HtmlRenderer.Escape(value)).Append('"');
            }
            result.Append(tag.IsSelfClosing ? " />" : ">");
        }
        return result.ToString();
    }
}
