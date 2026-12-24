using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using MarkText.Revive.Editor;

namespace MarkText.Revive.UiTests;

/// <summary>After an edit, most lines of the layout are used again. The result must be the same as that of a new layout.</summary>
internal static class LayoutTests
{
    private const string Words = "Some words, 中文字符 and **bold** or `code` in one line. 数学 $x^2$ 😀 e\u0301 [a link](https://example.com) office. ";

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    [UiTest]
    private static void EditedParagraphsLookLikeNewOnes() => Compare(Repeat(Words, 12) + "\n\nThe end.\n", 1, 90);

    [UiTest]
    private static void EditedLongLinesLookLikeNewOnes() => Compare(Repeat(Words, 500), 2, 40);

    [UiTest]
    private static void EditedTablesLookLikeNewOnes() =>
        Compare("| Name | 说明 | Number |\n|:-----|:----:|-------:|\n" + Repeat("| some **text** | 中文说明 with `code` and more words to wrap | 12 |\n| b | 说明 | 3456 |\n", 8), 3, 90);

    [UiTest]
    private static void EditedCodeLooksLikeNewCode() =>
        Compare("```js\n" + Repeat("function add (a, b) {\n\treturn a + b // 注释\n}\n\n/* a comment\n   of two lines */\n", 12) + "```\n", 4, 90);

    private static void Compare(string text, int seed, int edits)
    {
        using var bench = new Bench(text);
        var random = new Random(seed);
        string[] pieces = ["a", "word ", " ", "中", "文字，", "*", "`", "$", "😀", ".", "longer words here ", "|", "\t"];
        for (int i = 0; i < edits; i++)
        {
            // Mostly at the same place, as when typing.
            if (i % 6 == 0)
            {
                int at = random.Next(bench.Text.Length);
                bench.View.Execute(s => s.MoveTo(at));
            }
            if (random.Next(4) == 0) bench.View.Execute(static s => s.Backspace());
            else bench.View.Execute(s => s.TypeText(pieces[random.Next(pieces.Length)]));
            if (random.Next(3) != 0) bench.View.EnsureValid();
            if (i % 3 != 2) continue;
            Desk.Settle();
            string edited = Describe(bench.View);
            bench.View.Reset();
            Desk.Settle();
            string fresh = Describe(bench.View);
            if (edited == fresh) continue;
            var (a, b) = (edited.Split('\n'), fresh.Split('\n'));
            int line = Enumerable.Range(0, Math.Min(a.Length, b.Length)).FirstOrDefault(n => a[n] != b[n], Math.Min(a.Length, b.Length));
            throw new CheckFailedException($"edit {i}, line {line}: {a.ElementAtOrDefault(line)} instead of {b.ElementAtOrDefault(line)}");
        }
    }

    private static string Describe(EditorView view)
    {
        var text = new StringBuilder();
        foreach (var placed in view.PlacedUnits)
        {
            text.Append(CultureInfo.InvariantCulture, $"{placed.Unit.Kind} {placed.Origin + placed.Unit.Start} {placed.Y:0.0} {placed.Layout.Height:0.0}\n");
            foreach (var (flow, origin) in placed.Layout.Flows)
            {
                Check.That(!flow.IsUnfinished, "lines still wait to be wrapped");
                for (int i = 0; i < flow.Lines.Count; i++)
                {
                    var line = flow.Lines[i];
                    var (from, to) = flow.LineRange(i);
                    var middle = flow.HitTest(line.X + line.Text.Width / 2, i);
                    var bounds = flow.Range(middle.Index, Math.Min(middle.Index + 2, to), false).FirstOrDefault(Rect.Empty);
                    text.Append(CultureInfo.InvariantCulture, $"  {origin.X:0.0} {line.Start}+{line.Length} {line.Break} y {line.Top:0.00} {line.TextTop:0.00} {line.Height:0.00} x {line.X:0.00} {line.Text.Width:0.00} [{from}, {to}] {middle.Index} {bounds.X:0.00} {bounds.Width:0.00} {flow.Caret(middle.Index).X:0.00}\n");
                }
            }
        }
        return text.ToString();
    }

    /// <summary>The limits leave room for slow machines. Without reuse a key takes several seconds here.</summary>
    [UiTest]
    private static void TypingStaysFastInLongLinesCodeAndTables()
    {
        string[] texts =
        [
            Repeat(Words, 1000),
            "```js\n" + Repeat("const value = compute(1, 'text') // comment\n", 2400) + "```\n",
            "| a | b |\n|---|---|\n" + Repeat("| some words | 中文 and **bold** text |\n", 2400),
        ];
        foreach (string text in texts)
        {
            using var bench = new Bench(text);
            bench.View.Execute(s => s.MoveTo(s.Text.ToString().IndexOf("text", text.Length / 2, StringComparison.Ordinal) + 1));
            Desk.Settle();
            var times = new List<double>();
            for (int i = 0; i < 40; i++)
            {
                long start = Stopwatch.GetTimestamp();
                bench.Session.TypeText("some words "[i % 11].ToString());
                bench.View.EnsureValid();
                times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                Desk.Settle();
            }
            times.Sort();
            Check.That(times[20] < 60 && times[^1] < 400, $"{text[..12]}: {times[20]:0} ms, longest {times[^1]:0} ms");
        }
    }
}
