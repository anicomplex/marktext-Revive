using MarkText.Revive.Core.Editing;
using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Tests;

public class EditingTests
{
    private static readonly EditorSettings s_tight = new() { PreferLooseListItem = false };

    /// <summary>Opens text in which "¦" marks the caret, or anchor and caret of a selection.</summary>
    internal static EditorSession Open(string marked, EditorSettings? settings = null, MarkdownOptions? options = null)
    {
        int first = marked.IndexOf('¦'), second = marked.IndexOf('¦', first + 1);
        string text = marked.Replace("¦", "");
        var document = new TextDocument(Rope.From(text));
        var session = new EditorSession(new MarkdownDocument(document, options ?? MarkdownOptions.Default), settings);
        session.Select(first, second < 0 ? first : second - 1);
        return session;
    }

    internal static string Show(EditorSession session)
    {
        string text = session.Text.ToString();
        var selection = session.Selection;
        text = text.Insert(selection.End, "¦");
        return selection.IsEmpty ? text : text.Insert(selection.Start, "¦");
    }

    private static void Check(string before, string after, Action<EditorSession> action, EditorSettings? settings = null, MarkdownOptions? options = null)
    {
        var session = Open(before, settings, options);
        string original = session.Text.ToString();
        action(session);
        Assert.Equal(after, Show(session));
        while (session.Undo()) { }
        Assert.Equal(original, session.Text.ToString());
    }

    [Theory]
    [InlineData("one¦", "one\n\n¦")]
    [InlineData("one¦\n\ntwo", "one\n\n¦\n\ntwo")]
    [InlineData("on¦e", "on\n\n¦e")]
    [InlineData("a\n\n¦b", "a\n\n\n\n¦b")]
    [InlineData("# head¦", "# head\n\n¦")]
    [InlineData("# he¦ad", "# he\n\n¦ad")]
    [InlineData("# he¦ad ##", "# he ##\n\n¦ad")]
    [InlineData("# ¦", "¦")]
    [InlineData("head¦\n===", "head\n===\n\n¦")]
    [InlineData("- one¦", "- one\n- ¦")]
    [InlineData("- on¦e\n- two", "- on\n- ¦e\n- two")]
    [InlineData("- one\n\n- two¦", "- one\n\n- two\n\n- ¦")]
    [InlineData("1. one¦\n2. two", "1. one\n2. ¦\n3. two")]
    [InlineData("1. one¦\n1. two", "1. one\n1. ¦\n1. two")]
    [InlineData("- [x] done¦", "- [x] done\n- [ ] ¦")]
    [InlineData("- one\n- ¦", "- one\n\n¦")]
    [InlineData("- ¦", "¦")]
    [InlineData("- one\n  - two\n  - ¦", "- one\n  - two\n\n  ¦")]
    [InlineData("- one\n  - two\n\n  ¦", "- one\n  - two\n- ¦")]
    [InlineData("> quote¦", "> quote\n>\n> ¦")]
    [InlineData("> quote\n>\n> ¦", "> quote\n\n¦")]
    [InlineData("> a\n>\n> ¦\n>\n> b", "> a\n\n¦\n\n> b")]
    [InlineData("```js\nfoo¦\n```", "```js\nfoo\n¦\n```")]
    [InlineData("```\n  foo {¦}\n```", "```\n  foo {\n      ¦\n  }\n```")]
    [InlineData("```js¦\nfoo\n```", "```js\n¦foo\n```")]
    [InlineData("> ```\n> a¦\n> ```", "> ```\n> a\n> ¦\n> ```")]
    [InlineData("|a|b|¦", "| a | b |\n| --- | --- |\n| ¦    |     |")]
    [InlineData("| a¦ | b |\n|---|---|\n| c | d |", "| a | b |\n|---|---|\n| ¦c | d |")]
    [InlineData("| a | b |\n|---|---|\n| c¦ | d |", "| a | b |\n|---|---|\n| c | d |\n\n¦")]
    [InlineData("---¦", "---\n\n¦")]
    public void Enter(string before, string after) => Check(before, after, static s => s.Enter(), s_tight);

    [Fact]
    public void EnterMakesLooseListsByDefault() => Check("- one¦", "- one\n\n- ¦", static s => s.Enter());

    [Theory]
    [InlineData("one¦ two", "one\n¦two")]
    [InlineData("- one¦", "- one\n  ¦")]
    [InlineData("> one¦", "> one\n> ¦")]
    [InlineData("# one¦", "# one<br/>¦")]
    [InlineData("```\na¦\n```", "```\na\n```\n\n¦")]
    [InlineData("| a¦ |\n|---|", "| a<br/>¦ |\n|---|")]
    public void ShiftEnter(string before, string after) => Check(before, after, static s => s.ShiftEnter());

    [Theory]
    [InlineData("one¦", "on¦")]
    [InlineData("👨‍👩‍👧¦", "¦")]
    [InlineData("a\n\n¦b", "a¦b")]
    [InlineData("a\n\n¦", "a¦")]
    [InlineData("a\n\n¦\n\nb", "a¦\n\nb")]
    [InlineData("a\n\n\n\n¦b", "a\n\n¦b")]
    [InlineData("¦# head", "¦head")]
    [InlineData("# head\n\n¦text", "# head¦text")]
    [InlineData("head\n===\n\n¦text", "head¦text\n===")]
    [InlineData("- ¦one", "¦one")]
    [InlineData("- one\n- ¦two", "- one\n\n  ¦two")]
    [InlineData("- one\n\n  ¦two", "- one¦two")]
    [InlineData("- one\n- ¦", "- one\n\n  ¦")]
    [InlineData("- one\n\n  ¦", "- one¦")]
    [InlineData("1. one\n2. ¦two\n3. three", "1. one\n\n   ¦two\n2. three")]
    [InlineData("- [ ] ¦todo", "¦todo")]
    [InlineData("- ¦one\n- two", "¦one\n\n- two")]
    [InlineData("> ¦one", "¦one")]
    [InlineData("> ¦one\n> two", "¦one\ntwo")]
    [InlineData("> ¦one\n>\n> two", "¦one\n\n> two")]
    [InlineData("> one\n>\n> ¦two", "> one¦two")]
    [InlineData("> ¦", "¦")]
    [InlineData("```js\n¦foo\nbar\n```", "¦foo\nbar")]
    [InlineData("```\n¦\n```", "¦")]
    [InlineData("```\na\n¦b\n```", "```\na¦b\n```")]
    [InlineData("```\na\n```\n\n¦b", "```\na¦\n```\n\nb")]
    [InlineData("```\na\n```\n\n¦", "```\na¦\n```")]
    [InlineData("(¦)", "¦")]
    [InlineData("a\n\n---\n\n¦b", "a\n\n¦b")]
    [InlineData("---¦", "--¦")]
    [InlineData("| a | ¦b |\n|---|---|", "| a¦ | b |\n|---|---|")]
    [InlineData("|  ¦ |  |\n|---|---|", "¦")]
    public void Backspace(string before, string after) => Check(before, after, static s => s.Backspace());

    [Theory]
    [InlineData("¦one", "¦ne")]
    [InlineData("a¦\n\nb", "a¦b")]
    [InlineData("a¦\n\n# b", "a¦b")]
    [InlineData("a¦\n\n\n\nb", "a¦\n\nb")]
    [InlineData("- a¦\n- b", "- a¦b")]
    [InlineData("# a¦ ##\n\nb", "# a¦b ##")]
    [InlineData("```\na¦\nb\n```", "```\na¦b\n```")]
    public void Delete(string before, string after) => Check(before, after, static s => s.Delete());

    [Theory]
    [InlineData("a ¦b¦ c", "a ¦ c")]
    [InlineData("one¦\n\ntwo¦", "one¦")]
    [InlineData("he¦llo\n\n> quo¦te", "he¦te")]
    [InlineData("a¦b\n\n```\nco¦de\n```", "a¦\n\n```\nde\n```")]
    [InlineData("```\nco¦de\n```\n\npa¦ra", "```\nco¦\n```\n\nra")]
    [InlineData("```¦js\nco¦de\n```", "```¦\nde\n```")]
    [InlineData("- ¦a\n- b¦\n\nc", "¦\n\nc")]
    [InlineData("| a¦b | c |\n|---|---|\n| d | e¦f |", "| a¦ |  |\n|---|---|\n|  | f |")]
    [InlineData("- on¦e\n- tw¦o", "- on¦o")]
    [InlineData("a\n\n¦b¦\n\nc", "a\n\n¦\n\nc")]
    public void DeleteSelection(string before, string after) => Check(before, after, static s => s.DeleteSelection());

    [Fact]
    public void SelectingEverythingAndDeletingLeavesAnEmptyDocument()
    {
        foreach (string text in new[] { "# a\n\nb\n\n```\nc\n```\n", "| a |\n|---|\n| b |\n", "- a\n- b\n", "```\nx\n```" })
        {
            var session = Open("¦" + text);
            session.SelectAll();
            session.SelectAll();
            session.DeleteSelection();
            Assert.Equal("", session.Text.ToString().Trim());
        }
    }

    [Theory]
    [InlineData("¦", "x", "x¦")]
    [InlineData("a\n\n¦\nb", "x", "a\n\nx¦\n\nb")]
    [InlineData("- ¦", "x", "- x¦")]
    [InlineData("a¦", "(", "a(¦)")]
    [InlineData("a ¦", "*", "a *¦*")]
    [InlineData("¦", "*", "*¦")]
    [InlineData("a ¦b¦", "*", "a *¦b¦*")]
    [InlineData("it¦", "'", "it'¦")]
    [InlineData("``¦", "`", "```¦\n\n```")]
    [InlineData("``¦\n\nnext", "`", "```¦\n\n```\n\nnext")]
    [InlineData("- ``¦", "`", "- ```¦\n  \n  ```")]
    [InlineData("<!-¦", "-", "<!--¦ -->")]
    [InlineData("| a¦ |\n|---|", "|", "| a\\|¦ |\n|---|")]
    [InlineData("```¦\n```", "j", "```j¦\n```")]
    [InlineData("---¦", "x", "---\n\nx¦")]
    [InlineData("$¦\n\nnext", "$", "$$\n¦\n$$\n\nnext")]
    [InlineData("$$\nx$¦\n$$", "$", "$$\nx\n$$\n\n¦")]
    public void Typing(string before, string typed, string after) => Check(before, after, s => s.TypeText(typed));

    [Fact]
    public void TypingAWholeDocumentProducesTheExpectedMarkdown()
    {
        var session = Open("¦", s_tight);
        void Type(string text)
        {
            foreach (char c in text)
            {
                if (c == '\n') session.Enter();
                else session.TypeText(c.ToString());
            }
        }
        Check("p\n\n- one\n- two\n- ¦", "p\n\n- one\n- two\n\n¦", static s => s.Enter(), s_tight);
        Check("p\n\n- one\n- two¦", "p\n\n- one\n- two\n\n¦", static s => { s.Enter(); s.Enter(); }, s_tight);
        Type("- one\ntwo\n");
        Assert.Equal("- one\n- two\n- ¦", Show(session));
        session.Enter();
        Assert.Equal("- one\n- two\n\n¦", Show(session));
        session.SelectAll();
        session.DeleteSelection();
        Assert.Equal("¦", Show(session));
        Type("a **b *c* (d)** ~~e~~ $f$ \"g\" __h__ [i](j)");
        Assert.Equal("a **b *c* (d)** ~~e~~ $f$ \"g\" __h__ [i](j)¦", Show(session));
        session.SelectAll();
        session.DeleteSelection();
        Type("# Title\nSome **bold** and `code`.\n- one\ntwo\n");
        Assert.Equal("# Title\n\nSome **bold** and `code`.\n\n- one\n- two\n- ¦", Show(session));
        Type("\n");
        Assert.Equal("# Title\n\nSome **bold** and `code`.\n\n- one\n- two\n\n¦", Show(session));
        Type("After\n```js\nlet x = (1);\n");
        Assert.Equal("# Title\n\nSome **bold** and `code`.\n\n- one\n- two\n\nAfter\n\n```js\nlet x = (1);\n¦\n```", Show(session));
        string final = session.Text.ToString();
        while (session.Undo()) { }
        Assert.Equal("", session.Text.ToString());
        while (session.Redo()) { }
        Assert.Equal(final, session.Text.ToString());
    }

    [Theory]
    [InlineData("- one\n- ¦two", "- one\n  - ¦two", false)]
    [InlineData("- ¦one", "- ¦one", false)]
    [InlineData("- one\n  - ¦two", "- one\n- ¦two", true)]
    [InlineData("1. one\n2. ¦two\n3. three", "1. one\n   1. ¦two\n2. three", false)]
    [InlineData("1. one\n   - tw¦o\n2. three", "1. one\n2. tw¦o\n3. three", true)]
    [InlineData("- a\n- ¦b\n- c¦", "- a\n  - ¦b\n  - c¦", false)]
    [InlineData("a¦", "a    ¦", false)]
    [InlineData("**a¦**", "**a**¦", false)]
    [InlineData("```\na¦\n```", "```\na    ¦\n```", false)]
    [InlineData("```\n¦a\nb¦\n```", "```\n    ¦a\n    b¦\n```", false)]
    [InlineData("```\n    a¦\n```", "```\na¦\n```", true)]
    [InlineData("```html\ndiv.x¦\n```", "```html\n<div class=\"x\">¦</div>\n```", false)]
    [InlineData("| a¦ | b |\n|---|---|", "| a | ¦b |\n|---|---|", false)]
    [InlineData("| a | b¦ |\n|---|---|", "| ¦a | b |\n|---|---|", true)]
    public void Tab(string before, string after, bool shift) => Check(before, after, s => s.Tab(shift), s_tight);

    [Theory]
    [InlineData("a ¦b¦ c", "a **¦b¦** c", InlineFormat.Strong)]
    [InlineData("a **¦b¦** c", "a ¦b¦ c", InlineFormat.Strong)]
    [InlineData("a **b¦b** c", "a b¦b c", InlineFormat.Strong)]
    [InlineData("a ¦", "a **¦**", InlineFormat.Strong)]
    [InlineData("¦a b ¦", "*¦a b¦* ", InlineFormat.Emphasis)]
    [InlineData("a ¦b¦", "a <u>¦b¦</u>", InlineFormat.Underline)]
    [InlineData("a <u>¦b¦</u>", "a ¦b¦", InlineFormat.Underline)]
    [InlineData("¦a **b** c¦", "**¦a b c¦**", InlineFormat.Strong)]
    [InlineData("¦one\n\ntwo¦", "~~¦one~~\n\n~~two¦~~", InlineFormat.Strike)]
    [InlineData("# ¦head¦", "# *¦head¦*", InlineFormat.Emphasis)]
    [InlineData("a ¦b *c¦ d*", "a **¦b *c¦ d***", InlineFormat.Strong)]
    public void Formats(string before, string after, InlineFormat format) => Check(before, after, s => s.ToggleFormat(format));

    [Fact]
    public void ClearFormat() => Check("¦a **b** `c` [d](e)¦", "¦a b c d¦", static s => s.ClearFormats());

    [Theory]
    [InlineData("a ¦b¦", "a [b](¦)")]
    [InlineData("a [b¦](c)", "a b¦")]
    [InlineData("¦https://x.org¦", "[¦](https://x.org)")]
    public void Links(string before, string after) => Check(before, after, static s => s.ToggleLink());

    [Theory]
    [InlineData("te¦xt", "## te¦xt", 2)]
    [InlineData("# te¦xt", "## te¦xt", 2)]
    [InlineData("## te¦xt", "te¦xt", 2)]
    [InlineData("te¦xt\n===", "te¦xt\n---", 2)]
    [InlineData("te¦xt\n===", "### te¦xt", 3)]
    [InlineData("a\nb¦", "# a b¦", 1)]
    [InlineData("¦", "# ¦", 1)]
    public void Headings(string before, string after, int level) => Check(before, after, s => s.SetHeading(level));

    [Theory]
    [InlineData("one¦", "- one¦", ListKind.Bullet)]
    [InlineData("- one¦", "one¦", ListKind.Bullet)]
    [InlineData("- one¦\n- two", "1. one¦\n2. two", ListKind.Ordered)]
    [InlineData("- one\n- two¦", "- [ ] one\n- [ ] two¦", ListKind.Task)]
    [InlineData("- [x] one¦", "- one¦", ListKind.Bullet)]
    [InlineData("¦a\n\nb¦", "1. ¦a\n2. b¦", ListKind.Ordered)]
    [InlineData("a\nb¦", "- a\n  b¦", ListKind.Bullet)]
    [InlineData("1. a\n   b\n2. c¦", "- a\n  b\n- c¦", ListKind.Bullet)]
    [InlineData("- a\n- b¦", "a\n\nb¦", ListKind.Bullet)]
    [InlineData("¦", "- ¦", ListKind.Bullet)]
    public void Lists(string before, string after, ListKind kind) => Check(before, after, s => s.ToggleList(kind), s_tight);

    [Fact]
    public void LooseLists()
    {
        Check("- a¦\n- b", "- a¦\n\n- b", static s => s.ToggleLoose());
        Check("- a¦\n\n- b", "- a¦\n- b", static s => s.ToggleLoose());
    }

    [Fact]
    public void Quotes()
    {
        Check("one\ntwo¦", "> one\n> two¦", static s => s.ToggleQuote());
        Check("> one\n> two¦\n>\n> three", "one\ntwo¦\n\nthree", static s => s.ToggleQuote());
        var alerts = MarkdownOptions.Default with { GitHubAlerts = true };
        Check("one¦", "> [!TIP]\n> one¦", static s => s.SetAlert("TIP"), options: alerts);
        Check("> [!TIP]\n> one¦", "> [!NOTE]\n> one¦", static s => s.SetAlert("NOTE"), options: alerts);
        Check("> [!TIP]\n> one¦", "> one¦", static s => s.SetAlert(null), options: alerts);
    }

    [Fact]
    public void BlocksAreInsertedAndRemoved()
    {
        Check("a¦\n\nb", "a\n\n---\n\n¦b", static s => s.InsertRule());
        Check("a¦", "a\n\n---\n\n¦", static s => s.InsertRule());
        Check("co¦de", "```¦\ncode\n```", static s => s.ToggleCodeBlock());
        Check("```\nco¦de\n```", "¦code", static s => s.ToggleCodeBlock());
        Check("¦", "$$\n¦\n$$", static s => s.ToggleMathBlock());
        Check("¦", "```mermaid\n¦\n```", static s => s.InsertDiagram("mermaid"));
        Check("a¦", "---\n¦\n---\n\na", static s => s.InsertFrontMatter());
        Check("a¦\n\nb", "a\n\na¦\n\nb", static s => s.DuplicateBlock());
        Check("a\n\nb¦\n\nc", "a\n\n¦c", static s => s.DeleteBlock());
        Check("a\n\nb¦", "a¦", static s => s.DeleteBlock());
        Check("a¦\n\nb", "a\n\n¦\n\nb", static s => s.NewParagraph());
        Check("¦", "| ¦    |     |\n| --- | --- |\n|     |     |", static s => s.InsertTable(2, 2));
    }

    [Fact]
    public void Tables()
    {
        const string table = "| a¦ | b |\n|---|:-:|\n| c | d |";
        Check(table, "| a   | b   |\n| --- | :-: |\n| ¦    |     |\n| c   | d   |", static s => s.InsertTableRow(TablePlace.After));
        Check(table, "| a   | ¦    | b   |\n| --- | --- | :-: |\n| c   |     | d   |", static s => s.InsertTableColumn(TablePlace.After));
        Check(table, "| ¦b   |\n| :-: |\n| d   |", static s => s.RemoveTableColumn());
        Check(table, "| ¦a   | b   |\n| --: | :-: |\n| c   | d   |", static s => s.AlignTableColumn(ColumnAlignment.Right));
        Check(table, "¦", static s => s.DeleteTable());
        Check(table, "| b   | ¦a   |\n| :-: | --- |\n| d   | c   |", static s => s.MoveTableColumn(0, 1));
    }

    [Theory]
    [InlineData("ab¦cd", "x\ny", "abx\ny¦cd")]
    [InlineData("- ¦", "x\ny", "- x\n  y¦")]
    [InlineData("> a¦", "b\n\nc", "> ab\n> \n> c¦")]
    [InlineData("| a¦ |\n|---|", "x|y\nz", "| ax\\|y<br/>z¦ |\n|---|")]
    [InlineData("```\n¦\n```", "a\n```\nb", "````\na\n```\nb¦\n````")]
    [InlineData("a¦", "```\nx\n```\n", "a\n\n```\nx¦\n```")]
    [InlineData("¦", "a\r\nb\r\n", "a\nb¦")]
    public void Paste(string before, string pasted, string after) => Check(before, after, s => s.Paste(pasted));

    [Fact]
    public void ArrowsMoveThroughWhatTheReaderSees()
    {
        var session = Open("¦a **b** &amp; c\n\n> x\n\n```\ny\n```");
        var seen = new List<int>();
        int last = -1;
        while (session.Caret != last)
        {
            last = session.Caret;
            seen.Add(last);
            session.MoveHorizontally(1, false, false);
        }
        var back = new List<int>();
        last = -1;
        while (session.Caret != last)
        {
            last = session.Caret;
            back.Add(last);
            session.MoveHorizontally(-1, false, false);
        }
        Assert.Equal(0, back[^1]);
        Assert.Equal(seen[^1], back[0]);
        string text = session.Text.ToString();
        Assert.Contains(text.IndexOf("x", StringComparison.Ordinal), seen);
        Assert.Contains(text.IndexOf("y", StringComparison.Ordinal), seen);
        Assert.DoesNotContain(text.IndexOf("> x", StringComparison.Ordinal), seen);
    }

    [Fact]
    public void MarkersAppearOnlyAroundTheCaret()
    {
        const string text = "a **b** [c](d) :smile:";
        var session = Open("¦" + text);
        var unit = session.Locate(0);
        string Display(int caret) => session.Project(unit, unit.TextIn(session.Text), caret, -1).Display;
        Assert.Equal("a b c 😄", Display(-1));
        Assert.Equal("a **b** c 😄", Display(3));
        Assert.Equal("a b [c](d) 😄", Display(9));
        Assert.Equal("a b c :smile:", Display(17));
    }

    public static TheoryData<int> Seeds => [.. Enumerable.Range(1, int.TryParse(Environment.GetEnvironmentVariable("FUZZ_SEEDS"), out int n) ? n : 12)];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void RandomCommandsKeepEveryInvariant(int seed)
    {
        var random = new Random(seed);
        string[] fragments =
        [
            "# Title", "Plain **bold** *it* `code` text", "- a\n- b\n  - c\n- d", "1. x\n2. y\n\n3. z", "> q\n> r\n>\n> s", "> - n\n>   m",
            "```js\nlet a = 1;\n\n  b();\n```", "| a | b |\n|---|---|\n| c | d |", "$$\nx^2\n$$", "---", "Setext\n===", "- [ ] t\n- [x] u",
            "    indented\n    code", "<div>\nhtml\n</div>", "[l]: http://x", "line one\nline two  \nline three", "", "中文段落，**重点**内容。", "- > deep\n  > quote",
        ];
        string[] typed = ["a", " ", "*", "`", "-", "#", ">", "|", "1", ".", "中", "[", "]", "(", ")", "$", "\"", "~", "<", "x\ny", "- p\n- q\n", "\n\n"];
        for (int round = 0; round < 40; round++)
        {
            string text = string.Join("\n\n", Enumerable.Range(0, random.Next(1, 7)).Select(_ => fragments[random.Next(fragments.Length)]));
            if (random.Next(3) == 0) text += "\n";
            var session = Open("¦" + text, random.Next(2) == 0 ? s_tight : null);
            var log = new List<string>();
            for (int step = 0; step < 40; step++)
            {
                int length = session.Text.Length;
                int command = random.Next(26);
                string before = Show(session);
                try
                {
                    switch (command)
                    {
                        case 0 or 1 or 2: session.MoveTo(random.Next(length + 1)); break;
                        case 3: session.Select(random.Next(length + 1), random.Next(length + 1)); break;
                        case 4 or 5 or 6 or 7: session.TypeText(typed[random.Next(typed.Length)]); break;
                        case 8 or 9 or 10: session.Enter(); break;
                        case 11 or 12 or 13: session.Backspace(random.Next(4) == 0); break;
                        case 14: session.Delete(); break;
                        case 15: session.Tab(random.Next(2) == 0); break;
                        case 16: session.ShiftEnter(); break;
                        case 17: session.ToggleFormat((InlineFormat)(1 << random.Next(9))); break;
                        case 18: session.SetHeading(random.Next(1, 7)); break;
                        case 19: session.ToggleList((ListKind)random.Next(3)); break;
                        case 20: session.ToggleQuote(); break;
                        case 21: session.ToggleCodeBlock(); break;
                        case 22: session.ToggleLoose(); break;
                        case 23: if (random.Next(2) == 0) session.InsertTableRow(TablePlace.After); else session.RemoveTableColumn(); break;
                        case 24: session.DuplicateBlock(); break;
                        case 25: session.MoveHorizontally(random.Next(2) * 2 - 1, random.Next(2) == 0, random.Next(2) == 0); break;
                    }
                }
                catch (Exception e)
                {
                    throw new Xunit.Sdk.XunitException($"command {command} on\n{before}\n{e}");
                }
                string now = session.Text.ToString();
                Assert.InRange(session.Caret, 0, now.Length);
                Assert.Equal(session.Caret, session.Normalize(session.Caret));
                var full = BlockParser.ParseAll(session.Text, session.Markdown.Options);
                Assert.Equal(full.Select(static b => b.Length).DefaultIfEmpty(0), session.Markdown.Blocks.Select(static b => b.Length));
                if (now.Length > 20_000) break;
            }
            while (session.Undo()) { }
            Assert.Equal(text, session.Text.ToString());
        }
    }

    [Fact]
    public void ContentsStandForTheHeadings()
    {
        Check("a¦\n\nb", "a\n\n[TOC]\n\n¦b", static s => s.InsertContents());
        Check("¦", "[TOC]\n\n¦", static s => s.InsertContents());
        foreach (var (text, isContents) in ((string, bool)[])[("[TOC]", true), ("[toc]  ", true), ("> [TOC]", true), ("[TOC] a", false), ("[TOC\n]", false), ("# [TOC]", false), ("[TOCS]", false)])
        {
            var session = Open(text + "¦");
            Assert.Equal(isContents, session.UnitsOf(0).Any(static u => u.Kind == UnitKind.Preview));
        }
    }
}
