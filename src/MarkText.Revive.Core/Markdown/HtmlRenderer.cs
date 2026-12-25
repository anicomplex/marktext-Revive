using System.Text;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Markdown;

public sealed record HtmlRenderOptions
{
    public bool HeadingIds { get; init; }

    /// <summary>Removes scripts, event handlers and dangerous URLs from raw HTML and links.</summary>
    public bool Sanitize { get; init; }

    /// <summary>GFM's tagfilter extension.</summary>
    public bool TagFilter { get; init; }
    public bool SoftBreakAsSpace { get; init; }

    /// <summary>Writes line breaks in tight list items as elements, for pages where paragraphs show them by style.</summary>
    public bool BreaksInItems { get; init; }
    public bool ShowFrontMatter { get; init; }

    /// <summary>Overrides for rich content. A null result falls back to the plain rendering.</summary>
    public Func<string, string, string?>? CodeBlock { get; init; }
    public Func<string, bool, string?>? Math { get; init; }
    public Func<string, string>? ImageSource { get; init; }
    public Func<string, string>? LinkTarget { get; init; }
}

/// <summary>Renders parsed blocks to HTML. Used for export, "copy as HTML" and the conformance suites.</summary>
public sealed class HtmlRenderer
{
    private static readonly string[] s_filteredTags = ["title", "textarea", "style", "xmp", "iframe", "noembed", "noframes", "script", "plaintext"];

    private readonly StringBuilder _out = new();
    private readonly Rope _text;
    private readonly MarkdownOptions _syntax;
    private readonly HtmlRenderOptions _options;
    private readonly ILinkResolver _links;
    private readonly SlugGenerator _slugs = new();
    private readonly List<string> _footnotes = [];
    private readonly Dictionary<string, (int Start, Block Block)> _footnoteBlocks = [];
    private int _start;
    private bool _breaksLines;

    private HtmlRenderer(Rope text, MarkdownOptions syntax, HtmlRenderOptions options, ILinkResolver links)
    {
        _text = text;
        _syntax = syntax;
        _options = options;
        _links = links;
    }

    public static string Render(string markdown, MarkdownOptions? syntax = null, HtmlRenderOptions? options = null)
    {
        var text = Rope.From(markdown);
        syntax ??= MarkdownOptions.Default;
        return Render(text, BlockParser.ParseAll(text, syntax), syntax, options);
    }

    public static string Render(Rope text, IReadOnlyList<TopBlock> blocks, MarkdownOptions syntax, HtmlRenderOptions? options = null)
    {
        var links = new LinkMap();
        foreach (var top in blocks)
            if (top.Definitions is { } definitions) foreach (var definition in definitions) links.Add(definition);
        var renderer = new HtmlRenderer(text, syntax, options ?? new HtmlRenderOptions(), links);
        renderer.RenderDocument(blocks);
        return renderer._out.ToString();
    }

    private void RenderDocument(IReadOnlyList<TopBlock> blocks)
    {
        if (_syntax.Footnotes)
        {
            int at = 0;
            foreach (var top in blocks)
            {
                foreach (var block in top.Children)
                    if (block.Kind == BlockKind.FootnoteDefinition) _footnoteBlocks.TryAdd(block.Label!, (at, block));
                at += top.Length;
            }
        }
        foreach (var top in blocks)
        {
            RenderChildren(top.Children, tight: false);
            _start += top.Length;
        }
        RenderFootnotes();
    }

    private void RenderFootnotes()
    {
        if (_footnotes.Count == 0) return;
        Line("<section class=\"footnotes\">");
        Line("<ol>");
        for (int i = 0; i < _footnotes.Count; i++)
        {
            var (start, block) = _footnoteBlocks[_footnotes[i]];
            _start = start;
            string id = Escape(_footnotes[i]);
            Line($"<li id=\"fn-{id}\">");
            RenderChildren(block.Children, tight: false);
            Line($"<a href=\"#fnref-{id}\" class=\"footnote-backref\">↩</a>");
            Line("</li>");
        }
        Line("</ol>");
        Line("</section>");
    }

    private void NewLine()
    {
        if (_out.Length > 0 && _out[^1] != '\n') _out.Append('\n');
    }

    private void Line(string html)
    {
        NewLine();
        _out.Append(html).Append('\n');
    }

    private string Compose(Block block) =>
        BlockText.Compose(_text, _start, block.HasCaretLine ? block.Lines.GetRange(0, block.Lines.Count - 1) : block.Lines);

    private void RenderChildren(IReadOnlyList<Block> blocks, bool tight)
    {
        foreach (var block in blocks) RenderBlock(block, tight);
    }

    private void RenderBlock(Block block, bool tight)
    {
        switch (block.Kind)
        {
            case BlockKind.Paragraph:
            {
                string source = Compose(block).TrimEnd(' ', '\t');
                if (tight)
                {
                    _breaksLines = _options.BreaksInItems;
                    RenderInlines(source);
                    _breaksLines = false;
                    break;
                }
                NewLine();
                if (block.Parent?.Kind is BlockKind.ListItem or BlockKind.FootnoteDefinition && source.Length == 0) break;
                _out.Append("<p>");
                var content = InlineParser.Parse(source, _syntax, _links);
                _isAllDisplayMath = InlineNode.AreDisplayFormulas(content, source);
                Render(content, source);
                _isAllDisplayMath = false;
                _out.Append("</p>\n");
                break;
            }
            case BlockKind.Heading:
            {
                string source = Compose(block).TrimEnd(' ', '\t');
                NewLine();
                _out.Append("<h").Append(block.Level);
                var nodes = InlineParser.Parse(source, _syntax, _links);
                if (_options.HeadingIds) _out.Append(" id=\"").Append(Escape(_slugs.Next(BlockText.PlainText(nodes, source)))).Append('"');
                _out.Append('>');
                Render(nodes, source);
                _out.Append("</h").Append(block.Level).Append(">\n");
                break;
            }
            case BlockKind.ThematicBreak:
                Line("<hr />");
                break;
            case BlockKind.CodeBlock:
                RenderCode(block);
                break;
            case BlockKind.MathBlock:
            {
                string source = Compose(block);
                Line(_options.Math?.Invoke(source, true) ?? $"<pre class=\"math\">{Escape(source)}</pre>");
                break;
            }
            case BlockKind.FrontMatter:
                if (_options.ShowFrontMatter) Line($"<pre class=\"front-matter\">{Escape(Compose(block))}</pre>");
                break;
            case BlockKind.HtmlBlock:
                NewLine();
                AppendRawHtml(Compose(block));
                NewLine();
                break;
            case BlockKind.BlockQuote:
                RenderQuote(block);
                break;
            case BlockKind.List:
                RenderList(block);
                break;
            case BlockKind.Table:
                RenderTable(block);
                break;
        }
    }

    private void RenderCode(Block block)
    {
        string info = block.IsFenced ? InlineText.Unescape(_text.ToString(_start + block.Info.Start, block.Info.Length)) : string.Empty;
        int blank = info.AsSpan().IndexOfAny(' ', '\t');
        string language = blank < 0 ? info : info[..blank];
        string code = Compose(block);
        if (_options.CodeBlock?.Invoke(language, code) is { } rich)
        {
            Line(rich);
            return;
        }
        NewLine();
        _out.Append("<pre><code");
        if (language.Length > 0) _out.Append(" class=\"language-").Append(Escape(language)).Append('"');
        _out.Append('>').Append(Escape(code));
        if (block.Lines.Count > (block.HasCaretLine ? 1 : 0)) _out.Append('\n');
        _out.Append("</code></pre>\n");
    }

    private void RenderQuote(Block block)
    {
        if (_syntax.GitHubAlerts && GitHubAlert.Detect(_text, _start, block) is { } alert)
        {
            Line($"<div class=\"markdown-alert markdown-alert-{alert.Type.ToLowerInvariant()}\">");
            Line($"<p class=\"markdown-alert-title\">{alert.Title}</p>");
            var paragraph = alert.Marker;
            var rest = paragraph.Lines.Skip(1).ToList();
            if (rest.Count > 0)
            {
                _out.Append("<p>");
                RenderInlines(BlockText.Compose(_text, _start, rest).TrimEnd());
                _out.Append("</p>\n");
            }
            foreach (var child in block.Children) if (child != paragraph) RenderBlock(child, tight: false);
            Line("</div>");
            return;
        }
        Line("<blockquote>");
        RenderChildren(block.Children, tight: false);
        Line("</blockquote>");
    }

    private void RenderList(Block list)
    {
        NewLine();
        if (list.Ordered)
        {
            _out.Append("<ol");
            if (_syntax.FancyLists)
            {
                // "type" cannot show the parentheses, so the style sheet goes by the class.
                var (type, name) = list.ListStyle switch { ListStyle.LowerAlpha => ("a", "lower-alpha"), ListStyle.UpperAlpha => ("A", "upper-alpha"), ListStyle.LowerRoman => ("i", "lower-roman"), ListStyle.UpperRoman => ("I", "upper-roman"), _ => ("1", "decimal") };
                _out.Append(" type=\"").Append(type).Append("\" class=\"fancy-list-").Append(name).Append(list.ListDelimiter switch { ')' => "-paren", '(' => "-parens", _ => "" }).Append('"');
            }
            if (list.ListStart != 1) _out.Append(" start=\"").Append(list.ListStart).Append('"');
            _out.Append(">\n");
        }
        else _out.Append("<ul>\n");
        foreach (var item in list.Children)
        {
            if (item.Kind != BlockKind.ListItem) continue;
            _out.Append("<li>");
            if (item.Task != TaskState.None)
            {
                string box = item.Task == TaskState.Checked ? "<input checked=\"\" disabled=\"\" type=\"checkbox\"> " : "<input disabled=\"\" type=\"checkbox\"> ";
                if (list.Loose && item.Children.Count > 0 && item.Children[0].Kind == BlockKind.Paragraph)
                {
                    _out.Append("\n<p>").Append(box);
                    RenderInlines(Compose(item.Children[0]).TrimEnd());
                    _out.Append("</p>\n");
                    RenderChildren(item.Children.Skip(1).ToList(), tight: false);
                    _out.Append("</li>\n");
                    continue;
                }
                _out.Append(box);
            }
            RenderChildren(item.Children, tight: !list.Loose);
            _out.Append("</li>\n");
        }
        _out.Append(list.Ordered ? "</ol>\n" : "</ul>\n");
    }

    private void RenderTable(Block table)
    {
        Line("<table>");
        _out.Append("<thead>\n");
        RenderRow(table, table.Rows![0], "th");
        _out.Append("</thead>\n");
        if (table.Rows.Count > 1)
        {
            _out.Append("<tbody>\n");
            for (int i = 1; i < table.Rows.Count; i++) RenderRow(table, table.Rows[i], "td");
            _out.Append("</tbody>\n");
        }
        _out.Append("</table>\n");
    }

    private void RenderRow(Block table, TableRow row, string tag)
    {
        _out.Append("<tr>\n");
        for (int i = 0; i < table.Alignments!.Length; i++)
        {
            _out.Append('<').Append(tag);
            if (table.Alignments[i] != ColumnAlignment.None)
                _out.Append(" align=\"").Append(table.Alignments[i].ToString().ToLowerInvariant()).Append('"');
            _out.Append('>');
            if (i < row.Cells.Length) RenderInlines(CellText(_text, _start, row.Cells[i]));
            _out.Append("</").Append(tag).Append(">\n");
        }
        _out.Append("</tr>\n");
    }

    /// <summary>"\|" is a pipe even inside code spans, so the table layer unescapes it before inline parsing.</summary>
    public static string CellText(Rope text, int start, Segment cell) =>
        text.ToString(start + cell.Start, cell.Length).Replace("\\|", "|", StringComparison.Ordinal);

    // ---- Inlines -----------------------------------------------------------------------------------------------

    private bool _isAllDisplayMath;

    private void RenderInlines(string source) => Render(InlineParser.Parse(source, _syntax, _links), source);

    private void Render(IReadOnlyList<InlineNode> nodes, string source)
    {
        foreach (var node in nodes)
        {
            switch (node.Kind)
            {
                case InlineKind.Text: AppendEscaped(source.AsSpan(node.Start, node.End - node.Start)); break;
                case InlineKind.SoftBreak: _out.Append(_options.SoftBreakAsSpace ? " " : _breaksLines ? "<br />\n" : "\n"); break;
                case InlineKind.HardBreak: _out.Append("<br />\n"); break;
                case InlineKind.Escape or InlineKind.Entity or InlineKind.Emoji: AppendEscaped(node.Literal); break;
                case InlineKind.Code: _out.Append("<code>"); AppendEscaped(node.Literal); _out.Append("</code>"); break;
                case InlineKind.Emphasis: Wrap("em", node, source); break;
                case InlineKind.Strong: Wrap("strong", node, source); break;
                case InlineKind.Strike: Wrap("del", node, source); break;
                case InlineKind.Highlight: Wrap("mark", node, source); break;
                case InlineKind.Superscript: Wrap("sup", node, source); break;
                case InlineKind.Subscript: Wrap("sub", node, source); break;
                case InlineKind.DiffAddition: Wrap("ins", node, source); break;
                case InlineKind.DiffDeletion: Wrap("del", node, source); break;
                case InlineKind.Math or InlineKind.DisplayMath:
                    bool display = _isAllDisplayMath && node.Kind == InlineKind.DisplayMath;
                    _out.Append(_options.Math?.Invoke(node.Literal!, display) ?? $"<span class=\"math\">{Escape(node.Literal!)}</span>");
                    break;
                case InlineKind.Html: AppendRawHtml(node.Literal!); break;
                case InlineKind.FootnoteReference: RenderFootnoteReference(node, source); break;
                case InlineKind.Link or InlineKind.AutoLink or InlineKind.BareLink:
                    string href = SafeUrl(node.Url!);
                    if (href.Length > 0 && _options.LinkTarget is { } target) href = target(node.Url!);
                    _out.Append("<a href=\"").Append(Escape(href)).Append('"');
                    if (node.Title is not null) _out.Append(" title=\"").Append(Escape(node.Title)).Append('"');
                    _out.Append('>');
                    if (node.Kind == InlineKind.Link) Render(node.Children, source);
                    else AppendEscaped(node.Literal);
                    _out.Append("</a>");
                    break;
                case InlineKind.Image:
                    string src = SafeUrl(node.Url!);
                    if (_options.ImageSource is { } map) src = map(node.Url!);
                    _out.Append("<img src=\"").Append(Escape(src)).Append("\" alt=\"").Append(Escape(BlockText.PlainText(node.Children, source))).Append('"');
                    if (node.Title is not null) _out.Append(" title=\"").Append(Escape(node.Title)).Append('"');
                    _out.Append(" />");
                    break;
            }
        }
    }

    private void Wrap(string tag, InlineNode node, string source)
    {
        _out.Append('<').Append(tag).Append('>');
        Render(node.Children, source);
        _out.Append("</").Append(tag).Append('>');
    }

    private void RenderFootnoteReference(InlineNode node, string source)
    {
        string label = node.Literal!;
        if (!_footnoteBlocks.ContainsKey(label))
        {
            AppendEscaped(source.AsSpan(node.Start, node.End - node.Start));
            return;
        }
        int index = _footnotes.IndexOf(label);
        if (index < 0)
        {
            index = _footnotes.Count;
            _footnotes.Add(label);
        }
        string id = Escape(label);
        _out.Append($"<sup class=\"footnote-ref\"><a href=\"#fn-{id}\" id=\"fnref-{id}\">{index + 1}</a></sup>");
    }

    private void AppendRawHtml(string html)
    {
        if (_options.Sanitize) html = HtmlSanitizer.Sanitize(html);
        else if (_options.TagFilter) html = FilterTags(html);
        _out.Append(html);
    }

    private static string FilterTags(string html)
    {
        var builder = new StringBuilder(html.Length + 8);
        for (int i = 0; i < html.Length; i++)
        {
            if (html[i] == '<')
            {
                int name = i + 1 < html.Length && html[i + 1] == '/' ? i + 2 : i + 1;
                if (s_filteredTags.Any(tag => string.Compare(html, name, tag, 0, tag.Length, StringComparison.OrdinalIgnoreCase) == 0 &&
                    (name + tag.Length >= html.Length || !char.IsAsciiLetterOrDigit(html[name + tag.Length]))))
                {
                    builder.Append("&lt;");
                    continue;
                }
            }
            builder.Append(html[i]);
        }
        return builder.ToString();
    }

    private string SafeUrl(string url)
    {
        if (_options.Sanitize && !HtmlSanitizer.IsSafeUrl(url)) return string.Empty;
        return EncodeUrl(url);
    }

    /// <summary>Percent-encodes what may not appear in a URL and leaves existing escapes alone.</summary>
    public static string EncodeUrl(string url)
    {
        StringBuilder? builder = null;
        Span<byte> utf8 = stackalloc byte[4];
        for (int i = 0; i < url.Length; i++)
        {
            char c = url[i];
            bool keep = char.IsAsciiLetterOrDigit(c) || ";/?:@&=+$,-_.!~*'()#".Contains(c)
                || (c == '%' && i + 2 < url.Length && char.IsAsciiHexDigit(url[i + 1]) && char.IsAsciiHexDigit(url[i + 2]));
            if (keep)
            {
                builder?.Append(c);
                continue;
            }
            builder ??= new StringBuilder(url, 0, i, url.Length + 16);
            if (Rune.DecodeFromUtf16(url.AsSpan(i), out var rune, out int used) != System.Buffers.OperationStatus.Done) rune = Rune.ReplacementChar;
            int count = rune.EncodeToUtf8(utf8);
            for (int k = 0; k < count; k++) builder.Append('%').Append(utf8[k].ToString("X2"));
            i += Math.Max(1, used) - 1;
        }
        return builder?.ToString() ?? url;
    }

    public static string Escape(string text)
    {
        if (text.AsSpan().IndexOfAny("&<>\"") < 0) return text;
        return new StringBuilder(text).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").ToString();
    }

    private void AppendEscaped(ReadOnlySpan<char> text)
    {
        while (true)
        {
            int next = text.IndexOfAny("&<>\"");
            if (next < 0)
            {
                _out.Append(text);
                return;
            }
            _out.Append(text[..next]);
            _out.Append(text[next] switch { '&' => "&amp;", '<' => "&lt;", '>' => "&gt;", _ => "&quot;" });
            text = text[(next + 1)..];
        }
    }
}

public sealed record GitHubAlert(string Type, string Title, Block Marker)
{
    public static readonly string[] Types = ["NOTE", "TIP", "IMPORTANT", "WARNING", "CAUTION"];

    public static GitHubAlert? Detect(Rope text, int start, Block quote)
    {
        if (quote.Children.Count == 0 || quote.Children[0] is not { Kind: BlockKind.Paragraph } paragraph) return null;
        var line = paragraph.Lines[0];
        if (line.Length is < 6 or > 24) return null;
        string first = text.ToString(start + line.Start, line.Length).Trim();
        if (!first.StartsWith("[!", StringComparison.Ordinal) || first[^1] != ']') return null;
        string type = first[2..^1].ToUpperInvariant();
        return Types.Contains(type) ? new GitHubAlert(type, char.ToUpperInvariant(type[0]) + type[1..].ToLowerInvariant(), paragraph) : null;
    }
}
