using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MarkText.Revive.Core.Html;

/// <summary>The "HTML Format" of the Windows clipboard, and what to make of it when it is pasted.</summary>
public static partial class ClipboardHtml
{
    private const string SourceMarker = "data-marktext-markdown";

    /// <summary>Wraps HTML in the header with byte offsets that Windows programs expect.</summary>
    /// <param name="hasMarkdown">The plain text next to it is its Markdown source, which is then preferred when pasting.</param>
    public static string Wrap(string html, bool hasMarkdown)
    {
        const string Start = "<html>\r\n<head><meta charset=\"utf-8\"></head>\r\n<body>\r\n<!--StartFragment-->", End = "<!--EndFragment-->\r\n</body>\r\n</html>";
        if (hasMarkdown) html = $"<div {SourceMarker}=\"1\">{html}</div>";
        const int HeaderLength = 105;
        int fragment = HeaderLength + Start.Length, fragmentEnd = fragment + Encoding.UTF8.GetByteCount(html);
        string header = string.Create(CultureInfo.InvariantCulture, $"Version:0.9\r\nStartHTML:{HeaderLength:D10}\r\nEndHTML:{fragmentEnd + End.Length:D10}\r\nStartFragment:{fragment:D10}\r\nEndFragment:{fragmentEnd:D10}\r\n");
        return header + Start + html + End;
    }

    /// <summary>The copied part, without the header and the context around it.</summary>
    public static string Unwrap(string data)
    {
        int start = data.IndexOf("<!--StartFragment-->", StringComparison.OrdinalIgnoreCase);
        int end = data.LastIndexOf("<!--EndFragment-->", StringComparison.OrdinalIgnoreCase);
        if (start >= 0 && end > start) return data[(start + 20)..end];
        int html = data.IndexOf('<', StringComparison.Ordinal);
        return html < 0 ? string.Empty : data[html..];
    }

    public static bool HasMarkdownSource(string html) => html.Contains(SourceMarker, StringComparison.Ordinal);

    [GeneratedRegex(@"^https?://\S+$", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    public static bool IsUrl(string text) => text.Length < 4000 && Url().IsMatch(text) && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Host.Length > 0;

    [GeneratedRegex(@"^\s*<table\b[\s\S]*</table>\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Table();

    /// <summary>Text that is one HTML table and nothing else, as some programs offer it.</summary>
    public static bool IsTable(string text) => text.Length < 2_000_000 && Table().IsMatch(text) && HtmlNode.Parse(text).Children.Count(static c => !c.IsText || c.Text.Trim().Length > 0) == 1;

    /// <summary>
    /// Source code from an editor arrives as colored spans in one styled block. The plain text says the same without
    /// losing the indentation.
    /// </summary>
    public static bool IsSourceCode(string html)
    {
        // The style is on the outermost element, so the start of a large fragment is enough.
        var node = HtmlNode.Parse(html.Length > 4000 ? html[..4000] : html);
        while (true)
        {
            if (node is { Name: "div" } && node.Style("white-space") is "pre" or "pre-wrap") return true;
            var children = node.Children.Where(static c => c.Name != "meta" && (!c.IsText || c.Text.Trim().Length > 0)).ToList();
            if (children is not [{ Name: "div" or "body" or "html" } only]) return false;
            node = only;
        }
    }
}
