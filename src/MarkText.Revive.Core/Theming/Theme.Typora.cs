using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Theming;

/// <summary>Themes written for Typora. Their style sheets are asked how each part of a document would look there.</summary>
public sealed partial class Theme
{
    public const string TyporaPrefix = "typora:";

    /// <summary>What applies before the style sheet of a theme has its say, as in every browser and in Typora itself.</summary>
    private const string TyporaBase = """
        :root { --bg-color: #ffffff; --text-color: #333333; --select-text-bg-color: #b5d6fc; --monospace: "Lucida Console", Consolas, Courier, monospace; }
        html { font-size: 16px; line-height: 1.6; color: var(--text-color); background-color: var(--bg-color); font-family: "Segoe UI", "Helvetica Neue", Helvetica, Arial, sans-serif; }
        #typora-sidebar { background-color: var(--side-bar-bg-color, transparent); color: var(--control-text-color, inherit); }
        h1 { font-size: 2em } h2 { font-size: 1.5em } h3 { font-size: 1.17em } h4 { font-size: 1em } h5 { font-size: 0.83em } h6 { font-size: 0.67em }
        h1, h2, h3, h4, h5, h6, th, strong { font-weight: bold } em { font-style: italic } th { text-align: center }
        code, .md-fences { font-family: var(--monospace) } .md-fences, code { font-size: 0.9em }
        mark { background-color: #ffff00; color: #000000 } a { color: #0645ad }
        ::selection { background-color: var(--select-text-bg-color) }
        """;

    /// <summary>The usual colors of the code editor inside of Typora, for a theme that brings none.</summary>
    private const string TyporaCode = """
        .cm-keyword { color: #770088 } .cm-atom { color: #221199 } .cm-number { color: #116644 } .cm-def { color: #0000ff } .cm-variable-2 { color: #0055aa } .cm-variable-3 { color: #008855 }
        .cm-comment { color: #aa5500 } .cm-string { color: #aa1111 } .cm-string-2 { color: #ff5500 } .cm-meta, .cm-qualifier { color: #555555 } .cm-builtin { color: #3300aa }
        .cm-bracket { color: #999977 } .cm-tag { color: #117700 } .cm-attribute { color: #0000cc }
        """;

    /// <summary>Which class of the code editor of Typora marks what a token class stands for.</summary>
    private static readonly (string Token, string[] Classes)[] s_codeClasses =
    [
        ("keyword", ["cm-keyword"]), ("atrule", ["cm-def", "cm-keyword"]), ("important", ["cm-keyword"]), ("boolean", ["cm-atom"]), ("constant", ["cm-atom"]), ("symbol", ["cm-atom"]), ("number", ["cm-number"]),
        ("function", ["cm-def", "cm-variable"]), ("class-name", ["cm-type", "cm-variable-3", "cm-def"]), ("namespace", ["cm-variable-3"]), ("builtin", ["cm-builtin", "cm-variable-3"]), ("variable", ["cm-variable-2", "cm-variable"]),
        ("property", ["cm-property"]), ("operator", ["cm-operator"]), ("entity", ["cm-atom"]), ("punctuation", ["cm-bracket"]), ("comment", ["cm-comment"]), ("prolog", ["cm-meta"]), ("doctype", ["cm-meta"]), ("cdata", ["cm-atom"]),
        ("string", ["cm-string"]), ("char", ["cm-string"]), ("attr-value", ["cm-string"]), ("url", ["cm-string"]), ("regex", ["cm-string-2", "cm-string"]), ("tag", ["cm-tag"]), ("attr-name", ["cm-attribute"]),
        ("selector", ["cm-qualifier", "cm-tag"]), ("title", ["cm-header"]), ("inserted", ["cm-positive"]), ("deleted", ["cm-negative"]),
    ];

    /// <summary>Reads a theme of Typora from its style sheet. Throws when the file cannot be read.</summary>
    /// <param name="customCss">Replaces variables of the finished theme, as with every other one.</param>
    public static Theme FromTypora(string id, string path, string customCss = "", bool isPaper = false) => new(id, StyleSheet.Load(path, TyporaBase, isPaper), customCss);

    /// <summary>The same colors with another look.</summary>
    public Theme With(ThemeStyle style) => new(this, style);

    private Theme(Theme other, ThemeStyle style)
    {
        (Id, IsDark, Style, TokenColors) = (other.Id, other.IsDark, style, other.TokenColors);
        _variables = new Dictionary<string, string>(other._variables);
    }

    private Theme(string id, StyleSheet sheet, string customCss)
    {
        const string Page = "html body.typora-node.os-windows content div#write.is-node", Paragraph = Page + " p.md-end-block.md-p", Table = Page + " figure.md-table-fig table.md-table";
        const string Fences = Page + " pre.md-fences.md-end-block.ty-contain-cm.modeLoaded";
        Id = id;
        var (html, body, content, write, text) = (sheet.StyleOf("html"), sheet.StyleOf("html body.typora-node.os-windows"), sheet.StyleOf("html body.typora-node.os-windows content"), sheet.StyleOf(Page), sheet.StyleOf(Paragraph + " span.md-plain"));
        var background = new Rgba(255, 255, 255);
        foreach (var layer in (ComputedStyle[])[html, body, content, write]) background = layer.Background.Over(background);
        IsDark = background.Luminance < 0.5;

        // Everything that a style sheet for Typora says nothing about comes from the theme with the closest colors.
        var near = Get(IsDark ? "dark" : "light");
        _variables = new Dictionary<string, string>(near._variables);
        var color = text.Color.Over(background);
        Set("editorBgColor", background);
        Set("editorColor", color);
        foreach (int share in (int[])[80, 60, 50, 40, 30, 10]) Set("editorColor" + share, color.WithAlpha(share / 100.0));
        Set("editorColor04", color.WithAlpha(0.04));

        var link = sheet.StyleOf(Paragraph + " span[md-inline=link] a");
        Set("linkColor", link.Color);
        var accent = Variable(write, "--primary-color") ?? Variable(write, "--active-file-border-color") ?? link.Color;
        // An accent that nobody could tell from the ground is none.
        if (IsFaint(accent)) accent = IsFaint(link.Color) ? color : link.Color;
        Set("themeColor", accent);
        for (int share = 10; share <= 90; share += 10) Set("themeColor" + share, accent.WithAlpha(share / 100.0));
        Set("highlightThemeColor", accent);
        Set("strongColor", sheet.StyleOf(Paragraph + " span[md-inline=strong] strong").Color);
        Set("emColor", sheet.StyleOf(Paragraph + " span[md-inline=em] em").Color);
        var selection = sheet.StyleOf(Paragraph + " span.md-plain::selection").Background;
        if (selection.A > 0) Set("selectionColor", Math.Abs(selection.Over(background).Luminance - color.Luminance) < 0.35 && selection.A > 120 ? selection.WithAlpha(0.45) : selection);
        Set("listMarkerColor", sheet.StyleOf(Page + " ul.ul-list li.md-list-item::marker").Color);

        var rule = sheet.StyleOf(Page + " hr.md-end-block");
        var ruleEdge = rule.Top.IsVisible ? rule.Top : rule.Bottom;
        bool isFilled = rule.Background.A > 0 && rule.Height is not 0;
        Set("hrColor", isFilled ? rule.Background : ruleEdge.IsVisible ? ruleEdge.Color : color.WithAlpha(0.2));

        var quote = sheet.StyleOf(Page + " blockquote");
        var quoteText = sheet.StyleOf(Page + " blockquote p.md-end-block.md-p span.md-plain");
        Set("blockquoteTextColor", quoteText.Color);
        Set("blockquoteBorderColor", quote.Left.IsVisible ? quote.Left.Color : new Rgba(0, 0, 0, 0));

        var headings = new HeadingStyle[6];
        for (int level = 1; level <= 6; level++)
        {
            string path = $"{Page} h{level}.md-end-block.md-heading";
            var (box, inner) = (sheet.StyleOf(path), sheet.StyleOf(path + " span.md-plain"));
            Set($"h{level}Color", inner.Color);
            headings[level - 1] = new HeadingStyle(Math.Clamp(inner.FontSize / write.FontSize, 0.5, 5), Math.Clamp(box.LineHeight ?? 1.4, 1.1, 2.5), inner.Weight, inner.Color, inner.Font == text.Font ? null : inner.Font, inner.IsItalic,
                box.Align switch { "center" => ColumnAlignment.Center, "right" or "end" => ColumnAlignment.Right, _ => ColumnAlignment.None }, inner.Background.A > 0 ? inner.Background : box.Background, inner.Background.A > 0 || box.IsShrunk, Thin(box.Left), Thin(box.Bottom));
        }

        var fences = sheet.StyleOf(Fences + " div.CodeMirror.cm-s-inner.CodeMirror-wrap");
        var outside = sheet.StyleOf(Fences);
        var codeBack = fences.Background.A > 0 ? fences.Background : outside.Background.A > 0 ? outside.Background : color.WithAlpha(0.05);
        Set("codeBlockBgColor", codeBack);
        Set("codeBgColor", codeBack);
        Set("codeBlockColor", fences.Color);
        var inline = sheet.StyleOf(Paragraph + " span[md-inline=code] code");
        var mark = sheet.StyleOf(Paragraph + " span[md-inline=highlight] mark");
        var cell = sheet.StyleOf(Table + " tbody tr.md-end-block:1 td");
        var row = sheet.StyleOf(Table + " tbody tr.md-end-block:1");
        var head = sheet.StyleOf(Table + " thead tr.md-end-block:1 th");
        var line = new[] { cell.Bottom, cell.Top, cell.Left, row.Top, row.Bottom, head.Bottom }.FirstOrDefault(static l => l.IsVisible);
        Set("tableBorderColor", line.IsVisible ? line.Color : color.WithAlpha(0.15));
        Set("footnoteBgColor", color.WithAlpha(0.05));

        // ---- Side bar and menus
        var bar = sheet.StyleOf("html body.typora-node.os-windows div#typora-sidebar");
        var barBack = bar.Background.Over(background);
        var barColor = Math.Abs(bar.Color.Over(barBack).Luminance - barBack.Luminance) < 0.2 ? color : bar.Color;
        Set("sideBarBgColor", barBack);
        foreach (string name in (string[])["sideBarColor", "sideBarTitleColor", "sideBarTextColor"]) Set(name, barColor);
        Set("sideBarIconColor", barColor.WithAlpha(0.7));
        Set("iconColor", color.WithAlpha(0.6));
        Set("sideBarItemHoverBgColor", Tint(Variable(write, "--item-hover-bg-color"), barColor, barBack));
        var raised = IsDark ? new Rgba(255, 255, 255, 14).Over(background) : background;
        Set("floatBgColor", raised);
        Set("itemBgColor", raised);
        Set("floatFontColor", color);
        Set("floatHoverColor", color.WithAlpha(0.08));
        Set("floatBorderColor", color.WithAlpha(0.15));
        Set("inputBgColor", color.WithAlpha(0.06));
        Set("buttonBgColor", raised);
        Set("buttonBgColorHover", color.WithAlpha(0.1).Over(raised));
        Set("buttonFontColor", color);
        foreach (var pair in Variables(customCss)) _variables[pair.Key] = pair.Value;

        Style = new ThemeStyle
        {
            Font = text.Font, FontSize = Math.Clamp(text.FontSize, 8, 40), LineHeight = Math.Clamp(text.LineHeight ?? 1.5, 1.1, 3), Width = WidthOf(write), Headings = headings, Fonts = sheet.Fonts,
            CodeFont = fences.Font, CodeSize = Math.Clamp(fences.FontSize, 8, 40), CodeLineHeight = Math.Clamp(fences.LineHeight ?? 1.6, 1.1, 3), CodeBorder = Thin(outside.Top.IsVisible ? outside.Top : outside.Left.IsVisible ? default : outside.Bottom),
            InlineCodeText = inline.Color, InlineCodeBack = inline.Background, MarkText = mark.Color, MarkBack = mark.Background, HasUnderlinedLinks = link.IsUnderlined || link.Bottom.IsVisible,
            QuoteBack = quote.Background, QuoteBar = quote.Left.IsVisible ? Math.Clamp(quote.Left.Width, 1, 10) : 0, RuleHeight = Math.Clamp(isFilled ? rule.Height ?? 1 : ruleEdge.IsVisible ? ruleEdge.Width : 1, 0.5, 12),
            TableHeaderText = head.Color, TableHeaderBack = Layers(head.Background, sheet.StyleOf(Table + " thead tr.md-end-block:1").Background, sheet.StyleOf(Table + " thead").Background),
            TableEvenBack = Layers(sheet.StyleOf(Table + " tbody tr.md-end-block:2 td").Background, sheet.StyleOf(Table + " tbody tr.md-end-block:2").Background),
        };
        TokenColors = IsDark && !sheet.Mentions("cm-keyword") ? near.TokenColors : TokensOf(sheet, Fences + " div.CodeMirror.cm-s-inner.CodeMirror-wrap div.CodeMirror-code pre.CodeMirror-line", fences.Color);

        bool IsFaint(Rgba value) => Math.Abs(value.Over(background).Luminance - background.Luminance) < 0.2;
        void Set(string name, Rgba value) => _variables[name] = value.Css;
        static Edge Thin(Edge edge) => edge with { Width = Math.Clamp(edge.Width, 0, 12) };
        static Rgba? Variable(ComputedStyle style, string name) => style.Variables.TryGetValue(name, out string? value) && StyleSheet.Substitute(value, style.Variables) is { } text ? Rgba.Parse(text) : null;

        // A mark under the pointer that hides the text would come with another text color, which nothing here has.
        static Rgba Tint(Rgba? wanted, Rgba text, Rgba ground) => wanted is { } color && Math.Abs(color.Over(ground).Luminance - text.Luminance) > 0.35 ? color : text.WithAlpha(0.1);
    }

    private static Rgba Layers(params ReadOnlySpan<Rgba> colors)
    {
        foreach (var color in colors) if (color.A > 0) return color;
        return default;
    }

    private static double? WidthOf(ComputedStyle write)
    {
        if (write.MaxWidth is not { } text) return null;
        var lengths = new Lengths(write.FontSize, 16, 0);
        if (text.EndsWith('%')) return double.TryParse(text[..^1], System.Globalization.CultureInfo.InvariantCulture, out double share) ? -Math.Clamp(share, 20, 100) / 100 : null;
        // The margins of the editor are a little wider than those of Typora.
        return lengths.Parse(text) is { } width ? Math.Clamp(width, 300, 4000) + 64 : text is "none" or "unset" or "initial" ? -1 : null;
    }

    private static Dictionary<string, TokenStyle> TokensOf(StyleSheet sheet, string line, Rgba plain)
    {
        var result = new Dictionary<string, TokenStyle>();
        var usual = sheet.Mentions("cm-keyword") ? null : new StyleSheet();
        usual?.Add(TyporaCode);
        foreach (var (token, classes) in s_codeClasses)
        {
            foreach (string name in classes)
            {
                var style = usual?.StyleOf("span." + name) ?? sheet.StyleOf($"{line} span span.{name}");
                bool hasColor = usual is null ? style.Color != plain : style.Color != new Rgba(0, 0, 0);
                if (!hasColor && style.Weight < 600 && !style.IsItalic) continue;
                result[token] = new TokenStyle(hasColor ? style.Color : null, style.Weight >= 600, style.IsItalic);
                break;
            }
        }
        return result;
    }
}
