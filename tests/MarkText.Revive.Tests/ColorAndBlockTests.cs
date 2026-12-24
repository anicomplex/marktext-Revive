using MarkText.Revive.Core.Editing;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Tests;

public class ColorAndBlockTests
{
    private static void Check(string before, string after, Action<EditorSession> action)
    {
        var session = EditingTests.Open(before);
        string original = session.Text.ToString();
        action(session);
        Assert.Equal(after, session.Text.ToString());
        while (session.Undo()) { }
        Assert.Equal(original, session.Text.ToString());
    }

    [Theory]
    [InlineData("a ¦word¦ b", "red", "a <span style=\"color:red\">word</span> b")]
    [InlineData("a <span style=\"color:red\">¦word¦</span> b", "blue", "a <span style=\"color:blue\">word</span> b")]
    [InlineData("a <span style=\"color:red\">¦word¦</span> b", null, "a word b")]
    [InlineData("¦one\n\ntwo¦", "red", "<span style=\"color:red\">one</span>\n\n<span style=\"color:red\">two</span>")]
    [InlineData("a `¦code¦` b", "red", "a <span style=\"color:red\">`code`</span> b")]
    [InlineData("a ¦¦ b", "red", "a  b")]
    public void TextIsColored(string before, string? color, string after) => Check(before, after, s => s.SetColor(false, color));

    [Theory]
    [InlineData("a `co¦d¦e` b", "a **`code`** b")]
    [InlineData("a $x ¦+¦ y$ b", "a **$x + y$** b")]
    [InlineData("a ¦b `co¦de` c", "a **b `code`** c")]
    public void FormatsStayOutOfCodeAndFormulas(string before, string after) => Check(before, after, static s => s.ToggleFormat(InlineFormat.Strong));

    [Fact]
    public void TextAndBackgroundShareOneTag()
    {
        Check("a <span style=\"color:red\">¦word¦</span> b", "a <span style=\"color:red;background-color:yellow\">word</span> b", static s => s.SetColor(true, "yellow"));
        Check("a <span style=\"color:red;background-color:yellow\">¦word¦</span> b", "a <span style=\"background-color:yellow\">word</span> b", static s => s.SetColor(false, null));
    }

    [Fact]
    public void ColorsArePackedAndCompleted()
    {
        foreach (var color in new InlineColor[] { new("red", null), new(null, "blue"), new("red", "blue"), default }) Assert.Equal(color, InlineColor.Unpack(color.Pack()));
        Assert.Equal("red|blue", new InlineColor("red", null).PackOver("green|blue"));
        Assert.Equal("green|blue", default(InlineColor).PackOver("green|blue"));
    }

    [Theory]
    [InlineData("one\n\ntwo\n\nthree\n", 0, "three", "two\n\none\n\nthree\n")]
    [InlineData("one\n\ntwo\n\nthree\n", 10, "one", "three\n\none\n\ntwo\n")]
    [InlineData("one\n\ntwo\n\nthree\n", 0, "", "two\n\nthree\n\none\n")]
    [InlineData("one\n\n- a\n- b\n\nthree\n", 5, "one", "- a\n- b\n\none\n\nthree\n")]
    [InlineData("one\n\ntwo\n", 0, "two", "one\n\ntwo\n")]
    [InlineData("one\n\ntwo\n", 0, "one", "one\n\ntwo\n")]
    public void BlocksAreMoved(string before, int from, string target, string after) => Check(before + "¦", after, session =>
    {
        string text = session.Text.ToString();
        session.MoveBlock(from, target.Length == 0 ? text.TrimEnd().Length : text.IndexOf(target, StringComparison.Ordinal));
    });

    [Fact]
    public void FootnotesAreFoundAndCreated()
    {
        var session = EditingTests.Open("See[^1] and[^2].¦\n\n[^1]: The note.\n", options: MarkdownOptions.Default with { Footnotes = true });
        var (start, end) = session.FindFootnote("1")!.Value;
        Assert.Equal(" The note.", session.Text.ToString(start, end - start).TrimEnd());
        Assert.Null(session.FindFootnote("2"));
        session.CreateFootnote("2");
        Assert.Equal("See[^1] and[^2].\n\n[^1]: The note.\n\n[^2]: ", session.Text.ToString());
        Assert.Equal(session.Text.Length, session.Caret);
        Assert.NotNull(session.FindFootnote("2"));
    }
}
