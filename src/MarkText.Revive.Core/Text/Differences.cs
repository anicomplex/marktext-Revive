using System.Globalization;

namespace MarkText.Revive.Core.Text;

public enum LineChange
{
    Same,
    Removed,
    Added,
    /// <summary>Stands for a number of lines that did not change.</summary>
    Skipped,
}

/// <summary>A line of a comparison with the parts of it that differ. Without such parts the whole line does.</summary>
public sealed record ComparedLine(LineChange State, string Text, IReadOnlyList<Range> Parts, int Skipped = 0);

/// <summary>What was removed from a text and added to it, by lines, and inside of similar lines by words.</summary>
public static class Differences
{
    /// <summary>Edits that are looked for one by one. Beyond them, two parts of a text have nothing to do with each other.</summary>
    private const int MostEdits = 1500;

    public static (List<ComparedLine> Lines, int Added, int Removed) Between(string from, string to, int context = 3, CancellationToken cancellation = default)
    {
        string[] old = Split(from), current = Split(to);
        var (removed, added) = Compare(Number(old, current), old.Length, areUniqueFirst: true, cancellation);
        var lines = new List<ComparedLine>();
        var same = new List<string>();
        int i = 0, j = 0;
        while (i < old.Length || j < current.Length)
        {
            if (i < old.Length && !removed[i] && !added[j])
            {
                same.Add(old[i++]);
                j++;
                continue;
            }
            Flush(isLast: false);
            int startOld = i, startNew = j;
            while (i < old.Length && removed[i]) i++;
            while (j < current.Length && added[j]) j++;
            cancellation.ThrowIfCancellationRequested();
            Changed(old.AsSpan(startOld, i - startOld), current.AsSpan(startNew, j - startNew));
        }
        Flush(isLast: true);
        return (lines, added.Count(static a => a), removed.Count(static r => r));

        void Flush(bool isLast)
        {
            int before = lines.Count == 0 ? 0 : context, after = isLast ? 0 : context;
            // Nothing differs at all.
            if (isLast && lines.Count == 0) return;
            // Hiding a line or two would take as much room as showing them.
            if (same.Count <= before + after + 2)
                lines.AddRange(same.Select(Same));
            else
            {
                lines.AddRange(same.Take(before).Select(Same));
                lines.Add(new ComparedLine(LineChange.Skipped, "", [], same.Count - before - after));
                lines.AddRange(same.TakeLast(after).Select(Same));
            }
            same.Clear();
        }

        void Changed(ReadOnlySpan<string> before, ReadOnlySpan<string> after)
        {
            // A line and its new form stand together. All others follow each other as they are.
            int pairs = Math.Min(before.Length, after.Length), doneBefore = 0, doneAfter = 0;
            for (int k = 0; k < pairs; k++)
            {
                if (Words(before[k], after[k]) is not var (gone, come)) continue;
                Whole(before[doneBefore..k], after[doneAfter..k]);
                lines.Add(new ComparedLine(LineChange.Removed, before[k], gone));
                lines.Add(new ComparedLine(LineChange.Added, after[k], come));
                doneBefore = doneAfter = k + 1;
            }
            Whole(before[doneBefore..], after[doneAfter..]);
        }

        void Whole(ReadOnlySpan<string> before, ReadOnlySpan<string> after)
        {
            foreach (string line in before) lines.Add(new ComparedLine(LineChange.Removed, line, []));
            foreach (string line in after) lines.Add(new ComparedLine(LineChange.Added, line, []));
        }

        static ComparedLine Same(string line) => new(LineChange.Same, line, []);
    }

    private static string[] Split(string text) => text.Length == 0 ? [] : text.Split('\n').Select(static l => l.EndsWith('\r') ? l[..^1] : l).ToArray();

    // ---- Inside of a line --------------------------------------------------------------------------------------

    /// <summary>The parts that differ, or null when two lines have too little in common to be the same one.</summary>
    public static (List<Range> Removed, List<Range> Added)? Words(string from, string to)
    {
        const int MostWords = 20_000;
        var (old, current) = (Tokens(from), Tokens(to));
        if (old.Count > MostWords || current.Count > MostWords || old.Count == 0 || current.Count == 0) return null;
        var (removed, added) = Compare(Number(old.Select(t => from[t]), current.Select(t => to[t])), old.Count, areUniqueFirst: false, default);

        // A space or a letter that two different phrases share by chance would only tear them apart.
        for (int i = 0, j = 0; i < old.Count || j < current.Count;)
        {
            int startOld = i, startNew = j, length = 0;
            while (i < old.Count && !removed[i] && j < current.Count && !added[j])
            {
                length += Length(old[i]);
                (i, j) = (i + 1, j + 1);
            }
            int left = Run(removed, old, startOld, -1) + Run(added, current, startNew, -1), right = Run(removed, old, i, 1) + Run(added, current, j, 1);
            if (length > 0 && length < 3 && left > 2 * length && right > 2 * length)
            {
                removed.AsSpan(startOld, i - startOld).Fill(true);
                added.AsSpan(startNew, j - startNew).Fill(true);
            }
            while (i < old.Count && removed[i]) i++;
            while (j < current.Count && added[j]) j++;
        }
        var (gone, come) = (Join(old, removed), Join(current, added));
        int common = from.Length - gone.Sum(static r => r.End.Value - r.Start.Value);
        return common * 3 < Math.Min(from.Length, to.Length) ? null : (gone, come);

        static int Length(Range range) => range.End.Value - range.Start.Value;

        static int Run(bool[] changed, List<Range> tokens, int at, int step)
        {
            int length = 0;
            for (int i = step < 0 ? at - 1 : at; i >= 0 && i < tokens.Count && changed[i]; i += step) length += Length(tokens[i]);
            return length;
        }

        static List<Range> Join(List<Range> tokens, bool[] changed)
        {
            var parts = new List<Range>();
            for (int i = 0; i < tokens.Count; i++)
            {
                if (!changed[i]) continue;
                if (parts.Count > 0 && parts[^1].End.Value == tokens[i].Start.Value) parts[^1] = parts[^1].Start..tokens[i].End;
                else parts.Add(tokens[i]);
            }
            return parts;
        }
    }

    /// <summary>Words of letters, and everything else character by character. Chinese has no spaces between words.</summary>
    private static List<Range> Tokens(string line)
    {
        var tokens = new List<Range>();
        for (int i = 0; i < line.Length;)
        {
            int start = i;
            while (i < line.Length && line[i] < 0x2E80 && char.IsLetterOrDigit(line[i])) i++;
            if (i == start) i += Math.Max(1, StringInfo.GetNextTextElementLength(line, i));
            tokens.Add(start..i);
        }
        return tokens;
    }

    // ---- Sequences ---------------------------------------------------------------------------------------------

    /// <summary>Gives the same number to the same text, in one array for both sides.</summary>
    private static int[] Number(IEnumerable<string> from, IEnumerable<string> to)
    {
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        return [.. from.Concat(to).Select(text =>
        {
            ref int number = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(numbers, text, out bool isKnown);
            return isKnown ? number : number = numbers.Count;
        })];
    }

    private static (bool[] Removed, bool[] Added) Compare(int[] items, int split, bool areUniqueFirst, CancellationToken cancellation)
    {
        bool[] removed = new bool[split], added = new bool[items.Length - split];
        int[] from = items[..split], to = items[split..];
        var open = new Stack<(int From, int FromEnd, int To, int ToEnd)>();
        open.Push((0, from.Length, 0, to.Length));
        while (open.TryPop(out var part))
        {
            cancellation.ThrowIfCancellationRequested();
            var (a, aEnd, b, bEnd) = part;
            while (a < aEnd && b < bEnd && from[a] == to[b]) (a, b) = (a + 1, b + 1);
            while (a < aEnd && b < bEnd && from[aEnd - 1] == to[bEnd - 1]) (aEnd, bEnd) = (aEnd - 1, bEnd - 1);
            if (a < aEnd && b < bEnd)
            {
                // Lines that occur once on both sides are the best landmarks. Among words, the shortest way is.
                var marks = areUniqueFirst ? Landmarks(from, a, aEnd, to, b, bEnd) : [];
                if (marks.Count == 0 && ShortestWay(from, a, aEnd, to, b, bEnd, removed, added)) continue;
                if (marks.Count == 0 && !areUniqueFirst) marks = Landmarks(from, a, aEnd, to, b, bEnd);
                if (marks.Count > 0)
                {
                    foreach (var (x, y) in marks)
                    {
                        open.Push((a, x, b, y));
                        (a, b) = (x + 1, y + 1);
                    }
                    open.Push((a, aEnd, b, bEnd));
                    continue;
                }
            }
            removed.AsSpan(a, aEnd - a).Fill(true);
            added.AsSpan(b, bEnd - b).Fill(true);
        }
        return (removed, added);
    }

    /// <summary>The longest row of items that occur once on both sides and in the same order.</summary>
    private static List<(int From, int To)> Landmarks(int[] from, int a, int aEnd, int[] to, int b, int bEnd)
    {
        var places = new Dictionary<int, (int From, int To)>();
        for (int i = a; i < aEnd; i++) places[from[i]] = places.ContainsKey(from[i]) ? (-1, -1) : (i, -1);
        for (int j = b; j < bEnd; j++)
            if (places.TryGetValue(to[j], out var place) && place.From >= 0) places[to[j]] = place.To < 0 ? (place.From, j) : (-1, -1);
        var both = places.Values.Where(static p => p is { From: >= 0, To: >= 0 }).OrderBy(static p => p.From).ToArray();
        // Piles as in the card game: the best end for every length, and for each item the one before it.
        var piles = new List<int>();
        int[] before = new int[both.Length];
        for (int i = 0; i < both.Length; i++)
        {
            int low = 0, high = piles.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (both[piles[middle]].To < both[i].To) low = middle + 1;
                else high = middle;
            }
            before[i] = low == 0 ? -1 : piles[low - 1];
            if (low == piles.Count) piles.Add(i);
            else piles[low] = i;
        }
        var row = new List<(int, int)>(piles.Count);
        for (int i = piles.Count == 0 ? -1 : piles[^1]; i >= 0; i = before[i]) row.Add(both[i]);
        row.Reverse();
        return row;
    }

    /// <summary>The fewest edits, after E. W. Myers. Returns false when there are too many of them.</summary>
    private static bool ShortestWay(int[] from, int a, int aEnd, int[] to, int b, int bEnd, bool[] removed, bool[] added)
    {
        int n = aEnd - a, m = bEnd - b, most = Math.Min(n + m, MostEdits);
        int[] ends = new int[2 * most + 3];
        var steps = new List<int[]>();
        for (int edits = 0; edits <= most; edits++)
        {
            // Only the diagonals that this step can reach have to be remembered.
            steps.Add(ends[(most + 1 - edits)..(most + 2 + edits)]);
            for (int k = -edits; k <= edits; k += 2)
            {
                bool isDown = k == -edits || k != edits && ends[most + k] < ends[most + k + 2];
                int x = isDown ? ends[most + k + 2] : ends[most + k] + 1, y = x - k;
                while (x < n && y < m && from[a + x] == to[b + y]) (x, y) = (x + 1, y + 1);
                ends[most + 1 + k] = x;
                if (x < n || y < m) continue;
                (x, y) = (n, m);
                for (int d = edits; d > 0; d--)
                {
                    int[] last = steps[d];
                    int diagonal = x - y;
                    bool wasDown = diagonal == -d || diagonal != d && last[d + diagonal - 1] < last[d + diagonal + 1];
                    int previous = wasDown ? diagonal + 1 : diagonal - 1, previousX = last[d + previous], previousY = previousX - previous;
                    if (wasDown) added[b + previousY] = true;
                    else removed[a + previousX] = true;
                    (x, y) = (previousX, previousY);
                }
                return true;
            }
        }
        return false;
    }
}
