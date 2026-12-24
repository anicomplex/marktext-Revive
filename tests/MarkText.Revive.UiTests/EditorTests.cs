using System.IO;
using System.Windows;
using System.Windows.Input;
using MarkText.Revive.Core.Text;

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
