using System.Net;
using System.Text;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Html;

/// <summary>
/// A small tolerant HTML tree, for showing HTML blocks and for pasting from other programs. It knows which tags close
/// each other, but it is not a browser: scripts, styles and embedded objects are dropped while reading.
/// </summary>
public sealed class HtmlNode
{
    private const int DeepestNesting = 200, MostNodes = 500_000;

    private static readonly HashSet<string> s_void = ["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"];
    private static readonly HashSet<string> s_dropped = ["script", "style", "noscript", "template", "iframe", "object", "title", "head", "svg", "math", "textarea", "select"];
    private static readonly HashSet<string> s_blocks =
    [
        "address", "article", "aside", "blockquote", "body", "center", "dd", "details", "dialog", "div", "dl", "dt", "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6",
        "header", "hr", "html", "li", "main", "nav", "ol", "p", "pre", "section", "summary", "table", "tbody", "td", "tfoot", "th", "thead", "tr", "ul", "caption",
    ];

    private HtmlNode(string name, HtmlNode? parent) => (Name, Parent) = (name, parent);

    /// <summary>Tag name in lower case, or empty for text.</summary>
    public string Name { get; }
    public string Text { get; private set; } = string.Empty;
    public HtmlNode? Parent { get; }
    public List<HtmlNode> Children { get; } = [];
    public HtmlTag Tag { get; private set; }

    public bool IsText => Name.Length == 0;
    public bool IsBlock => s_blocks.Contains(Name);
    public string? this[string attribute] => Tag.Attributes is null ? null : Tag[attribute];

    /// <summary>One declaration of the style attribute, in lower case.</summary>
    public string? Style(string property)
    {
        if (this["style"] is not { } style) return null;
        foreach (string part in style.Split(';'))
        {
            int colon = part.IndexOf(':');
            if (colon > 0 && part.AsSpan(0, colon).Trim().Equals(property, StringComparison.OrdinalIgnoreCase)) return part[(colon + 1)..].Trim().ToLowerInvariant();
        }
        return null;
    }

    public bool HasClass(string name) => this["class"] is { } classes && classes.Split(' ').Contains(name);

    public IEnumerable<HtmlNode> Descendants()
    {
        foreach (var child in Children)
        {
            yield return child;
            foreach (var inner in child.Descendants()) yield return inner;
        }
    }

    public string InnerText => IsText ? Text : string.Concat(Children.Select(static c => c.Name == "br" ? "\n" : c.InnerText));

    public HtmlNode? Ancestor(params ReadOnlySpan<string> names)
    {
        for (var node = Parent; node is not null; node = node.Parent) if (names.Contains(node.Name)) return node;
        return null;
    }

    public static HtmlNode Parse(string html)
    {
        var root = new HtmlNode("#root", null);
        var at = root;
        int depth = 0, count = 0;
        for (int i = 0; i < html.Length && count < MostNodes;)
        {
            int open = html.IndexOf('<', i);
            if (open < 0) open = html.Length;
            if (open > i)
            {
                AddText(WebUtility.HtmlDecode(html[i..open]));
                i = open;
                continue;
            }
            int length = HtmlSyntax.InlineLength(html.AsSpan(i));
            if (length == 0)
            {
                if (html.AsSpan(i).StartsWith("<!"))
                {
                    int close = html.IndexOf('>', i);
                    i = close < 0 ? html.Length : close + 1;
                    continue;
                }
                AddText("<");
                i++;
                continue;
            }
            var parsed = HtmlTag.Parse(html.AsSpan(i, length));
            i += length;
            if (parsed is not { } tag) continue;
            if (tag.IsClosing)
            {
                for (var node = at; node.Parent is not null; node = node.Parent)
                {
                    if (node.Name == tag.Name)
                    {
                        while (at != node)
                        {
                            at = at.Parent!;
                            depth--;
                        }
                        at = node.Parent;
                        depth--;
                        break;
                    }
                    // A stray closing tag must not end the cell or list around it.
                    if (node.Name is "td" or "th" or "table" && tag.Name is not ("table" or "tr" or "tbody" or "thead" or "tfoot")) break;
                }
                continue;
            }
            if (s_dropped.Contains(tag.Name))
            {
                if (tag.IsSelfClosing) continue;
                int close = html.IndexOf("</" + tag.Name, i, StringComparison.OrdinalIgnoreCase);
                int end = close < 0 ? -1 : html.IndexOf('>', close);
                i = end < 0 ? html.Length : end + 1;
                continue;
            }
            CloseImplied(tag.Name);
            var element = new HtmlNode(tag.Name, at) { Tag = tag };
            at.Children.Add(element);
            count++;
            // Browsers ignore the slash of "<div/>", but not everybody who writes HTML knows that.
            if (s_void.Contains(tag.Name) || tag.IsSelfClosing) continue;
            if (depth < DeepestNesting)
            {
                at = element;
                depth++;
            }
        }
        return root;

        void AddText(string text)
        {
            if (at.Children.Count > 0 && at.Children[^1].IsText)
            {
                at.Children[^1].Text += text;
                return;
            }
            at.Children.Add(new HtmlNode(string.Empty, at) { Text = text });
            count++;
        }

        void CloseImplied(string name)
        {
            while (at.Parent is not null)
            {
                bool closes = at.Name switch
                {
                    "p" => s_blocks.Contains(name),
                    "li" => name == "li",
                    "dt" or "dd" => name is "dt" or "dd",
                    "td" or "th" => name is "td" or "th" or "tr" or "tbody" or "tfoot",
                    "tr" => name is "tr" or "tbody" or "tfoot" or "thead",
                    "thead" or "tbody" or "tfoot" => name is "tbody" or "tfoot" or "thead",
                    "option" => name == "option",
                    _ => false,
                };
                if (!closes) return;
                at = at.Parent;
                depth--;
            }
        }
    }
}
