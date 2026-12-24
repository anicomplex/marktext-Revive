using MarkText.Revive.Core.Editing;

namespace MarkText.Revive.Tests;

public class FoldingTests
{
    private const string Text = "# A¦\n\na1\n\n## B\n\nb1\n\n## C\n\nc1\n\n# D\n\nd1";

    private static string Shown(EditorSession session)
    {
        var shown = new List<string>();
        for (int i = 0; i < session.Markdown.Blocks.Count; i++)
        {
            int start = session.Markdown.StartOf(i);
            string text = session.Text.ToString(start, session.Markdown.Blocks[i].Length).Trim();
            if (!session.IsHidden(i) && text.Length > 0) shown.Add(text);
        }
        return string.Join("|", shown);
    }

    private static void Toggle(EditorSession session, string heading) => session.ToggleFold(session.Markdown.IndexOf(session.Text.ToString().IndexOf(heading, StringComparison.Ordinal)));

    [Fact]
    public void ASectionReachesToTheNextHeadingOfItsLevel()
    {
        var session = EditingTests.Open(Text);
        Toggle(session, "## B");
        Assert.Equal("# A|a1|## B|## C|c1|# D|d1", Shown(session));
        Toggle(session, "# A");
        Assert.Equal("# A|# D|d1", Shown(session));
        Toggle(session, "# A");
        Assert.Equal("# A|a1|## B|## C|c1|# D|d1", Shown(session));
        session.SourceMode = true;
        Assert.False(session.IsHidden(session.Markdown.IndexOf(session.Text.ToString().IndexOf("b1", StringComparison.Ordinal))));
        session.SourceMode = false;
        session.UnfoldAll();
        Assert.Equal("# A|a1|## B|b1|## C|c1|# D|d1", Shown(session));
    }

    [Fact]
    public void TheCaretSkipsWhatIsHidden()
    {
        var session = EditingTests.Open(Text);
        Toggle(session, "# A");
        session.MoveHorizontally(1, false, false);
        Assert.Equal(Text.Replace("¦", "").Replace("# D", "¦# D"), EditingTests.Show(session));
        session.MoveHorizontally(-1, false, false);
        Assert.Equal(Text, EditingTests.Show(session).Replace("¦# A", "# A"));
    }

    [Fact]
    public void ACaretInHiddenTextOpensOnlyTheSectionsAroundIt()
    {
        var session = EditingTests.Open(Text);
        Toggle(session, "## B");
        Toggle(session, "## C");
        Toggle(session, "# D");
        Toggle(session, "# A");
        int target = session.Text.ToString().IndexOf("c1", StringComparison.Ordinal);
        session.Select(target, target + 2);
        Assert.Equal("# A|a1|## B|## C|c1|# D", Shown(session));
    }

    [Fact]
    public void FoldingMovesTheCaretToTheHeading()
    {
        var session = EditingTests.Open(Text.Replace("¦", "").Replace("b1", "b¦1"));
        Toggle(session, "## B");
        Assert.Equal(Text.Replace("¦", "").Replace("## B", "## B¦"), EditingTests.Show(session));
        Assert.Equal("# A|a1|## B|## C|c1|# D|d1", Shown(session));
    }

    [Fact]
    public void AnEditedHeadingStaysFolded()
    {
        var session = EditingTests.Open(Text);
        Toggle(session, "# A");
        session.TypeText("x");
        Assert.Equal("# Ax|# D|d1", Shown(session));
        session.Undo();
        Assert.Equal("# A|# D|d1", Shown(session));
        // A change above moves the section, a change of its level ends it.
        session.ReplaceRange(0, 0, "top\n\n");
        Assert.Equal("top|# A|# D|d1", Shown(session));
        session.ReplaceRange(5, 6, "");
        Assert.Equal("top|A|a1|## B|b1|## C|c1|# D|d1".Replace("|A|", "| A|").Replace(" A", "A"), Shown(session));
    }

    [Theory]
    [InlineData("# A¦", "# A\n\na1\n\n## B\n\nb1\n\n## C\n\nc1\n\n# ¦\n\n# D\n\nd1")]
    [InlineData("# ¦A", "\n\n# ¦A\n\na1\n\n## B\n\nb1\n\n## C\n\nc1\n\n# D\n\nd1")]
    public void EnterInAFoldedHeadingKeepsItsSection(string heading, string after)
    {
        var session = EditingTests.Open(Text.Replace("# A¦", heading));
        Toggle(session, "# A");
        session.Enter();
        Assert.Equal(after, EditingTests.Show(session));
        Assert.DoesNotContain("a1", Shown(session));
        session.Undo();
        Assert.Equal(Text.Replace("¦", ""), session.Text.ToString());
    }

    [Fact]
    public void EnterInTheLastFoldedHeadingAddsOneBehindItsSection()
    {
        var session = EditingTests.Open(Text.Replace("¦", "").Replace("# D", "# D¦E"));
        Toggle(session, "# D");
        session.Enter();
        Assert.Equal(Text.Replace("¦", "") + "\n\n# ¦E", EditingTests.Show(session));
    }

    [Fact]
    public void SelectingEverythingOpensNothing()
    {
        var session = EditingTests.Open(Text);
        Toggle(session, "# D");
        session.SelectAll();
        Assert.Equal("# A|a1|## B|b1|## C|c1|# D", Shown(session));
        Assert.Equal(session.Text.Length, session.Selection.Length);
    }
}
