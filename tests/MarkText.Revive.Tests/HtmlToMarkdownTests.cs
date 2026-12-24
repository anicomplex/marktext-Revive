using MarkText.Revive.Core.Html;

namespace MarkText.Revive.Tests;

public class HtmlToMarkdownTests
{
    [Theory]
    [InlineData("<h1>Title</h1><p>Hello <b>bold</b> and <i>it</i>.</p>", "# Title\n\nHello **bold** and *it*.")]
    [InlineData("<ul><li>a</li><li>b<ul><li>c</li></ul></li></ul>", "- a\n- b\n  - c")]
    [InlineData("<ol start=\"3\"><li>a</li><li>b</li></ol>", "3. a\n4. b")]
    [InlineData("<ul><li><input type=\"checkbox\" checked> done</li><li><input type=checkbox>open</li></ul>", "- [x] done\n- [ ] open")]
    [InlineData("<pre><code class=\"language-js\">let a = 1\nlet b</code></pre>", "```js\nlet a = 1\nlet b\n```")]
    [InlineData("<blockquote><p>a</p><p>b</p></blockquote>", "> a\n>\n> b")]
    [InlineData("<table><tr><td>a</td><td>b</td></tr><tr><td>1|2</td><td>x<br>y</td></tr></table>", "| a | b |\n| --- | --- |\n| 1\\|2 | x<br>y |")]
    [InlineData("<a href=\"https://a.b/c\" title=\"T\">link</a> <img src=\"x.png\" alt=\"pic\">", "[link](https://a.b/c \"T\") ![pic](x.png)")]
    [InlineData("<b style=\"font-weight:normal\"><p>Google <span style=\"font-weight:700\">Docs</span></p></b>", "Google **Docs**")]
    [InlineData("<p>a <strong> b </strong>c</p>", "a  **b** c")]
    [InlineData("<script>alert(1)</script><p onclick=x>ok</p><style>p{}</style>", "ok")]
    [InlineData("line one<br>line two", "line one  \nline two")]
    [InlineData("<p>x<sup>2</sup> <kbd>Ctrl</kbd> <del>old</del></p>", "x<sup>2</sup> <kbd>Ctrl</kbd> ~~old~~")]
    [InlineData("<html><body><!--StartFragment--><p>only</p><!--EndFragment--><p>not</p></body></html>", "only")]
    [InlineData("<div><div>a</div><div>b</div></div>", "a\n\nb")]
    [InlineData("<code>a`b</code>", "``a`b``")]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>", "x")]
    public void HtmlBecomesMarkdown(string html, string markdown) => Assert.Equal(markdown, HtmlToMarkdown.Convert(html));

    [Fact]
    public void DamagedHtmlDoesNotFail()
    {
        string[] parts = ["<p>", "</p>", "<td>", "</table>", "<table>", "<li>", "</ul>", "<b>", "</i>", "text", "<", "&amp;", "<br/>", "<a href='", "<!--", "<tr>", "<pre>", "\n", "</"];
        var random = new Random(3);
        for (int i = 0; i < 5000; i++) HtmlToMarkdown.Convert(string.Concat(Enumerable.Range(0, 15).Select(_ => parts[random.Next(parts.Length)])));
        HtmlToMarkdown.Convert(string.Concat(Enumerable.Repeat("<div>", 50_000)));
    }
}
