using System.Globalization;
using System.Text;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Theming;

/// <summary>Themes as a style sheet for HTML files.</summary>
public sealed partial class Theme
{
    /// <summary>
    /// Makes an exported page look like the editor. It is written from what the theme came to, never copied from its style
    /// sheet, so nothing in there can make a page load something.
    /// </summary>
    /// <param name="font">Replace what the theme has, when the user has set them.</param>
    public string ToCss(string? font = null, double? size = null, double? lineHeight = null)
    {
        const string Page = ".markdown-body";
        var css = new StringBuilder();
        var style = Style ?? new ThemeStyle();
        double text = size ?? style.FontSize ?? 16;
        Rule($"html,body,{Page}", $"background-color:{Background.Css}");
        if (IsDark) Rule("html", "color-scheme:dark");
        Rule(Page, $"color:{this["editorColor"].Css};font-family:{Names(font ?? style.Font ?? "Open Sans")},\"Segoe UI\",\"Microsoft YaHei\",sans-serif,\"Segoe UI Emoji\";font-size:{Number(text)}px;line-height:{Number(lineHeight ?? style.LineHeight ?? 1.6)}");
        if (style.Width is > 0 and var width) Rule(Page, $"max-width:{Number(width - 64)}px;margin-left:auto;margin-right:auto");
        for (int level = 1; level <= 6; level++)
        {
            string name = $"{Page} h{level}";
            Rule(name, $"color:{Heading(level).Css};border-bottom:0;padding-bottom:0");
            if (style.Headings?[level - 1] is not { } heading) continue;
            var parts = new StringBuilder($"font-size:{Number(heading.Size)}em;line-height:{Number(heading.LineHeight)};font-weight:{heading.Weight};font-style:{(heading.IsItalic ? "italic" : "normal")}");
            if (heading.Font is not null) parts.Append(";font-family:").Append(Names(heading.Font)).Append(",\"Microsoft YaHei\",sans-serif");
            if (heading.Alignment is ColumnAlignment.Center or ColumnAlignment.Right) parts.Append(";text-align:").Append(heading.Alignment == ColumnAlignment.Center ? "center" : "right");
            if (heading.Back.A > 0) parts.Append(";background-color:").Append(heading.Back.Css).Append(";padding:2px 10px;border-radius:3px");
            if (heading.IsShrunk) parts.Append(";display:table").Append(heading.Alignment == ColumnAlignment.Center ? ";margin-left:auto;margin-right:auto" : "");
            if (heading.Left.IsVisible) parts.Append(";padding-left:10px;border-left:").Append(Line(heading.Left));
            if (heading.Bottom.IsVisible) parts.Append(";padding-bottom:0.3em;border-bottom:").Append(Line(heading.Bottom));
            Rule(name, parts.ToString());
        }
        Rule($"{Page} a", $"color:{this["linkColor"].Css};text-decoration:{(style.HasUnderlinedLinks ? "underline" : "none")}");
        Rule($"{Page} strong", $"color:{this["strongColor"].Css}");
        Rule($"{Page} em", $"color:{this["emColor"].Css}");
        Rule($"{Page} :is(h1,h2,h3,h4,h5,h6,a) :is(strong,em)", "color:inherit");
        Rule($"{Page} li::marker", $"color:{this["listMarkerColor"].Css}");
        Rule($"{Page} hr", $"height:{Number(style.RuleHeight ?? 2)}px;border:0;background-color:{this["hrColor"].Css}");
        Rule($"{Page} blockquote", $"color:{this["blockquoteTextColor"].Css};border-left:{Number(style.QuoteBar ?? 3)}px solid {this["blockquoteBorderColor"].Css}" + (style.QuoteBack is { A: > 0 } quote ? $";background-color:{quote.Css};padding-top:0.5em;padding-bottom:0.5em" : ""));
        Rule($"{Page} :not(pre)>code", $"color:{(style.InlineCodeText ?? this["editorColor80"]).Css};background-color:{(style.InlineCodeBack ?? this["codeBlockBgColor"]).Css}");
        string code = style.CodeFont is null ? "" : $";font-family:{Names(style.CodeFont)},Consolas,monospace";
        Rule($"{Page} pre.mu-code-block", $"color:{CodeText.Css};background-color:{this["codeBlockBgColor"].Css};border:{(style.CodeBorder.IsVisible ? Line(style.CodeBorder) : "0")}");
        Rule($"{Page} pre.mu-code-block code,{Page} :not(pre)>code", "text-shadow:none" + code);
        Rule($"{Page} pre.mu-code-block code", $"color:inherit;background:none;font-size:{Number((style.CodeSize ?? 14) / (style.FontSize ?? 16))}em");
        Rule($"{Page} mark", $"color:{(style.MarkText?.Css ?? "inherit")};background-color:{(style.MarkBack ?? new Rgba(255, 212, 0, 90)).Css}");
        Rule($"{Page} table tr", $"background-color:transparent;border-color:{this["tableBorderColor"].Css}");
        Rule($"{Page} table :is(th,td)", $"border-color:{this["tableBorderColor"].Css}");
        Rule($"{Page} table th", $"color:{(style.TableHeaderText ?? this["editorColor"]).Css};background-color:{(style.TableHeaderBack ?? default).Css}");
        Rule($"{Page} table tbody tr:nth-child(2n)", $"background-color:{(style.TableEvenBack ?? default).Css}");
        foreach (var (token, look) in TokenColors)
        {
            string parts = (look.Color is { } color ? $"color:{color.Css};" : "") + (look.Bold ? "font-weight:bold;" : "") + (look.Italic ? "font-style:italic;" : "");
            if (parts.Length > 0) Rule($"{Page} .token.{token}", parts + "background:none");
        }
        return css.ToString();

        void Rule(string selector, string declarations) => css.Append(selector).Append('{').Append(declarations).Append("}\n");
        static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        static string Line(Edge edge) => $"{Number(edge.Width)}px solid {edge.Color.Css}";
        static string Names(string list)
        {
            // Only names get through, whatever else the list of a style sheet has in it.
            var names = StyleSheet.Split(list, ',').Where(static n => !n.Contains('(', StringComparison.Ordinal)).Select(static n => new string([.. StyleSheet.Unquote(n).Where(static c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.')]).Trim()).Where(static n => n.Length > 0);
            return string.Join(',', names.Select(static n => n is "serif" or "sans-serif" or "monospace" ? n : $"\"{n}\"").DefaultIfEmpty("sans-serif"));
        }
    }
}
