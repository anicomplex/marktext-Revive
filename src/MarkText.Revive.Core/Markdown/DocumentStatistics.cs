using System.Buffers;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Markdown;

/// <summary>Counts with the same definition as the original: each Chinese character is a word, other words end at white space.</summary>
public readonly record struct WordCount(int Words, int Characters, int Paragraphs, int All)
{
    internal bool EndsWithBlankLine { get; init; }

    public static WordCount Of(ReadOnlySpan<char> text)
    {
        int words = 0, characters = 0, paragraphs = 0, newlines = 2;
        bool inWord = false;
        foreach (char c in text)
        {
            if (c == '\n')
            {
                newlines++;
                inWord = false;
                continue;
            }
            if (newlines >= 2) paragraphs++;
            newlines = 0;
            if (c is >= '\u4E00' and <= '\u9FA5')
            {
                words++;
                characters++;
            }
            else if (char.IsWhiteSpace(c) || c == '\uFEFF') inWord = false;
            else
            {
                characters++;
                if (!inWord) words++;
                inWord = true;
            }
        }
        return new WordCount(words, characters, paragraphs, text.Length) { EndsWithBlankLine = newlines >= 2 };
    }
}

public static class DocumentStatistics
{
    /// <summary>Sums per-block counts that are cached on the blocks, so an edit recounts only what it touched.</summary>
    public static WordCount Count(Rope text, IReadOnlyList<TopBlock> blocks, CancellationToken cancellation = default)
    {
        int words = 0, characters = 0, paragraphs = 0, offset = 0;
        bool blankBefore = true;
        foreach (var block in blocks)
        {
            cancellation.ThrowIfCancellationRequested();
            var count = block.Count ?? Measure(text, offset, block);
            words += count.Words;
            characters += count.Characters;
            paragraphs += count.Paragraphs - (blankBefore || count.Paragraphs == 0 ? 0 : 1);
            if (block.Length > 0) blankBefore = count.EndsWithBlankLine;
            offset += block.Length;
        }
        return new WordCount(words, characters, paragraphs, text.Length);
    }

    private static WordCount Measure(Rope text, int offset, TopBlock block)
    {
        char[] buffer = ArrayPool<char>.Shared.Rent(Math.Max(1, block.Length));
        try
        {
            var span = buffer.AsSpan(0, block.Length);
            text.CopyTo(offset, span);
            var count = WordCount.Of(span);
            block.Count = count;
            return count;
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }
}
