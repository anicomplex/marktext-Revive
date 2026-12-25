using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Theming;
using Xunit;

namespace MarkText.Revive.Tests;

public sealed class TyporaThemeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("revive-theme-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private string Write(string name, string css)
    {
        string path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, css);
        return path;
    }

    private Theme Theme(string css) => Core.Theming.Theme.FromTypora("typora:test", Write("test.css", css));

    private static ComputedStyle Style(string css, string path, bool isPaper = false)
    {
        var sheet = new StyleSheet(isPaper);
        sheet.Add(css);
        return sheet.StyleOf(path);
    }

    [Theory]
    [InlineData("h1{color:#111111} #write h1{color:#222222} h1{color:#333333}", "#222222")]
    [InlineData("h1{color:#111111 !important} #write h1{color:#222222}", "#111111")]
    [InlineData("h1{color:#111111} h1{color:#222222}", "#222222")]
    [InlineData("#write > h1{color:#111111} body > h1{color:#222222}", "#111111")]
    [InlineData("h1:hover{color:#111111} h1::before{color:#222222} h1:not(.md-focus){color:#333333}", "#333333")]
    [InlineData("p + h1{color:#111111} [class~=big]{color:#222222}", "#222222")]
    [InlineData(":is(h1, h2).big, h3{color:#111111} h1{color:#222222}", "#111111")]
    [InlineData("#write{color:#111111}", "#111111")]
    [InlineData("h1{color:#111111; color:nonsense}", "#111111")]
    [InlineData("/* } h1{color:#222222} */ h1{color:#111111}", "#111111")]
    [InlineData("a{b:url(\"data:x;}{\")} h1{color:#111111}", "#111111")]
    [InlineData("h1{color:hsl(120, 100%, 25%)}", "#008000")]
    public void TheRuleThatCountsIsFound(string css, string color) => Assert.Equal(color, Style(css, "html body div#write h1.big").Color.Css);

    [Theory]
    [InlineData(":root{--a:#111111} h1{color:var(--a)}", "#111111")]
    [InlineData(":root{--a:var(--b);--b:#111111} h1{color:var(--a)}", "#111111")]
    [InlineData("h1{color:var(--none, #111111)}", "#111111")]
    [InlineData("#write{--a:#111111} :root{--a:#222222} h1{color:var(--a)}", "#111111")]
    [InlineData("h1{color:#111111; color:var(--none)}", "#111111")]
    [InlineData(":root{--a:var(--a)} h1{color:#111111; color:var(--a)}", "#111111")]
    public void VariablesAreFollowed(string css, string color) => Assert.Equal(color, Style(css, "html body div#write h1").Color.Css);

    [Fact]
    public void MediaQueriesDependOnTheUse()
    {
        const string Css = "p{color:#111111} @media print{p{color:#222222}} @media (min-width: 5000px){p{color:#333333}} @media screen and (min-width: 500px){p{color:#444444}} @media (prefers-color-scheme: dark){p{color:#555555}}";
        Assert.Equal("#444444", Style(Css, "html p").Color.Css);
        Assert.Equal("#222222", Style(Css, "html p", isPaper: true).Color.Css);
    }

    [Theory]
    [InlineData("html{font-size:10px} h1{font-size:2rem}", 20)]
    [InlineData("#write{font-size:20px} h1{font-size:150%}", 30)]
    [InlineData("h1{font-size:calc(1rem + 2 * 4px)}", 24)]
    [InlineData("h1{font-size:clamp(10px, 50px, 1.5rem)}", 24)]
    [InlineData("h1{font:italic bold 18px/1.5 Georgia, serif}", 18)]
    public void SizesAreWorkedOut(string css, double size) => Assert.Equal(size, Style(css, "html body div#write h1").FontSize, 3);

    [Fact]
    public void BordersComeFromAllTheirProperties()
    {
        Assert.Equal(new Edge(4, new Rgba(1, 2, 3)), Style("p{border-left:4px solid rgb(1,2,3)}", "html p").Left);
        Assert.Equal(new Edge(2, new Rgba(1, 2, 3)), Style("p{color:rgb(1,2,3);border:solid;border-width:1px 2px 3px}", "html p").Left);
        Assert.False(Style("p{border:1px solid red;border-left:none}", "html p").Left.IsVisible);
        Assert.False(Style("p{border-left:4px}", "html p").Left.IsVisible);
        Assert.Equal(new Edge(1, new Rgba(255, 0, 0)), Style("p{border-bottom-style:dotted;border-bottom-width:thin;border-bottom-color:red}", "html p").Bottom);
    }

    [Fact]
    public void AThemeDecidesOverFontsColorsAndBoxes()
    {
        var theme = Theme("""
            :root { --bg-color: #202124; --text-color: #e0e0e0; --side-bar-bg-color: #303134; --primary-color: #8ab4f8; }
            html { font-size: 18px } body { font-family: "Some Font", serif; line-height: 1.7 } #write { max-width: 860px }
            #write h1 { font-size: 2rem; text-align: center; border-bottom: 1px solid #555555 }
            h2 span { background: #8ab4f8; color: #202124; padding: 2px }
            blockquote { border-left: 4px solid #8ab4f8; background: rgba(138, 180, 248, 0.1); color: #bbbbbb }
            code { color: #ff8800; background: transparent } .md-fences { background-color: #111111; border: 1px solid #444444 }
            table tr:nth-child(2n) td { background-color: #2a2b2e } th { background-color: #333333 } a { text-decoration: underline; color: #8ab4f8 }
            .cm-s-inner .cm-keyword { color: #c58af9; font-weight: bold } .cm-s-inner span.cm-comment { color: #777777; font-style: italic } hr { height: 3px; background: #666666; border: none }
            """);
        var style = theme.Style!;
        Assert.True(theme.IsDark);
        Assert.Equal(("#202124", "#e0e0e0", "#303134", "#8ab4f8"), (theme.Background.Css, theme["editorColor"].Css, theme["sideBarBgColor"].Css, theme["themeColor"].Css));
        Assert.Equal((18, 1.7, 924), (style.FontSize!.Value, style.LineHeight!.Value, style.Width!.Value));
        Assert.StartsWith("\"Some Font\"", style.Font, StringComparison.Ordinal);
        Assert.Equal((2, ColumnAlignment.Center, new Edge(1, new Rgba(0x55, 0x55, 0x55))), (style.Headings![0].Size, style.Headings[0].Alignment, style.Headings[0].Bottom));
        Assert.Equal(("#8ab4f8", "#202124", true), (style.Headings[1].Back.Css, style.Headings[1].Color.Css, style.Headings[1].IsShrunk));
        Assert.Equal((4, "#8ab4f8", "#bbbbbb"), (style.QuoteBar!.Value, theme["blockquoteBorderColor"].Css, theme["blockquoteTextColor"].Css));
        Assert.Equal(("#ff8800", 0), (style.InlineCodeText!.Value.Css, style.InlineCodeBack!.Value.A));
        Assert.Equal(("#111111", "#444444"), (theme["codeBlockBgColor"].Css, style.CodeBorder.Color.Css));
        Assert.Equal(("#333333", "#2a2b2e"), (style.TableHeaderBack!.Value.Css, style.TableEvenBack!.Value.Css));
        Assert.Equal((3, "#666666"), (style.RuleHeight!.Value, theme["hrColor"].Css));
        Assert.True(style.HasUnderlinedLinks);
        Assert.Equal(new TokenStyle(new Rgba(0xc5, 0x8a, 0xf9), true, false), theme.TokenColors["keyword"]);
        Assert.Equal(new TokenStyle(new Rgba(0x77, 0x77, 0x77), false, true), theme.TokenColors["comment"]);
    }

    [Fact]
    public void AnEmptyThemeIsReadable()
    {
        var theme = Theme("");
        Assert.False(theme.IsDark);
        Assert.True(theme.Background.Luminance - theme["editorColor"].Luminance > 0.5);
        Assert.Equal(6, theme.Style!.Headings!.Length);
        Assert.NotEmpty(theme.TokenColors);
        // An accent that disappears in the ground is no use for the marks of the side bar.
        Assert.NotEqual("#fefefe", Theme(":root{--primary-color:#fefefe}")["themeColor"].Css);
    }

    [Fact]
    public void OnlyFilesOfTheThemeAreRead()
    {
        Write("../outside.css", "h1{color:#ff0000}");
        Write("test/colors.css", "h2{color:#00ff00} @import url(more.css);");
        Write("test/more.css", "h3{color:#0000ff}");
        Write("test/a.ttf", "x");
        var theme = Theme("""
            @import "../outside.css"; @import url(https://example.com/a.css); @import url("test/colors.css"); @import url(\\server\share\a.css); @import 'file:///c:/a.css'; @import url(test/colors.css) print;
            @include-when-export url(https://example.com/font.css);
            @font-face { font-family: Mine; src: local("Mine"), url(https://example.com/a.ttf), url('./test/a.ttf') format("truetype") }
            @font-face { font-family: Other; src: url(../../a.ttf) }
            """);
        try
        {
            Assert.Equal(("#333333", "#00ff00", "#0000ff"), (theme["h1Color"].Css, theme["h2Color"].Css, theme["h3Color"].Css));
            Assert.Equal(["Mine"], theme.Style!.Fonts.Select(static f => f.Name));
        }
        finally { File.Delete(Path.Combine(_folder, "../outside.css")); }
    }

    [Theory]
    [InlineData("{{{{")]
    [InlineData("}}}} h1{color:#111111}")]
    [InlineData("h1{color:#111111")]
    [InlineData("h1{color:var(--a")]
    [InlineData("@media{ h1{ @import url(")]
    [InlineData("h1[data=\"x{color:red}")]
    [InlineData(":not(:not(:not({color:red}")]
    [InlineData("a:not(){color:red} :nth-child(){color:red} :nth-child(n-){color:red} \\")]
    [InlineData("h1{font-size:calc(1px / 0); line-height:calc((((; border:; margin}")]
    public void BrokenStyleSheetsDoNoHarm(string css) => Assert.Equal(6, Theme(css).Style!.Headings!.Length);

    [Fact]
    public void AnExportedStyleSheetReachesNothing()
    {
        string css = Theme("body{font-family:\"A</style><script>\", url(https://example.com/x), 'B C';background:#fff url(https://example.com/a.png)} h1{color:red}").ToCss();
        Assert.DoesNotContain("http", css, StringComparison.Ordinal);
        Assert.DoesNotContain("<", css, StringComparison.Ordinal);
        Assert.Contains("\"B C\"", css, StringComparison.Ordinal);
        Assert.Contains(".markdown-body h1{color:#ff0000", css, StringComparison.Ordinal);
        foreach (string id in Core.Theming.Theme.Light.Concat(Core.Theming.Theme.Dark)) Assert.Contains("background-color", Core.Theming.Theme.Get(id).ToCss(), StringComparison.Ordinal);
    }
}
