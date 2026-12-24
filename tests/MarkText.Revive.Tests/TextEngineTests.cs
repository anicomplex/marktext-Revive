using System.Text;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Tests;

public class TextEngineTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RopeMatchesStringUnderRandomEdits(int seed)
    {
        var random = new Random(seed);
        var model = new StringBuilder();
        var rope = Rope.Empty;
        for (int step = 0; step < 4000; step++)
        {
            int at = random.Next(model.Length + 1);
            int removed = random.Next(4) == 0 ? random.Next(Math.Min(6000, model.Length - at) + 1) : 0;
            string inserted = random.Next(8) == 0 ? RandomText(random, random.Next(9000)) : RandomText(random, random.Next(12));
            model.Remove(at, removed).Insert(at, inserted);
            rope = rope.Replace(at, removed, inserted);
            Assert.Equal(model.Length, rope.Length);
            if (step % 250 != 0) continue;
            string expected = model.ToString();
            Assert.Equal(expected, rope.ToString());
            Assert.Equal(expected.Count(c => c == '\n'), rope.LineBreaks);
            Assert.Equal(expected, string.Concat(rope.Chunks().Select(c => c.ToString())));
            for (int i = 0; i < 40 && expected.Length > 0; i++)
            {
                int offset = random.Next(expected.Length + 1);
                int line = expected.AsSpan(0, offset).Count('\n');
                Assert.Equal(line, rope.LineOf(offset));
                Assert.Equal(offset == 0 ? 0 : expected.LastIndexOf('\n', offset - 1) + 1, rope.LineStart(line));
            }
            Assert.True(rope.Height <= 2 * Math.Log2(rope.Length / 64.0 + 2) + 4, $"height {rope.Height} for {rope.Length}");
        }
    }

    private static string RandomText(Random random, int length) =>
        string.Create(length, random, static (span, r) => { foreach (ref char c in span) c = "ab中\n "[r.Next(5)]; });

    [Fact]
    public void SnapshotsAreUnaffectedByLaterEdits()
    {
        var before = Rope.From("hello world");
        var after = before.Replace(0, 5, "HELLO");
        Assert.Equal("hello world", before.ToString());
        Assert.Equal("HELLO world", after.ToString());
        Assert.False(before.ContentEquals(after));
        Assert.True(before.ContentEquals(after.Replace(0, 5, "hello")));
    }

    [Fact]
    public void LineEndExcludesCarriageReturn()
    {
        var rope = Rope.From("a\r\nbc\n");
        Assert.Equal(1, rope.LineEnd(0));
        Assert.Equal(5, rope.LineEnd(1));
        Assert.Equal(6, rope.LineEnd(2));
    }

    [Fact]
    public void TypingIsUndoneWordByWord()
    {
        long now = 0;
        var document = new TextDocument { Clock = () => now };
        foreach (char c in "hello big world")
        {
            document.Insert(document.Length, c.ToString(), EditKind.Typing);
            now += 50;
        }
        document.Undo();
        Assert.Equal("hello big", document.Text.ToString());
        document.Undo();
        document.Undo();
        Assert.Equal("", document.Text.ToString());
        document.Redo();
        document.Redo();
        document.Redo();
        Assert.Equal("hello big world", document.Text.ToString());
        Assert.False(document.CanRedo);
    }

    [Fact]
    public void PauseStartsANewUndoStep()
    {
        long now = 0;
        var document = new TextDocument { Clock = () => now };
        document.Insert(0, "a", EditKind.Typing);
        now = 5000;
        document.Insert(1, "b", EditKind.Typing);
        document.Undo();
        Assert.Equal("a", document.Text.ToString());
    }

    [Fact]
    public void GroupedEditsUndoTogetherAndRestoreTheSelection()
    {
        var document = new TextDocument(Rope.From("one two"));
        var selection = new Selection(1, 3);
        document.SelectionProvider = () => selection;
        using (document.Group())
        {
            document.Replace(0, 3, "1");
            document.Replace(2, 3, "2");
            selection = Selection.At(3);
        }
        Assert.Equal("1 2", document.Text.ToString());
        Assert.Equal(new Selection(1, 3), document.Undo());
        Assert.Equal("one two", document.Text.ToString());
        Assert.Equal(Selection.At(3), document.Redo());
        Assert.Equal("1 2", document.Text.ToString());
    }

    [Fact]
    public void RandomEditsCanBeUndoneCompletely()
    {
        var random = new Random(7);
        var document = new TextDocument(Rope.From(RandomText(random, 5000)));
        string original = document.Text.ToString();
        for (int i = 0; i < 500; i++)
        {
            int at = random.Next(document.Length + 1);
            document.Replace(at, random.Next(Math.Min(200, document.Length - at) + 1), RandomText(random, random.Next(200)));
        }
        string final = document.Text.ToString();
        while (document.CanUndo) document.Undo();
        Assert.Equal(original, document.Text.ToString());
        while (document.CanRedo) document.Redo();
        Assert.Equal(final, document.Text.ToString());
    }

    [Fact]
    public void ModifiedStateFollowsContentNotHistory()
    {
        var document = new TextDocument(Rope.From("a"));
        Assert.False(document.IsModified);
        document.Insert(1, "b");
        Assert.True(document.IsModified);
        document.Delete(1, 1);
        Assert.False(document.IsModified);
        document.Insert(1, "c");
        document.MarkSaved();
        Assert.False(document.IsModified);
        document.Undo();
        Assert.True(document.IsModified);
    }

    [Fact]
    public void UndoHistoryDoesNotCopyTheDocument()
    {
        var document = new TextDocument(Rope.From(new string('x', 1_000_000)));
        for (int i = 0; i < 1000; i++) document.Insert(500_000, "y");
        Assert.Equal(1000, document.UndoCharacters);
    }
}
