using System.Text;
using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Tests;

public class IncrementalParsingTests
{
    private static readonly MarkdownOptions s_all = MarkdownOptions.Default with { Footnotes = true, GitHubAlerts = true, FancyLists = true, MultilineQuotes = true };

    // Pieces that open, close, continue or interrupt each kind of block, so random edits hit the hard transitions.
    private static readonly string[] s_pieces =
    [
        "text", "中文段落", "\n", "\n", "\n\n", "\n\n", " ", "  ", "    ", "\t", "# ", "## h\n", "- ", "* ", "+ x\n", "1. ", "2) y\n", "> ", ">", "> q\n",
        "```\n", "```js\n", "~~~\n", "$$\n", "---\n", "===\n", "***\n", "| a | b |\n", "| - | - |\n", "|c|d|\n", "<div>\n", "</div>\n", "<!--", "-->\n",
        "[a]: /url\n", "[a]", "[^n]: note\n", "- [ ] task\n", "- [x]\n", "\\", "`", "**b**", "<pre>\n", "</pre>\n", "+++\n",
        ">>>\n", ">>>\n", ">>", "a. x\n", "i. ", "ii) y\n", "(1) ", "#. z\n", "A.  ",
    ];

    private static string Dump(IReadOnlyList<TopBlock> blocks)
    {
        var builder = new StringBuilder();
        int start = 0;
        foreach (var top in blocks)
        {
            builder.Append('@').Append(start).Append(" len ").Append(top.Length).Append(" lb ").Append(top.LineBreaks).Append('\n');
            foreach (var child in top.Children) Dump(child, 1);
            start += top.Length;
        }
        return builder.ToString();

        void Dump(Block block, int depth)
        {
            builder.Append(' ', depth * 2).Append(block.Kind).Append(' ').Append(block.Start).Append('-').Append(block.End)
                .Append(" L").Append(block.Level).Append(" loose=").Append(block.Loose).Append(" list=").Append(block.ListStyle).Append(block.ListStart).Append(" task=").Append(block.Task).Append(" closed=").Append(block.IsClosed)
                .Append(' ').AppendJoin(',', block.Lines.Select(l => $"{l.Start}+{l.Length}/{l.Pad}"));
            if (block.Rows is { } rows) builder.AppendJoin(';', rows.Select(r => string.Join(',', r.Cells.Select(c => $"{c.Start}+{c.Length}"))));
            builder.Append('\n');
            foreach (var child in block.Children) Dump(child, depth + 1);
        }
    }

    public static TheoryData<int> Seeds => new(Enumerable.Range(1, 40));

    [Theory]
    [MemberData(nameof(Seeds))]
    public void IncrementalUpdatesEqualAFullParse(int seed)
    {
        var random = new Random(seed);
        var document = new TextDocument();
        var markdown = new MarkdownDocument(document, s_all);
        var log = new List<string>();
        for (int step = 0; step < 300; step++)
        {
            int at = random.Next(document.Length + 1);
            int removed = random.Next(3) == 0 ? random.Next(Math.Min(20, document.Length - at) + 1) : 0;
            string inserted = random.Next(5) == 0 ? "" : string.Concat(Enumerable.Range(0, random.Next(1, 4)).Select(_ => s_pieces[random.Next(s_pieces.Length)]));
            string before = document.Text.ToString();
            document.Replace(at, removed, inserted);
            string expected = Dump(BlockParser.ParseAll(document.Text, s_all)), actual = Dump(markdown.Blocks);
            Assert.True(expected == actual,
                $"seed {seed} step {step}: replace {at}+{removed} with {Quote(inserted)}\nbefore {Quote(before)}\nafter {Quote(document.Text.ToString())}\nexpected\n{expected}\nactual\n{actual}");
        }

        static string Quote(string s) => System.Text.Json.JsonSerializer.Serialize(s, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void BlocksCoverTheTextExactly(int seed)
    {
        var random = new Random(seed * 31);
        var text = Rope.From(string.Concat(Enumerable.Range(0, 200).Select(_ => s_pieces[random.Next(s_pieces.Length)])));
        var blocks = BlockParser.ParseAll(text, s_all);
        Assert.Equal(text.Length, blocks.Sum(b => b.Length));
        Assert.Equal(text.LineBreaks, blocks.Sum(b => b.LineBreaks));
        foreach (var top in blocks)
        {
            int previous = 0;
            foreach (var block in top.Children)
            {
                Assert.InRange(block.Start, previous, top.Length);
                Assert.InRange(block.End, block.Start, top.Length);
                previous = block.Start;
            }
        }
    }

    [Fact]
    public void TypingInALongDocumentParsesOnlyTheTouchedBlocks()
    {
        var text = string.Concat(Enumerable.Range(0, 20_000).Select(i => $"Paragraph number {i} with some words.\n\n"));
        var document = new TextDocument(Rope.From(text));
        var markdown = new MarkdownDocument(document, s_all);
        var untouched = markdown.Blocks[15_000];
        document.Insert(text.Length / 2, "x");
        Assert.InRange(markdown.LastParsedLength, 1, 300);
        Assert.Same(untouched, markdown.Blocks[15_000]);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void EditsInVeryLongLinesEqualAFullParse(int seed)
    {
        string[] pieces = ["text", "中文", " ", "  ", "*", "[a]", "<b>", "$", "#", "=", "- ", ">", "x", "`", "|", "\n", "\\"];
        string[] starts = ["words ", "中文", "- item ", "> quote ", "# heading ", "[a]: /url ", "| a | b |", "$$ x", "``` x", "1. one ", "a. x "];
        var random = new Random(seed);
        string Line() => starts[random.Next(3) == 0 ? random.Next(starts.Length) : 0] + string.Concat(Enumerable.Range(0, 6000).Select(i => i % 7 == 0 ? " and " : "wörd")) + (random.Next(3) == 0 ? "  " : "");
        var document = new TextDocument(Rope.From(Line() + "\n" + Line() + "\n\n\n" + Line() + "\n===\n\n" + Line() + "\n"));
        var markdown = new MarkdownDocument(document, s_all);
        for (int step = 0; step < 60; step++)
        {
            int at = random.Next(document.Length + 1);
            document.Replace(at, random.Next(3) == 0 ? random.Next(Math.Min(20, document.Length - at) + 1) : 0, random.Next(5) == 0 ? "" : pieces[random.Next(pieces.Length)]);
            Assert.True(Dump(BlockParser.ParseAll(document.Text, s_all)) == Dump(markdown.Blocks), $"seed {seed} step {step}");
        }
    }

    [Fact]
    public void TypingInAVeryLongLineParsesNothing()
    {
        var document = new TextDocument(Rope.From(new string('a', 1_000_000)));
        var markdown = new MarkdownDocument(document, s_all);
        document.Insert(500_000, "x");
        Assert.Equal(0, markdown.LastParsedLength);
        document.Insert(500_000, "\n");
        Assert.InRange(markdown.LastParsedLength, 1_000_000, 1_000_002);
    }

    [Fact]
    public void LargePasteFinishesInTheBackgroundAndMatchesAFullParse()
    {
        var queue = new System.Collections.Concurrent.BlockingCollection<Action>();
        var document = new TextDocument(Rope.From("start\n\nend\n"));
        var markdown = new MarkdownDocument(document, s_all, queue.Add) { SynchronousBudget = 10_000, BackgroundSlice = 50_000 };
        string paste = string.Concat(Enumerable.Range(0, 5000).Select(i => $"## Heading {i}\n\n- item\n- item two\n\n"));
        document.Insert(7, paste);
        Assert.True(markdown.IsParsing);
        Assert.True(markdown.Blocks.Count < 2000);

        // Edits before and inside the pending region must neither lose text nor let a stale result win.
        document.Insert(0, "typed ");
        document.Insert(document.Length - 40, "inside the pending part ");
        while (markdown.IsParsing)
        {
            Assert.True(queue.TryTake(out var action, TimeSpan.FromSeconds(10)));
            action();
        }
        Assert.Equal(Dump(BlockParser.ParseAll(document.Text, s_all)), Dump(markdown.Blocks));
    }

    [Fact]
    public void LinkDefinitionsAreTrackedAcrossEdits()
    {
        var document = new TextDocument(Rope.From("See [a].\n\n[a]: /one\n"));
        var markdown = new MarkdownDocument(document, s_all);
        Assert.Equal("/one", markdown.Links.Resolve("A")!.Url);
        int version = markdown.LinksVersion;
        document.Insert(4, "x");
        Assert.Equal(version, markdown.LinksVersion);
        document.Replace(document.Length - 4, 3, "two");
        Assert.Equal("/two", markdown.Links.Resolve("A")!.Url);
        Assert.NotEqual(version, markdown.LinksVersion);
    }
}
