using System.IO;
using System.Windows;
using System.Windows.Input;
using MarkText.Revive.Core.Editing;
using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Text;
using MarkText.Revive.Editor;

namespace MarkText.Revive.UiTests;

internal static class EditorTests
{
    private const string Sample = "# Title\n\nSome **bold** text and `code`.\n\n- one\n- two\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n```js\nlet x = 1\nlet y = 2\n```\n\nThe end.\n";

    [UiTest]
    private static void TypingReachesTheDocument()
    {
        using var bench = new Bench("");
        bench.Type("# Hello\nWorld **bold** 汉字");
        Check.Equal("# Hello\n\nWorld **bold** 汉字¦", bench.Marked.TrimEnd('\n'), "text");
        Check.That(bench.View.CaretBounds(bench.Session.Caret) is { Height: > 10 }, "no caret on screen");
    }

    [UiTest]
    private static void ArrowKeysVisitEveryBlockAndComeBack()
    {
        using var bench = new Bench(Sample);
        bench.View.Execute(static s => s.MoveTo(0));
        var down = new List<int>();
        for (int i = 0; i < 12; i++)
        {
            down.Add(bench.Session.Caret);
            bench.Press(Key.Down);
        }
        Check.That(down.Distinct().Count() >= 10, "caret stuck at " + string.Join(",", down));
        Check.That(bench.Session.Caret > bench.Text.IndexOf("The end", StringComparison.Ordinal) - 1, "did not reach the end: " + bench.Marked);
        bench.Press(Key.Up, times: 14);
        Check.That(bench.Session.Caret <= 7, "did not return to the title: " + bench.Marked);
    }

    [UiTest]
    private static void EmojiHaveColorsAndActAsOneCharacter()
    {
        const string Family = "👨‍👩‍👧";
        using var bench = new Bench($"ab😀cd {Family} ❤️ 1️⃣ 👍🏽 :tada: x\n");
        bench.Shot("emoji");
        foreach (string emoji in (string[])["😀", Family, "👍🏽"])
        {
            var glyph = Editor.ColorEmoji.Get(emoji, 16, 2, System.Windows.Media.Colors.Black) ?? throw new CheckFailedException(emoji + " was not painted");
            int stride = glyph.Picture.PixelWidth * 4, colored = 0;
            byte[] pixels = new byte[stride * glyph.Picture.PixelHeight];
            glyph.Picture.CopyPixels(pixels, stride, 0);
            for (int i = 0; i < pixels.Length; i += 4) if (Math.Abs(pixels[i] - pixels[i + 2]) > 40) colored++;
            Check.That(colored > 50, $"{emoji} has {colored} colored pixels of {pixels.Length / 4}");
            // Not every font joins the family into one sign.
            Check.That(glyph.Advance is > 14 and < 80, $"{emoji} is {glyph.Advance} wide");
        }
        bench.View.Execute(static s => s.MoveTo(0));
        var stops = new List<int>();
        for (int i = 0; i < 8; i++)
        {
            stops.Add(bench.Session.Caret);
            bench.Press(Key.Right);
        }
        Check.Equal("0,1,2,4,5,6,7,15", string.Join(",", stops), "stops of the caret");
        double left = bench.View.CaretBounds(2)!.Value.X, right = bench.View.CaretBounds(4)!.Value.X;
        Check.That(right - left is > 14 and < 40, $"the emoji takes {right - left}");
    }

    [UiTest]
    private static void ScreenReadersCanReadAndMoveThroughTheText()
    {
        using var bench = new Bench("# Title\n\n" + string.Join(' ', Enumerable.Repeat("word", 60)) + "\n\nlast 😀 line\n");
        var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(bench.View);
        var text = (System.Windows.Automation.Provider.ITextProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Text)!;
        Check.Equal(bench.Text, text.DocumentRange.GetText(-1), "text of the document");
        bench.View.Execute(static s => s.Select(2, 7));
        Check.Equal("Title", text.GetSelection()[0].GetText(-1), "selected text");
        Check.That(text.GetSelection()[0].GetBoundingRectangles() is [_, _, > 20, > 10], "no place for the selection");

        // Reading line after line gives the whole text once.
        var line = text.DocumentRange.Clone();
        line.ExpandToEnclosingUnit(System.Windows.Automation.Text.TextUnit.Line);
        var lines = new List<string> { line.GetText(-1) };
        while (lines.Count < 50 && line.Move(System.Windows.Automation.Text.TextUnit.Line, 1) == 1) lines.Add(line.GetText(-1));
        Check.Equal(bench.Text, string.Concat(lines), "text of all lines");
        Check.That(lines.Count is > 5 and < 20, $"{lines.Count} lines");

        var found = text.DocumentRange.FindText("last", false, false)!;
        found.Move(System.Windows.Automation.Text.TextUnit.Word, 2);
        Check.Equal("😀", found.GetText(-1).Trim(), "second word");
        found.Select();
        Check.Equal("😀", bench.Session.SelectedText.Trim(), "text selected by the reader");
        found.Move(System.Windows.Automation.Text.TextUnit.Character, 1);
        Check.Equal(" ", found.GetText(-1), "next character");
    }

    [UiTest]
    private static void HomeAndEndWorkOnWrappedLines()
    {
        using var bench = new Bench(string.Join(' ', Enumerable.Repeat("word", 80)) + "\n");
        bench.View.Execute(static s => s.MoveTo(0));
        double top = bench.View.CaretBounds(0)!.Value.Y;
        bench.Press(Key.End);
        int end = bench.Session.Caret;
        Check.That(end is > 20 and < 200, $"End went to {end}");
        Check.Near(top, CaretY(bench), 1, "caret line after End");
        bench.Press(Key.Down);
        Check.That(CaretY(bench) > top + 10, "Down did not change the line");
        bench.Press(Key.Home);
        Check.That(bench.Session.Caret > 20, "Home left the wrapped line");
    }

    private static double CaretY(Bench bench)
    {
        // The visual itself is what the user sees.
        var visual = bench.View.CaretPosition;
        return visual.Y;
    }

    [UiTest]
    private static void ClicksHitTheCharacterUnderTheMouse()
    {
        using var bench = new Bench(Sample);
        foreach (string word in (string[])["Title", "bold", "code", "two", "2 |", "let y", "end"])
        {
            int offset = bench.Text.IndexOf(word, StringComparison.Ordinal);
            if (bench.View.CaretBounds(offset) is not { } bounds) throw new CheckFailedException($"{word} is not visible");
            var (hit, _) = bench.View.HitTest(new Point(bounds.X + 2, bounds.Y + bounds.Height / 2));
            Check.That(Math.Abs(hit - offset) <= 2 && hit >= offset - 2, $"{word}: expected {offset}, got {hit}");
        }
    }

    [UiTest]
    private static void ScrollingAndEditingAtTheEndKeepTheCaretVisible()
    {
        using var bench = new Bench(string.Concat(Enumerable.Range(0, 2000).Select(static i => $"Paragraph number {i} with some text.\n\n")));
        bench.Press(Key.End, control: true);
        Check.That(bench.View.CaretBounds(bench.Session.Caret) is { } b && b.Y > 0 && b.Bottom <= bench.View.ActualHeight, "caret is off screen");
        double bottom = bench.View.VerticalOffset;
        Check.Near(bench.View.ExtentHeight - bench.View.ActualHeight, bottom, 40, "offset at the end");
        bench.View.ScrollBy(-3000);
        bench.Settle();
        Check.Near(bottom - 3000, bench.View.VerticalOffset, 60, "offset after scrolling up");
        bench.View.ScrollTo(0);
        bench.Settle();
        Check.Near(0, bench.View.VerticalOffset, 1, "offset at the top");
        bench.Type("x");
        Check.That(bench.View.VerticalOffset > 1000, "typing did not bring the caret back");
    }

    [UiTest]
    private static void ScrollingUpThroughUnmeasuredTextDoesNotJump()
    {
        using var bench = new Bench(string.Concat(Enumerable.Range(0, 300).Select(static i => $"## Heading {i}\n\n{new string('x', i * 7 % 900)} text\n\n- a\n- b\n\n")));
        bench.View.ScrollTo(bench.View.ExtentHeight / 2);
        bench.Settle();
        for (int i = 0; i < 100; i++)
        {
            var before = bench.View.PlacedUnits.ToDictionary(static p => p.Unit, static p => p.Y);
            bench.View.ScrollBy(-37);
            bench.Settle();
            foreach (var placed in bench.View.PlacedUnits)
                if (before.TryGetValue(placed.Unit, out double y)) Check.Near(y + 37, placed.Y, 0.6, $"step {i}, {placed.Unit}");
        }
    }

    [UiTest]
    private static void ACompositionIsShownInlineWithoutTouchingTheDocument()
    {
        using var bench = new Bench("你好 world\n");
        bench.View.Execute(static s => s.MoveTo(2));
        double before = bench.View.CaretBounds(2)!.Value.X;
        bench.View.SimulateComposition("ni'hao", 6);
        bench.Settle();
        Check.Equal("你好 world\n", bench.Text, "text while composing");
        Check.That(bench.View.CaretBounds(2)!.Value.X > before + 20, "the caret does not follow the composition");
        bench.Shot("composition");
        bench.View.SimulateComposition(null);
        bench.Type("你好");
        Check.Equal("你好你好¦ world\n", bench.Marked, "text after committing");
        Check.Near(before * 1.0, bench.View.CaretBounds(2)!.Value.X, 0.5, "caret after the composition");
    }

    [UiTest]
    private static void SelectionsCoverSeveralBlocks()
    {
        using var bench = new Bench(Sample);
        bench.View.Execute(static s => s.MoveTo(2));
        bench.Press(Key.Down, shift: true, times: 3);
        Check.That(bench.Session.Selection.Length > 20, bench.Marked);
        bench.Shot("selection");
        bench.Press(Key.Delete);
        Check.That(bench.Text.StartsWith("# ", StringComparison.Ordinal) && !bench.Text.Contains("bold"), bench.Text);
        bench.View.Execute(static s => s.Undo());
        Check.Equal(Sample, bench.Text, "text after undo");
    }

    [UiTest]
    private static void AMillionCharactersCanBePastedAndEdited()
    {
        using var bench = new Bench("start\n\n");
        string block = "## 标题 heading\n\nSome *text* with `code` and 中文内容，混合排版。\n\n- item\n- item\n\n```c\nint x = 0;\n```\n\n";
        string big = string.Concat(Enumerable.Repeat(block, 1_000_000 / block.Length));
        bench.Press(Key.End, control: true);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        bench.View.Execute(s => s.Paste(big));
        bench.View.EnsureValid();
        long shown = watch.ElapsedMilliseconds;
        bench.WaitFor(() => !bench.Session.Markdown.IsParsing, "parsing");
        watch.Restart();
        for (int i = 0; i < 20; i++) bench.Type("x");
        Console.WriteLine($"     paste {shown} ms, key {watch.ElapsedMilliseconds / 20.0:0.0} ms");
        Check.That(bench.Text.Length > 900_000, "text is missing");
        Check.That(bench.View.CaretBounds(bench.Session.Caret) is not null, "caret is off screen");
    }

    [UiTest]
    private static void EquationNumbersFollowEdits()
    {
        const string Equation = "$$\n\\begin{equation}\nx\n\\end{equation}\n$$\n\n";
        using var bench = new Bench(Equation + "text\n\n" + Equation + "$$\\begin{equation}y\\end{equation}$$\n\nend\n");
        Expect(1, 2, 3);
        bench.View.Execute(s => s.MoveTo(s.Text.ToString().IndexOf("text", StringComparison.Ordinal)));
        bench.View.Execute(static s => s.Paste("$$\n\\begin{align}\na\\\\\nb\n\\end{align}\n$$\n\n"));
        Expect(1, 2, 4, 5);
        bench.View.Execute(static s => s.Undo());
        Expect(1, 2, 3);

        void Expect(params int[] numbers)
        {
            Desk.Settle();
            var blocks = bench.View.PlacedUnits.Select(static p => (p.Layout as DrawnLayout)?.Content is Preview { FirstNumber: { } number } ? number : 0);
            var lines = bench.View.PlacedUnits.SelectMany(static p => p.Layout.Flows).SelectMany(static f => f.Flow.Objects ?? []).Select(static o => (o.Visualization as FormulaVisual)?.FirstNumber ?? 0);
            string found = string.Join(' ', blocks.Concat(lines).Where(static n => n > 0).Order());
            Check.That(found == string.Join(' ', numbers), $"numbers {found} instead of {string.Join(' ', numbers)}");
        }
    }

    [UiTest]
    private static void HeadingsInQuotesAndListsFold()
    {
        using var bench = new Bench("> ## Quote\n>\n> hidden\n>\n> ## Next\n\n- # Item\n\n  hidden\n\n  1. ### Deep\n\n     hidden\n\n10. ## Ten\n\n    hidden\n\nend\n");
        bench.MoveTo("end");
        double before = bench.View.CaretBounds(bench.Session.Caret)!.Value.Top;
        foreach (string heading in (string[])["## Quote", "### Deep", "## Ten"])
        {
            var unit = bench.Session.Locate(bench.Text.IndexOf(heading, StringComparison.Ordinal));
            bench.View.Execute(s => s.ToggleFold(unit.Block, unit.Unit.Leaf));
        }
        bench.Settle();
        bench.Shot("folded");
        Check.Equal(1, bench.View.PlacedUnits.Count(p => bench.Session.Text.ToString(p.Origin + p.Unit.Start, p.Unit.End - p.Unit.Start) == "hidden"), "parts in sight");
        Check.That(bench.View.CaretBounds(bench.Session.Caret)!.Value.Top < before - 60, "nothing moved up");
        bench.View.Execute(static s => s.UnfoldAll());
        bench.Settle();
        Check.Near(before, bench.View.CaretBounds(bench.Session.Caret)!.Value.Top, 0.5, "caret");
    }

    [UiTest]
    private static void ContentsFollowTheHeadings()
    {
        using var bench = new Bench("[TOC]\n\n# One\n\n## Two *b*\n\n### Three\n\n## Four\n\nend\n");
        bench.MoveTo("end");
        Check.Equal("One|Two b|Three|Four", Shown(), "contents");
        bench.Shot("contents");
        bench.MoveTo("### Three", 9);
        bench.Type("x");
        bench.MoveTo("# One");
        bench.View.Execute(static s => s.ReplaceRange(s.Caret, s.Caret, "# Zero\n\n"));
        bench.Settle();
        Check.Equal("Zero|One|Two b|Threex|Four", Shown(), "contents after an edit");

        string? opened = null;
        bench.View.LinkOpened += url => opened = url;
        var contents = Contents()!.Value;
        var flow = contents.Layout.Flows.ElementAt(2);
        var point = new Point(bench.View.ColumnLeft + flow.Origin.X + 6, contents.Y + flow.Origin.Y + 8);
        Check.That(bench.View.IsContents(point), "the point is not in the contents");
        Check.Equal("#two-b", bench.View.TargetAt(point)?.Run.Node?.Url, "link");
        bench.MoveTo("[TOC]", 5);
        Check.That(bench.View.PlacedUnits.Any(static p => p.Unit.Kind == UnitKind.Text && p.Unit.Leaf.Kind == BlockKind.Paragraph && p.Unit.Start == 0 && p.Origin == 0), "the source is hidden under the caret");
        bench.Press(Key.Back);
        Check.That(Contents() is null, "[TOC is no list of contents");
        Check.Equal(null, opened, "opened link");

        EditorView.Placed? Contents() => bench.View.PlacedUnits.Where(static p => p.Unit is { Kind: UnitKind.Preview, Leaf.Kind: BlockKind.Paragraph }).Select(static p => (EditorView.Placed?)p).FirstOrDefault();
        string Shown() => string.Join('|', Contents()!.Value.Layout.Flows.Select(static f => f.Flow.Projection.Display));
    }

    [UiTest]
    private static void ReferencesFollowTheirEquations()
    {
        using var bench = new Bench("See $\\eqref{e}$.\n\n$$\nx=1\\label{e}\n$$\n\nend\n");
        bench.MoveTo("end");
        Check.That(Reference() is { Width: > 10 }, "the reference is no link");
        bench.Shot("reference");
        var before = Reference();
        bench.MoveTo("See");
        bench.View.Execute(static s => s.ReplaceRange(0, 0, "$$\ny\\label{f}\n$$\n\n"));
        bench.Settle();
        Check.That(Reference() is { } after && !ReferenceEquals(before, after), "the reference still shows the old number");
        Check.Equal(bench.Text.IndexOf("\\label{e}", StringComparison.Ordinal), bench.View.ReferenceAt(CenterOf()) ?? -1, "place of the equation");
        bench.MoveTo("\\label{e}", 7);
        bench.Type("x");
        Check.That(Reference() is null, "the reference still leads to a label that is gone");

        FormulaVisual? Reference() => bench.View.PlacedUnits.SelectMany(static u => u.Layout.Flows).SelectMany(static f => f.Flow.Objects ?? []).Select(static o => o.Visualization).OfType<FormulaVisual>().FirstOrDefault(static f => f.Reference is not null);

        Point CenterOf()
        {
            var bounds = bench.View.CaretBounds(bench.Text.IndexOf("$\\eqref", StringComparison.Ordinal))!.Value;
            return new Point(bounds.X + 8, bounds.Y + bounds.Height / 2);
        }
    }

    /// <summary>Renders every Markdown file of the picture folder, to look at.</summary>
    [UiTest]
    private static void Pictures()
    {
        if (Program.ShotFolder is not { } folder) return;
        foreach (string file in Directory.GetFiles(folder, "*.md"))
            foreach (string theme in (string[])["light", "one-dark"])
            {
                using var bench = new Bench(TextFileText(File.ReadAllText(file)), p => p.Set("theme", theme), 1000, 1500);
                bench.View.BaseFolder = folder;
                bench.Settle();
                Thread.Sleep(400);
                bench.Settle();
                bench.Shot(Path.GetFileNameWithoutExtension(file) + "-" + theme);
            }
    }

    private static string TextFileText(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
