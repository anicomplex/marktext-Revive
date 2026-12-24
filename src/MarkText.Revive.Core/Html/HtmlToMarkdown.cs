using System.Text;
using System.Text.RegularExpressions;

namespace MarkText.Revive.Core.Html;

/// <summary>Converts HTML from the clipboard to Markdown, with the same results as the converter of the original.</summary>
public sealed partial class HtmlToMarkdown
{
    private readonly string _bullet;

    private HtmlToMarkdown(string bullet) => _bullet = bullet;

    public static string Convert(string html, string bullet = "-")
    {
        // Office programs and browsers mark the part that was copied.
        int start = html.IndexOf("<!--StartFragment-->", StringComparison.OrdinalIgnoreCase), end = html.IndexOf("<!--EndFragment-->", StringComparison.OrdinalIgnoreCase);
        var root = HtmlNode.Parse(start >= 0 && end > start ? WithOpenTables(html, start + 20, end) : html);
        string text = new HtmlToMarkdown(bullet).Blocks(root);
        return ManyBreaks().Replace(text, "\n\n").Trim('\n', ' ');
    }

    /// <summary>A fragment out of a table starts with rows, whose table is outside of the marks.</summary>
    private static string WithOpenTables(string html, int start, int end)
    {
        string fragment = html[start..end];
        return FirstTag().Match(fragment) is { Success: true } first && first.Groups[1].Value.ToLowerInvariant() is "tr" or "td" or "th" or "tbody" or "thead" or "col" ? $"<table>{fragment}</table>" : fragment;
    }

    [GeneratedRegex(@"\n{3,}")] private static partial Regex ManyBreaks();
    [GeneratedRegex(@"^\s*<([a-zA-Z]+)")] private static partial Regex FirstTag();
    [GeneratedRegex(@"[ \t\r\n\f]+")] private static partial Regex Blanks();
    [GeneratedRegex(@"(?:language|lang|highlight-source|brush:)[-\s]?([\w+#-]+)")] private static partial Regex LanguageClass();

    // ---- Blocks ------------------------------------------------------------------------------------------------

    private string Blocks(HtmlNode parent)
    {
        var result = new StringBuilder();
        var line = new StringBuilder();
        foreach (var child in parent.Children)
        {
            if (child.IsBlock || child.Name is not "" && child.Children.Exists(static c => c.IsBlock || c.Children.Exists(static d => d.IsBlock)))
            {
                Flush();
                string block = Block(child);
                if (block.Length > 0) result.Append("\n\n").Append(block).Append("\n\n");
            }
            else line.Append(Inline(child));
        }
        Flush();
        return result.ToString();

        void Flush()
        {
            string text = TrimLines(line.ToString());
            line.Clear();
            if (text.Length > 0) result.Append("\n\n").Append(text).Append("\n\n");
        }
    }

    private static string TrimLines(string text)
    {
        string trimmed = text.Trim(' ', '\n');
        // Two blanks at the end of a line are a line break.
        return trimmed.Replace("\n ", "\n", StringComparison.Ordinal);
    }

    private string Inner(HtmlNode node) => ManyBreaks().Replace(Blocks(node), "\n\n").Trim('\n');

    private string Block(HtmlNode node)
    {
        switch (node.Name)
        {
            case ['h', >= '1' and <= '6']:
                string heading = InlineOf(node).Replace("  \n", " ", StringComparison.Ordinal).Replace('\n', ' ').Trim();
                return heading.Length == 0 ? "" : new string('#', node.Name[1] - '0') + " " + heading;
            case "hr": return "---";
            case "pre": return Code(node);
            case "blockquote":
                string quote = Inner(node);
                return quote.Length == 0 ? "" : "> " + quote.Replace("\n", "\n> ", StringComparison.Ordinal).Replace("> \n", ">\n", StringComparison.Ordinal);
            case "ul" or "ol": return List(node);
            case "li": return Item(node, _bullet + " ");
            case "table": return Table(node);
            case "dt":
                string term = TrimLines(InlineOf(node));
                return term.Length == 0 ? "" : $"**{term}**";
            default: return Inner(node);
        }
    }

    private static string Code(HtmlNode node)
    {
        var code = node.Children.Find(static c => c.Name == "code") ?? node;
        if (node.HasClass("multiple-math")) return "$$\n" + node.InnerText.Trim('\n') + "\n$$";
        string text = code.InnerText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\u00A0', ' ').TrimEnd('\n');
        string language = "";
        foreach (var source in (HtmlNode?[])[code, node, node.Parent])
            if (source?["class"] is { } classes && LanguageClass().Match(classes) is { Success: true } match)
            {
                language = match.Groups[1].Value;
                break;
            }
        string fence = "```";
        while (text.Contains(fence, StringComparison.Ordinal)) fence += "`";
        return $"{fence}{language}\n{text}\n{fence}";
    }

    private string List(HtmlNode node)
    {
        int number = node.Name == "ol" && int.TryParse(node["start"], out int start) ? start : 1;
        var items = new List<string>();
        bool isLoose = false;
        foreach (var child in node.Children)
        {
            if (child.IsText) continue;
            // Some programs put nested lists between the items instead of into them.
            if (child.Name is "ul" or "ol")
            {
                string nested = "    " + List(child).Replace("\n", "\n    ", StringComparison.Ordinal);
                if (items.Count > 0) items[^1] += "\n" + nested;
                else items.Add(nested.TrimStart());
                continue;
            }
            isLoose |= child.Children.Count(static c => c.Name == "p") > 1;
            items.Add(Item(child, node.Name == "ol" ? $"{number++}. " : _bullet + " "));
        }
        return string.Join(isLoose ? "\n\n" : "\n", items);
    }

    private string Item(HtmlNode node, string prefix)
    {
        string content = Inner(node);
        if (node.Descendants().FirstOrDefault(static d => d.Name == "input") is { } box && box["type"] == "checkbox" && box.Ancestor("li") == node)
            content = (box["checked"] is not null ? "[x] " : "[ ] ") + content.TrimStart();
        // A nested list follows its text directly, other blocks keep their distance.
        content = NestedList().Replace(content, "\n");
        return prefix + content.Replace("\n", "\n" + new string(' ', prefix.Length), StringComparison.Ordinal).Replace("\n" + new string(' ', prefix.Length) + "\n", "\n\n", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"(?<=^[^\n]*)\n\n(?=(?:[-*+]|\d+[.)]) )")] private static partial Regex NestedList();

    private string Table(HtmlNode node)
    {
        var rows = new List<List<string>>();
        var alignments = new List<string>();
        foreach (var row in node.Descendants().Where(d => d.Name == "tr" && d.Ancestor("table") == node))
        {
            var cells = new List<string>();
            foreach (var cell in row.Children.Where(static c => c.Name is "td" or "th"))
            {
                string text = string.Join("<br>", TrimLines(ManyBreaks().Replace(cell.Children.Exists(static c => c.IsBlock) ? Inner(cell) : InlineOf(cell), "\n\n")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                cells.Add(text.Replace(@"\|", "|", StringComparison.Ordinal).Replace("|", @"\|", StringComparison.Ordinal));
                if (rows.Count == 0) alignments.Add((cell["align"] ?? cell.Style("text-align")) switch { "center" => ":---:", "right" => "---:", "left" => ":---", _ => "---" });
                for (int span = int.TryParse(cell["colspan"], out int n) ? Math.Min(n, 100) : 1; span > 1; span--)
                {
                    cells.Add("");
                    if (rows.Count == 0) alignments.Add("---");
                }
            }
            if (cells.Count > 0) rows.Add(cells);
        }
        if (rows.Count == 0) return Inner(node);
        // A table around the whole content is only there for the layout.
        if (rows.Count == 1 && rows[0].Count == 1 && node.Descendants().Any(static d => d.IsBlock && d.Name is not ("tbody" or "tr" or "td" or "th" or "thead" or "div" or "p"))) return Inner(node.Descendants().First(static d => d.Name is "td" or "th"));
        int columns = rows.Max(static r => r.Count);
        while (alignments.Count < columns) alignments.Add("---");
        var result = new StringBuilder();
        for (int r = 0; r < rows.Count; r++)
        {
            while (rows[r].Count < columns) rows[r].Add("");
            result.Append("| ").AppendJoin(" | ", rows[r]).Append(" |\n");
            if (r == 0) result.Append("| ").AppendJoin(" | ", alignments).Append(" |\n");
        }
        string caption = node.Children.Find(static c => c.Name == "caption") is { } title ? TrimLines(InlineOf(title)) + "\n\n" : "";
        return caption + result.ToString().TrimEnd('\n');
    }

    // ---- Inline ------------------------------------------------------------------------------------------------

    private string InlineOf(HtmlNode node)
    {
        var result = new StringBuilder();
        foreach (var child in node.Children)
        {
            string text = Inline(child);
            // Blanks at the border of two elements count once.
            if (text.StartsWith(' ') && result.Length > 0 && result[^1] is ' ' or '\n') text = text.TrimStart(' ');
            result.Append(text);
        }
        return result.ToString();
    }

    private string Inline(HtmlNode node)
    {
        if (node.IsText) return Blanks().Replace(node.Text, " ").Replace('\u00A0', ' ');
        switch (node.Name)
        {
            case "br": return "  \n";
            case "wbr" or "input": return "";
            case "img": return Image(node);
            case "code" or "tt" or "samp":
                string code = node.InnerText.Replace('\n', ' ').Replace('\u00A0', ' ');
                if (code.Length == 0) return "";
                string mark = "`";
                while (code.Contains(mark, StringComparison.Ordinal)) mark += "`";
                return code.StartsWith('`') || code.EndsWith('`') ? $"{mark} {code} {mark}" : mark + code + mark;
            case "a":
                string text = InlineOf(node), href = node["href"] ?? "";
                if (text.Trim().Length == 0 || href.Length == 0 || href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) return text;
                string trimmed = text.Trim().Replace("  \n", " ", StringComparison.Ordinal).Replace('\n', ' ');
                string target = href.IndexOfAny([' ', '(', ')']) >= 0 && !Balanced(href) ? $"<{href}>" : href.Replace(" ", "%20", StringComparison.Ordinal);
                string title = node["title"] is { Length: > 0 } t ? $" \"{t.Replace("\"", "\\\"", StringComparison.Ordinal)}\"" : "";
                return Outside(text, $"[{trimmed}]({target}{title})");
            case "u" or "mark" or "sub" or "sup" or "ruby" or "rt" or "kbd":
                string kept = InlineOf(node);
                return kept.Trim().Length == 0 ? kept : $"<{node.Name}>{kept}</{node.Name}>";
            case "del" or "s" or "strike": return Wrap(InlineOf(node), "~~");
            case "b" or "strong" or "i" or "em" or "span" or "font":
                bool isStrong = IsStrong(node), isEmphasis = IsEmphasis(node);
                string content = InlineOf(node);
                if (isEmphasis && !Inside(node, IsEmphasis)) content = Wrap(content, "*");
                if (isStrong && !Inside(node, IsStrong)) content = Wrap(content, "**");
                return content;
            default: return InlineOf(node);
        }
    }

    private static bool Balanced(string url)
    {
        int depth = 0;
        foreach (char c in url)
        {
            if (c == '(') depth++;
            else if (c == ')' && --depth < 0 || c == ' ') return false;
        }
        return depth == 0;
    }

    private static bool Inside(HtmlNode node, Func<HtmlNode, bool> has)
    {
        for (var parent = node.Parent; parent is not null; parent = parent.Parent) if (has(parent)) return true;
        return false;
    }

    private static bool IsStrong(HtmlNode node)
    {
        if (node.Style("font-weight") is not { } weight) return node.Name is "b" or "strong";
        return weight is "bold" or "bolder" || int.TryParse(weight, out int number) && number >= 600;
    }

    private static bool IsEmphasis(HtmlNode node) =>
        node.Style("font-style") is { } style ? style.StartsWith("italic", StringComparison.Ordinal) || style.StartsWith("oblique", StringComparison.Ordinal) : node.Name is "i" or "em";

    /// <summary>Markers must touch the text, so blanks at the ends move outside.</summary>
    private static string Outside(string original, string wrapped)
    {
        string before = original[..(original.Length - original.TrimStart().Length)], after = original[original.TrimEnd().Length..];
        return before + wrapped + after;
    }

    private static string Wrap(string text, string marker) => text.Trim().Length == 0 ? text : Outside(text, marker + text.Trim() + marker);

    private static string Image(HtmlNode node)
    {
        string source = node["src"] ?? "";
        if (source.Length == 0) return "";
        string alt = (node["alt"] ?? "").Replace('\n', ' ');
        string title = node["title"] is { Length: > 0 } t ? $" \"{t.Replace("\"", "\\\"", StringComparison.Ordinal)}\"" : "";
        return $"![{alt}]({(source.IndexOfAny([' ', '(', ')']) >= 0 && !Balanced(source) ? $"<{source}>" : source)}{title})";
    }
}
