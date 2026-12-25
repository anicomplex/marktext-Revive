using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MarkText.Revive.Core.Highlighting;
using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Mathematics;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Export;

/// <summary>What an HTML file needs to know besides the text.</summary>
public sealed record HtmlExportOptions
{
    public required ExportSettings Settings { get; init; }
    public required MarkdownOptions Syntax { get; init; }
    public string Title { get; init; } = "";
    public string? DocumentFolder { get; init; }
    public string? OutputFolder { get; init; }

    /// <summary>Style sheet of a theme of the user, which replaces the built-in ones.</summary>
    public string? ThemeCss { get; init; }
    public string CodeFont { get; init; } = "";
    public bool SoftBreakAsSpace { get; init; }
    public string Direction { get; init; } = "ltr";

    /// <summary>Draws a diagram as SVG, or returns null when the language is none.</summary>
    public Func<string, string, string?>? Diagram { get; init; }
}

/// <summary>Writes a document as one HTML file that needs nothing but a browser: no scripts and nothing from the network.</summary>
public static partial class HtmlExport
{
    [GeneratedRegex(@"<p>\s*\[TOC\]\s*</p>", RegexOptions.IgnoreCase)] private static partial Regex TocLine();
    [GeneratedRegex(@"@font-face\s*\{[^}]*\}\s*")] private static partial Regex FontFace();

    private static string Css(string name)
    {
        using var reader = new StreamReader(InlineText.Resource(name));
        return FontFace().Replace(reader.ReadToEnd(), "");
    }

    public static string Build(Rope text, IReadOnlyList<TopBlock> blocks, HtmlExportOptions options)
    {
        var settings = options.Settings;
        int equation = 1;
        EquationLabels? labels = null;
        string body = HtmlRenderer.Render(text, blocks, options.Syntax, new HtmlRenderOptions
        {
            HeadingIds = true, Sanitize = true, ShowFrontMatter = settings.ShowFrontMatter, SoftBreakAsSpace = options.SoftBreakAsSpace, BreaksInItems = true,
            Math = (source, isDisplay) => ToMathML(source, isDisplay, ref equation, () => labels ??= new EquationLabels(text, blocks, options.Syntax)), CodeBlock = (language, code) => Code(language, code, options.Diagram),
            ImageSource = url => Resolve(url, options), LinkTarget = url => Resolve(url, options),
        });
        var toc = TocLine().Match(body);
        if (toc.Success) body = string.Concat(body.AsSpan(0, toc.Index), TableOfContents(MarkdownDocument.Outline(text, blocks, options.Syntax), settings), body.AsSpan(toc.Index + toc.Length));

        var css = new StringBuilder();
        css.Append(Css("export-github.css")).Append(Css("export.prism.css")).Append(Css("export.base.css"));
        if (options.Syntax.GitHubAlerts) css.Append(Css("export.alerts.css"));
        css.Append("html{background:#fff}.markdown-body math[display=block]{margin:16px 0}.markdown-body svg{max-width:100%;height:auto}.markdown-body li:not(:has(> p)){white-space:normal}\n");
        if (options.CodeFont.Length > 0) css.Append(CultureInfo.InvariantCulture, $".markdown-body{{--mu-code-font-family:{CssString(options.CodeFont)};}}\n");
        if (settings.AutoNumberingHeadings) css.Append(Numbering);
        css.Append(options.ThemeCss ?? (settings.Theme is "academic" or "liber" ? Css($"export.{settings.Theme}.theme.css") : ""));
        if (settings.FontSettingsOverwrite)
        {
            css.Append(".markdown-body{");
            if (settings.FontFamily is not ("Default" or "")) css.Append($"font-family:{CssString(settings.FontFamily)},\"Open Sans\",\"Segoe UI\",\"Microsoft YaHei\",sans-serif,\"Segoe UI Emoji\";");
            css.Append(CultureInfo.InvariantCulture, $"font-size:{settings.FontSize}px;line-height:{settings.LineHeight};}}\n");
        }
        string title = settings.HtmlTitle.Length > 0 ? settings.HtmlTitle : options.Title, direction = options.Direction is "rtl" or "auto" ? $" dir=\"{options.Direction}\"" : "";
        return $"""
            <!DOCTYPE html>
            <html{direction}>
            <head>
            <meta charset="UTF-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{HtmlRenderer.Escape(title)}</title>
            <style>
            {css.Replace("</", "<\\/")}
            </style>
            </head>
            <body>
            <article class="markdown-body">
            {body}
            </article>
            </body>
            </html>

            """;
    }

    private static string CssString(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private const string Numbering = """
        body{counter-reset:h2}h2{counter-reset:h3}h3{counter-reset:h4}h4{counter-reset:h5}h5{counter-reset:h6}
        h2:before{counter-increment:h2;content:counter(h2) ". "}
        h3:before{counter-increment:h3;content:counter(h2) "." counter(h3) ". "}
        h4:before{counter-increment:h4;content:counter(h2) "." counter(h3) "." counter(h4) ". "}
        h5:before{counter-increment:h5;content:counter(h2) "." counter(h3) "." counter(h4) "." counter(h5) ". "}
        h6:before{counter-increment:h6;content:counter(h2) "." counter(h3) "." counter(h4) "." counter(h5) "." counter(h6) ". "}

        """;

    private static string? ToMathML(string source, bool isDisplay, ref int equation, Func<EquationLabels> labels)
    {
        var formula = Formula.Parse(source, isDisplay);
        if (formula.Error is not null) return null;
        if (EquationLabels.ReferencesIn(source).Length > 0) formula.Resolve(labels());
        string result = formula.ToMathML(equation);
        equation += formula.NumberCount;
        if (!isDisplay && formula.OnlyReference is { } label && labels().Has(label)) result = $"<a href=\"#{HtmlRenderer.Escape(Uri.EscapeDataString(Formula.IdOf(label)))}\">{result}</a>";
        return result;
    }

    private static string? Code(string language, string code, Func<string, string, string?>? diagram)
    {
        if (diagram?.Invoke(language, code) is { } svg) return $"<div class=\"{HtmlRenderer.Escape(language)}\">{svg}</div>";
        if (Highlighter.For(language) is not { } highlighter) return null;
        return $"<pre class=\"mu-code-block\"><code class=\"language-{HtmlRenderer.Escape(language)}\">{Highlight(highlighter, code)}</code></pre>";
    }

    public static string Highlight(Highlighter highlighter, string code)
    {
        var html = new StringBuilder();
        var tokens = new List<Token>();
        var state = LineState.Start;
        foreach (var range in code.AsSpan().Split('\n'))
        {
            string line = code[range];
            tokens.Clear();
            state = highlighter.Tokenize(line, state, tokens);
            int at = 0;
            foreach (var token in tokens)
            {
                html.Append(HtmlRenderer.Escape(line[at..token.Start])).Append("<span class=\"token ").Append(token.Class).Append("\">").Append(HtmlRenderer.Escape(line.Substring(token.Start, token.Length))).Append("</span>");
                at = token.End;
            }
            html.Append(HtmlRenderer.Escape(line[at..]));
            if (range.End.GetOffset(code.Length) < code.Length) html.Append('\n');
        }
        return html.ToString();
    }

    /// <summary>
    /// An address that still works from the folder of the output. Next to the document nothing changes. Elsewhere local
    /// files get their full address.
    /// </summary>
    private static string Resolve(string url, HtmlExportOptions options)
    {
        string encoded = HtmlRenderer.EncodeUrl(url);
        if (url.Length == 0 || url[0] == '#' || options.DocumentFolder is not { } folder || string.Equals(folder, options.OutputFolder, StringComparison.OrdinalIgnoreCase)) return encoded;
        if (url.StartsWith("//", StringComparison.Ordinal) || Uri.TryCreate(url, UriKind.Absolute, out var uri) && !uri.IsFile) return encoded;
        int cut = url.AsSpan().IndexOfAny('#', '?');
        string path = Uri.UnescapeDataString(cut < 0 ? url : url[..cut]), rest = cut < 0 ? "" : url[cut..];
        try { return new Uri(Path.GetFullPath(Path.Combine(folder, path))).AbsoluteUri + rest; }
        catch (Exception e) when (e is ArgumentException or UriFormatException or NotSupportedException) { return encoded; }
    }

    private static string TableOfContents(List<Heading> headings, ExportSettings settings)
    {
        var shown = headings.FindAll(h => settings.TocIncludeTopHeading || h.Level > 1);
        if (shown.Count == 0) return "";
        var html = new StringBuilder($"<div class=\"toc-container\"><p class=\"toc-title\">{HtmlRenderer.Escape(settings.TocTitle.Length > 0 ? settings.TocTitle : "Table of Contents")}</p><ul class=\"toc-list\">");
        var levels = new Stack<int>();
        foreach (var heading in shown)
        {
            if (levels.Count > 0 && heading.Level > levels.Peek()) html.Append("<ul>");
            else
            {
                while (levels.Count > 0 && heading.Level <= levels.Peek())
                {
                    html.Append("</li>");
                    levels.Pop();
                    if (levels.Count > 0 && heading.Level <= levels.Peek()) html.Append("</ul>");
                    else if (levels.Count > 0)
                    {
                        // The list that is already open one level up goes on.
                        break;
                    }
                }
            }
            html.Append($"<li><span><a class=\"toc-h{heading.Level}\" href=\"#{HtmlRenderer.Escape(heading.Slug)}\">{HtmlRenderer.Escape(heading.Text)}</a><span class=\"dots\"></span></span>");
            levels.Push(heading.Level);
        }
        while (levels.Count > 0)
        {
            html.Append("</li>");
            levels.Pop();
            if (levels.Count > 0) html.Append("</ul>");
        }
        return html.Append("</ul></div>").ToString();
    }
}
