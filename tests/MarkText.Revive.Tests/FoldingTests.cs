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

    private static void Toggle(EditorSession session, string heading)
    {
        var unit = session.Locate(session.Text.ToString().IndexOf(heading, StringComparison.Ordinal));
        session.ToggleFold(unit.Block, unit.Unit.Leaf);
    }

    /// <summary>The first words of all units that are not blank and can be seen.</summary>
    private static string ShownUnits(EditorSession session)
    {
        var shown = new List<string>();
        for (int i = 0; i < session.Markdown.Blocks.Count; i++)
        {
            if (session.IsHidden(i)) continue;
            foreach (var unit in session.UnitsOf(i))
                if (!unit.IsHidden && unit.End > unit.Start) shown.Add(session.Text.ToString(session.Markdown.StartOf(i) + unit.Start, unit.End - unit.Start).Trim('#', ' '));
        }
        return string.Join("|", shown);
    }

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

    private const string Nested = "> # A\n>\n> a1\n>\n> ## B\n>\n> - b1\n> - b2\n>\n> # C\n>\n> c1\n\n- # D\n\n  d1\n\n  - ## E\n\n    e1\n- f\n\n¦end";

    [Fact]
    public void AHeadingInAQuoteOrAnItemHidesWhatFollowsItThere()
    {
        var session = EditingTests.Open(Nested);
        Assert.Equal("A|a1|B|b1|b2|C|c1|D|d1|E|e1|f|end", ShownUnits(session));
        Toggle(session, "## B");
        Assert.Equal("A|a1|B|C|c1|D|d1|E|e1|f|end", ShownUnits(session));
        Toggle(session, "# A");
        Assert.Equal("A|C|c1|D|d1|E|e1|f|end", ShownUnits(session));
        Toggle(session, "# C");
        Toggle(session, "## E");
        Assert.Equal("A|C|D|d1|E|f|end", ShownUnits(session));
        Toggle(session, "# D");
        Assert.Equal("A|C|D|f|end", ShownUnits(session));
        Toggle(session, "# A");
        Assert.Equal("A|a1|B|C|D|f|end", ShownUnits(session));
        session.SourceMode = true;
        Assert.Contains("> - b1", ShownUnits(session));
        session.SourceMode = false;
        Assert.Equal("A|a1|B|C|D|f|end", ShownUnits(session));
        session.UnfoldAll();
        Assert.Equal("A|a1|B|b1|b2|C|c1|D|d1|E|e1|f|end", ShownUnits(session));
        Assert.Equal(Nested.Replace("¦", ""), session.Text.ToString());
    }

    [Fact]
    public void TheCaretSkipsAndOpensHiddenPartsOfAQuote()
    {
        var session = EditingTests.Open(Nested.Replace("¦", "").Replace("## B", "## B¦"));
        Toggle(session, "## B");
        session.MoveHorizontally(1, false, false);
        Assert.Equal(session.Text.ToString().IndexOf("# C", StringComparison.Ordinal), session.Caret);
        session.MoveHorizontally(-1, false, false);
        Assert.Equal(session.Text.ToString().IndexOf("## B", StringComparison.Ordinal) + 4, session.Caret);
        Toggle(session, "# A");
        Assert.Equal(session.Text.ToString().IndexOf("# A", StringComparison.Ordinal) + 3, session.Caret);
        session.MoveTo(session.Text.ToString().IndexOf("b2", StringComparison.Ordinal));
        Assert.Equal("A|a1|B|b1|b2|C|c1|D|d1|E|e1|f|end", ShownUnits(session));
    }

    [Fact]
    public void AnEditedHeadingInAQuoteStaysFolded()
    {
        var session = EditingTests.Open(Nested.Replace("¦", "").Replace("## B", "## B¦"));
        Toggle(session, "## B");
        Toggle(session, "# D");
        session.TypeText("x");
        Assert.Equal("A|a1|Bx|C|c1|D|f|end", ShownUnits(session));
        session.ReplaceRange(0, 0, "top\n\n");
        Assert.Equal("top|A|a1|Bx|C|c1|D|f|end", ShownUnits(session));
        session.MoveTo(session.Text.ToString().IndexOf("Bx", StringComparison.Ordinal) + 2);
        session.Enter();
        Assert.StartsWith("top|A|a1|Bx|b1|b2|C", ShownUnits(session));
    }
}
