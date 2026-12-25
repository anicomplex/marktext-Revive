using MarkText.Revive.Core.Editing;

namespace MarkText.Revive.Tests;

public class PunctuationTests
{
    private static readonly EditorSettings s_smart = new() { SmartPunctuation = true };
    private static readonly EditorSettings s_noPairs = new() { SmartPunctuation = true, AutoPairQuote = false, AutoPairBracket = false, AutoPairMarkdown = false };

    private static string Type(string start, string typed, EditorSettings settings)
    {
        var session = EditingTests.Open(start, settings);
        string before = session.Text.ToString();
        foreach (char c in typed) session.TypeText(c.ToString());
        string after = EditingTests.Show(session);
        while (session.Undo()) { }
        Assert.Equal(before, session.Text.ToString());
        return after;
    }

    [Theory]
    [InlineData("¦", "\"a\" b", "“a” b¦")]
    [InlineData("¦", "it's 'so'", "it’s ‘so’¦")]
    [InlineData("# ¦", "\"a\"", "# “a”¦")]
    [InlineData("¦", "他说\"你好\"了", "他说“你好”了¦")]
    [InlineData("¦", "他说：\"你好。\"", "他说：“你好。”¦")]
    [InlineData("¦", "b **\"a\"**", "b **“a”**¦")]
    [InlineData("¦", "a (\"b\")", "a (“b”)¦")]
    [InlineData("¦", "a--b", "a–b¦")]
    [InlineData("¦", "a---b", "a—b¦")]
    [InlineData("¦", "你好--世界", "你好——世界¦")]
    [InlineData("¦", "你好---世界", "你好——世界¦")]
    [InlineData("¦", "a...", "a…¦")]
    [InlineData("¦", "好...", "好……¦")]
    [InlineData("> - ¦", "a--\"b\"", "> - a–“b”¦")]
    [InlineData("| a |\n|---|\n| ¦ |", "x--\"y\"", "| a |\n|---|\n| x–“y”¦ |")]
    public void TypedSignsBecomeTypographic(string start, string typed, string expected)
    {
        Assert.Equal(expected, Type(start, typed, s_smart));
        Assert.Equal(expected, Type(start, typed, s_noPairs));
    }

    [Theory]
    [InlineData("¦", "x `\"a\" -- ...` b")]
    [InlineData("¦", "[a](b \"c\") d")]
    [InlineData("¦", "x <a href=\"b--c\">")]
    [InlineData("¦", "x <!-- a")]
    [InlineData("¦", "[a]: b \"c\"")]
    [InlineData("¦", "https://a.b/c--d...e")]
    [InlineData("¦", "\\\"a")]
    [InlineData("¦", "---")]
    [InlineData("| a | b |\n¦", "|--")]
    [InlineData("```\n¦\n```", "\"a\"--...")]
    public void SyntaxStaysAsTyped(string start, string typed)
    {
        Assert.Equal(Type(start, typed, new EditorSettings()), Type(start, typed, s_smart));
        Assert.Equal(Type(start, typed, s_noPairs with { SmartPunctuation = false }), Type(start, typed, s_noPairs));
    }

    [Fact]
    public void UndoBringsBackWhatWasTyped()
    {
        var session = EditingTests.Open("¦", s_noPairs);
        foreach (char c in "a--") session.TypeText(c.ToString());
        Assert.Equal("a–¦", EditingTests.Show(session));
        session.Undo();
        Assert.Equal("a--¦", EditingTests.Show(session));
        session.TypeText("b");
        Assert.Equal("a--b¦", EditingTests.Show(session));
    }

    [Fact]
    public void ASelectionGetsCurlyQuotes()
    {
        var session = EditingTests.Open("a ¦b¦ `c`", s_smart);
        session.TypeText("\"");
        Assert.Equal("a “¦b¦” `c`", EditingTests.Show(session));
        session.Select(7, 8);
        session.TypeText("\"");
        Assert.Equal("a “b” `\"c\"`", session.Text.ToString());
    }

    [Fact]
    public void AFormulaStaysAsTyped() => Assert.Equal("x $\"a\"--$ b¦", Type("¦", "x $\"a\"--$ b", s_smart));

    [Fact]
    public void NothingChangesWhenItIsOff() => Assert.Equal("\"a\"--...¦", Type("¦", "\"a\"--...", new EditorSettings()));
}
