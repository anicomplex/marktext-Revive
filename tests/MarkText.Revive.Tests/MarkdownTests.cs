using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Tests;

public class MarkdownTests
{
    private static string Html(string markdown, MarkdownOptions? options = null) => HtmlRenderer.Render(markdown, options).Trim();

    [Theory]
    [InlineData("**“重点”**内容", "<p><strong>“重点”</strong>内容</p>")]
    [InlineData("这是**强调。**下一句", "<p>这是<strong>强调。</strong>下一句</p>")]
    [InlineData("**注意：**请看", "<p><strong>注意：</strong>请看</p>")]
    public void EmphasisWorksNextToCjkPunctuation(string markdown, string html) => Assert.Equal(html, Html(markdown));

    [Theory]
    [InlineData("Revenue rose from $13B to $24B.", "<p>Revenue rose from $13B to $24B.</p>")]
    [InlineData("$a+b$", "<p><span class=\"math\">a+b</span></p>")]
    [InlineData("$$x^2$$", "<p><span class=\"math\">x^2</span></p>")]
    [InlineData(@"$a\$b$", "<p><span class=\"math\">a\\$b</span></p>")]
    [InlineData("$ a$", "<p>$ a$</p>")]
    public void DollarMathFollowsPandoc(string markdown, string html) => Assert.Equal(html, Html(markdown));

    [Fact]
    public void MathBlock() => Assert.Equal("<pre class=\"math\">a\nb</pre>", Html("$$\na\nb\n$$"));

    [Fact]
    public void OptionalSyntaxIsOffByDefaultAsInTheOriginal()
    {
        Assert.Equal("<p>x^2^ H~2~O ==m== [^1]</p>".Replace("~2~", "<del>2</del>"), Html("x^2^ H~2~O ==m== [^1]"));
        var on = MarkdownOptions.Default with { SuperSubScript = true, Highlight = true, InlineDiff = true };
        Assert.Equal("<p>x<sup>2</sup> H<sub>2</sub>O <mark>m</mark> <ins>a</ins><del>b</del></p>", Html("x^2^ H~2~O ==m== {+a+}{-b-}", on));
    }

    [Fact]
    public void Footnotes()
    {
        string html = Html("Text[^a].\n\n[^a]: The *note*\n    second line", MarkdownOptions.Default with { Footnotes = true });
        Assert.Contains("<sup class=\"footnote-ref\"><a href=\"#fn-a\" id=\"fnref-a\">1</a></sup>", html);
        Assert.Contains("<li id=\"fn-a\">\n<p>The <em>note</em>\nsecond line</p>", html);
    }

    [Fact]
    public void Alerts()
    {
        string html = Html("> [!WARNING]\n> careful", MarkdownOptions.Default with { GitHubAlerts = true });
        Assert.Contains("markdown-alert-warning", html);
        Assert.Contains("<p>careful</p>", html);
        Assert.Contains("<blockquote>", Html("> [!WARNING]\n> careful"));
    }

    [Theory]
    [InlineData("---\ntitle: x\n---\n\n# A", BlockKind.FrontMatter)]
    [InlineData("+++\na = 1\n+++\n", BlockKind.FrontMatter)]
    [InlineData("---\ntitle: x\n", BlockKind.ThematicBreak)]
    [InlineData("a\n\n---\nb\n---\n", BlockKind.Paragraph)]
    public void FrontMatterOnlyAtTheStartAndOnlyWhenClosed(string markdown, BlockKind first) =>
        Assert.Equal(first, BlockParser.ParseAll(Rope.From(markdown), MarkdownOptions.Default)[0].Kind);

    [Fact]
    public void EmojiNeedsAKnownNameAndAWordBoundary()
    {
        Assert.Equal("<p>😄 at 10:30:45 :nope:</p>", Html(":smile: at 10:30:45 :nope:"));
    }

    [Fact]
    public void ChinesePunctuationEndsABareUrl() =>
        Assert.Equal("<p>见<a href=\"https://example.com/a\">https://example.com/a</a>。后文</p>", Html("见https://example.com/a。后文"));

    [Theory]
    [InlineData("a\r\n\r\n- b\r\n- c\r\n", "<p>a</p>\n<ul>\n<li>b</li>\n<li>c</li>\n</ul>")]
    [InlineData("```\r\nx\r\n```\r\n", "<pre><code>x\n</code></pre>")]
    public void CarriageReturnsBelongToTheLineTerminator(string markdown, string html) => Assert.Equal(html, Html(markdown));

    [Fact]
    public void Outline()
    {
        var document = new MarkdownDocument(new TextDocument(Rope.From("# 标题 **一**\n\ntext\n\nSetext\n===\n\n## `code` & more\n\n# 标题 一\n")), MarkdownOptions.Default);
        var outline = document.Outline();
        Assert.Equal(["标题 一", "Setext", "code & more", "标题 一"], outline.Select(h => h.Text));
        Assert.Equal([1, 1, 2, 1], outline.Select(h => h.Level));
        Assert.Equal(["标题-一", "setext", "code-more", "标题-一-1"], outline.Select(h => h.Slug));
    }

    [Theory]
    [InlineData("Hello world", 2, 10, 1)]
    [InlineData("你好 world", 3, 7, 1)]
    [InlineData("a\n\nb\nc\n\n\nd", 4, 4, 3)]
    [InlineData("", 0, 0, 0)]
    public void WordCountMatchesTheOriginal(string markdown, int words, int characters, int paragraphs)
    {
        var count = new MarkdownDocument(new TextDocument(Rope.From(markdown)), MarkdownOptions.Default).Count();
        Assert.Equal((words, characters, paragraphs, markdown.Length), (count.Words, count.Characters, count.Paragraphs, count.All));
        Assert.Equal((words, characters, paragraphs), (WordCount.Of(markdown).Words, WordCount.Of(markdown).Characters, WordCount.Of(markdown).Paragraphs));
    }

    [Theory]
    [InlineData("<script>alert(1)</script><b onclick=\"x()\">ok</b>", "<b>ok</b>")]
    [InlineData("<a href=\"java&#10;script:alert(1)\">x</a>", "<a>x</a>")]
    [InlineData("<img src=x onerror=alert(1)>", "<img src=\"x\">")]
    [InlineData("<iframe src=\"https://e.com\"></iframe>text", "text")]
    [InlineData("<div style=\"background:url(http://e.com)\">x</div>", "<div>x</div>")]
    public void SanitizerRemovesActiveContent(string html, string expected) => Assert.Equal(expected, HtmlSanitizer.Sanitize(html));

    [Fact]
    public void ExportDropsScriptLinks() =>
        Assert.Equal("<p><a href=\"\">x</a></p>", HtmlRenderer.Render("[x](javascript:alert(1))", null, new HtmlRenderOptions { Sanitize = true }).Trim());

    [Theory]
    [InlineData("*")]
    [InlineData("_")]
    [InlineData("[")]
    [InlineData("![")]
    [InlineData("`a``")]
    [InlineData("$a ")]
    [InlineData("<a ")]
    [InlineData("**a *b ")]
    [InlineData("~~a ")]
    [InlineData("&")]
    [InlineData("\\")]
    public void PathologicalInlineInputStaysLinear(string unit)
    {
        string text = string.Concat(Enumerable.Repeat(unit, 40_000));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        InlineParser.Parse(text, MarkdownOptions.Default);
        Assert.True(watch.ElapsedMilliseconds < 3000, $"{watch.ElapsedMilliseconds} ms");
    }
}
