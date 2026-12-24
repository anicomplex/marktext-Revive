using System.Text;
using MarkText.Revive.Core.Editing;
using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Tests;

/// <summary>Pandoc's lists, GitLab's quotes and the settings of lists. The cases come from the tests of the original.</summary>
public class ListAndQuoteTests
{
    private static readonly MarkdownOptions s_fancy = MarkdownOptions.Default with { FancyLists = true, MultilineQuotes = true };
    private static readonly EditorSettings s_tight = new() { PreferLooseListItem = false };

    private static string Outline(string markdown, MarkdownOptions options)
    {
        var text = Rope.From(markdown);
        var result = new StringBuilder();
        int start = 0;
        foreach (var top in BlockParser.ParseAll(text, options))
        {
            foreach (var block in top.Children) Add(block, start);
            start += top.Length;
        }
        return result.ToString().Trim();

        void Add(Block block, int origin)
        {
            if (block.Kind == BlockKind.Blank) return;
            if (block.Kind == BlockKind.List) result.Append(block.Ordered ? $"{block.ListStyle}{block.ListDelimiter}{block.ListStart}" : block.ListDelimiter.ToString()).Append('[');
            else if (block.Kind == BlockKind.BlockQuote) result.Append(block.IsFenced ? "fence[" : "quote[");
            else if (block.Kind != BlockKind.ListItem) result.Append(BlockText.Compose(text, origin, block.Lines).Replace("\n", "/"));
            foreach (var child in block.Children) Add(child, origin);
            if (block.Kind is BlockKind.List or BlockKind.BlockQuote) result.Append(']');
            result.Append(' ');
        }
    }

    [Theory]
    [InlineData("I.  x\nII. y\n", "UpperRoman.1[x  y  ]")]
    [InlineData("A.  x\nB.  y\n", "UpperAlpha.1[x  y  ]")]
    [InlineData("(a) x\n(b) y\n", "LowerAlpha(1[x  y  ]")]
    [InlineData("(1) x\n(2) y\n", "Decimal(1[x  y  ]")]
    [InlineData("i) x\nii) y\n", "LowerRoman)1[x  y  ]")]
    [InlineData("III. x\n", "UpperRoman.3[x  ]")]
    [InlineData("V.  x\n", "UpperAlpha.22[x  ]")]
    [InlineData("I. x\n", "I. x")]
    [InlineData("B. Russell won a Nobel Prize\n", "B. Russell won a Nobel Prize")]
    [InlineData("IV.  x\nV. y\n", "UpperRoman.4[x/V. y  ]")]
    [InlineData("aa. x\n", "aa. x")]
    [InlineData("IL. x\n", "IL. x")]
    [InlineData("IIII. x\n", "UpperRoman.4[x  ]")]
    [InlineData("p. 5 x\n", "p. 5 x")]
    [InlineData("p.  5 items\nq. six\n", "LowerAlpha.16[5 items  six  ]")]
    [InlineData("i. a\nii. b\niii. c\niv. d\nv. e\n", "LowerRoman.1[a  b  c  d  e  ]")]
    [InlineData("a. x\ni. y\n", "LowerAlpha.1[x  y  ]")]
    [InlineData("(a) x\n(b) y\na) z\n", "LowerAlpha(1[x  y  ] LowerAlpha)1[z  ]")]
    [InlineData("i. x\nj. y\n", "LowerRoman.1[x  ] LowerAlpha.10[y  ]")]
    [InlineData("I.  x\n1. y\n", "UpperRoman.1[x  ] Decimal.1[y  ]")]
    [InlineData("1. x\na. y\n", "Decimal.1[x  ] LowerAlpha.1[y  ]")]
    [InlineData("- x\nA.  y\n", "-[x  ] UpperAlpha.1[y  ]")]
    [InlineData("para\nA.  x\n", "para/A.  x")]
    [InlineData("para\n\n(a) x\n", "para LowerAlpha(1[x  ]")]
    [InlineData("9)  Ninth\n10)  Tenth\n11)  Eleventh\n       i. subone\n      ii. subtwo\n     iii. subthree\n", "Decimal)9[Ninth  Tenth  Eleventh LowerRoman.1[subone  subtwo  subthree  ]  ]")]
    [InlineData("- x\n  (a) y\n  (b) z\n", "-[x LowerAlpha(1[y  z  ]  ]")]
    [InlineData("- x\n  ii. foo\n", "-[x/ii. foo  ]")]
    [InlineData("#. one\n#. two\n", "Default.1[one  two  ]")]
    [InlineData("#. one\n5. two\n", "Default.1[one  two  ]")]
    [InlineData("3. one\n#. two\n", "Decimal.3[one  two  ]")]
    [InlineData("a) one\n#) two\n", "LowerAlpha)1[one  two  ]")]
    [InlineData("A.  one\n#. two\n", "UpperAlpha.1[one  ] Default.1[two  ]")]
    [InlineData("#. one\nb. two\n", "Default.1[one  ] LowerAlpha.2[two  ]")]
    [InlineData("#.one\n", "#.one")]
    [InlineData("para\n#. one\n", "para/#. one")]
    [InlineData("I.  x\n   A.  y\n", "UpperRoman.1[x  ] UpperAlpha.1[y  ]")]
    [InlineData("I.  Introduction\n    A.  Background\n        1. Early work\n           a. Teaching\n    B.  Research question\nII. Method\n",
        "UpperRoman.1[Introduction UpperAlpha.1[Background Decimal.1[Early work LowerAlpha.1[Teaching  ]  ]  Research question  ]  Method  ]")]
    public void FancyLists(string markdown, string expected) => Assert.Equal(expected, Outline(markdown, s_fancy));

    [Theory]
    [InlineData("#. x\n", "#. x")]
    [InlineData("A.  x\n", "A.  x")]
    [InlineData("1. one\na. two\n", "Decimal.1[one/a. two  ]")]
    public void WithoutTheOptionsNothingChanges(string markdown, string expected) => Assert.Equal(expected, Outline(markdown, MarkdownOptions.Default));

    [Theory]
    [InlineData("(a) one¦", "(a) one\n(b) ¦")]
    [InlineData("I.  a\nII. b¦", "I.  a\nII. b\nIII. ¦")]
    [InlineData("I.  a¦\nII. b\nIII. c\nIV. d", "I.  a\nII. ¦\nIII. b\nIV. c\nV.  d")]
    [InlineData("#. a¦", "#. a\n#. ¦")]
    [InlineData("z. a¦", "z. a\na. ¦")]
    [InlineData("8. a¦\n9. b\n   - c\n   - d", "8. a\n9. ¦\n10. b\n    - c\n    - d")]
    [InlineData("8.  a¦\n9.  b\n    - c", "8.  a\n9.  ¦\n10. b\n    - c")]
    public void EnterContinuesTheNumbers(string before, string after)
    {
        var session = EditingTests.Open(before, s_tight, s_fancy);
        session.Enter();
        Assert.Equal(after, EditingTests.Show(session));
    }

    [Theory]
    [InlineData("I.  a\nII. ¦b", "I.  a\n    A.  ¦b")]
    [InlineData("a. x\nb. ¦y", "a. x\n   a. ¦y")]
    [InlineData("1. x\n2. ¦y", "1. x\n   1. ¦y")]
    public void TabUsesTheMarkerOfTheDepth(string before, string after)
    {
        var session = EditingTests.Open(before, s_tight, s_fancy);
        session.Tab(false);
        Assert.Equal(after, EditingTests.Show(session));
        session.Tab(true);
        Assert.Equal(before.Replace("II. ", "II. "), EditingTests.Show(session));
    }

    [Fact]
    public void FancyListsAreExportedWithTheirNumbers()
    {
        string html = HtmlRenderer.Render("(b) x\n(c) y\n", s_fancy);
        Assert.Contains("<ol type=\"a\" class=\"fancy-list-lower-alpha-parens\" start=\"2\">", html);
    }

    [Theory]
    [InlineData(">>>\nline one\n\nline two\n>>>\n", "fence[line one line two ]")]
    [InlineData(">>>\n- a\n- b\n>>>\nafter", "fence[-[a  b  ] ] after")]
    [InlineData("text\n>>>\na\n>>>", "text fence[a ]")]
    [InlineData(">>>\na", "quote[quote[quote[] ] ] a")]
    [InlineData(">>>\n```\ncode\n>>>\nafter", "fence[code ] after")]
    public void FencedQuotes(string markdown, string expected) => Assert.Equal(expected, Outline(markdown, s_fancy));

    [Theory]
    [InlineData(">>>¦", ">>>\n¦\n>>>")]
    [InlineData(">>>\na¦\n>>>", ">>>\na\n\n¦\n>>>")]
    [InlineData(">>>\na\n\n¦\n>>>\n\nb", ">>>\na\n>>>\n\n¦\n\nb")]
    [InlineData(">>>\na\n\n¦\n>>>", ">>>\na\n>>>\n\n¦")]
    public void EnterInFencedQuotes(string before, string after)
    {
        var session = EditingTests.Open(before, s_tight, s_fancy);
        session.Enter();
        Assert.Equal(after, EditingTests.Show(session));
    }

    [Fact]
    public void AFencedQuoteCanBeTakenAway()
    {
        var session = EditingTests.Open("x\n\n>>>\na\n\n¦b\n>>>\n\ny", s_tight, s_fancy);
        session.ToggleQuote();
        Assert.Equal("x\n\na\n\n¦b\n\ny", EditingTests.Show(session));
    }

    private static string Toggle(string markdown, string task, bool cascades = true)
    {
        var session = EditingTests.Open("¦" + markdown, new EditorSettings { AutoCheck = cascades });
        var (item, origin) = Find();
        session.ToggleTask(origin, item);
        string result = session.Text.ToString();
        Assert.True(session.Undo());
        Assert.Equal(markdown, session.Text.ToString());
        return result;

        (Block, int) Find()
        {
            int start = 0;
            foreach (var top in session.Markdown.Blocks)
            {
                foreach (var block in top.Children.SelectMany(static b => b.Descendants().Prepend(b)))
                    if (block.Kind == BlockKind.ListItem && session.Text.ToString(start + block.Start, 40 > session.Text.Length - start - block.Start ? session.Text.Length - start - block.Start : 40).Split('\n')[0].EndsWith(task)) return (block, start);
                start += top.Length;
            }
            throw new InvalidOperationException(task);
        }
    }

    [Theory]
    [InlineData("- [ ] a\n  - [ ] b\n    - [ ] c\n  - [x] d", "a", "- [x] a\n  - [x] b\n    - [x] c\n  - [x] d")]
    [InlineData("- [x] a\n  - [x] b\n    - [x] c\n  - [x] d", "c", "- [ ] a\n  - [ ] b\n    - [ ] c\n  - [x] d")]
    [InlineData("- [ ] a\n  - [ ] b\n  - [x] d\n- [ ] e", "b", "- [x] a\n  - [x] b\n  - [x] d\n- [ ] e")]
    [InlineData("- [ ] a\n  - [ ] b\n  - [ ] d", "b", "- [ ] a\n  - [x] b\n  - [ ] d")]
    public void TasksFollowEachOther(string before, string task, string after) => Assert.Equal(after, Toggle(before, task));

    [Fact]
    public void TasksAreIndependentByDefault() => Assert.Equal("- [x] a\n  - [ ] b", Toggle("- [ ] a\n  - [ ] b", "a", cascades: false));

    [Theory]
    [InlineData("```\n\n\na\n\nb¦\n\n```\n\nx", "```\na\n\nb¦\n```\n\nx")]
    [InlineData("> ```\n> a\n>\n> ```\n\n¦x", "> ```\n> a\n> ```\n\n¦x")]
    [InlineData("```\n\n¦\n```\n~~~\na\n~~~", "```\n¦```\n~~~\na\n~~~")]
    [InlineData("```\n\nopen¦", "```\n\nopen¦")]
    [InlineData("    a\n\n\n¦b", "    a\n\n\n¦b")]
    public void EmptyLinesAroundCodeCanBeRemoved(string before, string after)
    {
        var session = EditingTests.Open(before);
        string original = session.Text.ToString();
        session.TrimCodeBlocks();
        Assert.Equal(after.Replace("¦", ""), session.Text.ToString());
        session.Undo();
        Assert.Equal(original, session.Text.ToString());
    }

    [Theory]
    [InlineData(1, "- x")]
    [InlineData(3, "-   x")]
    [InlineData(0, "-   x")]
    public void NewListsHaveTheSpaceOfTheSettings(int spaces, string expected)
    {
        var session = EditingTests.Open("¦x", new EditorSettings { ListIndentation = spaces });
        session.ToggleList(ListKind.Bullet);
        Assert.Equal(expected, session.Text.ToString());
    }
}
