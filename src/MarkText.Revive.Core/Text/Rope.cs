using System.Diagnostics;

namespace MarkText.Revive.Core.Text;

/// <summary>
/// Immutable balanced (AVL) rope. Every edit returns a new rope that shares almost all nodes with the old one, so a
/// snapshot for a background thread, an undo record and "is the document dirty" are all O(1) and need no copying.
/// </summary>
public sealed class Rope
{
    public const int MaxLeaf = 2048;

    public static readonly Rope Empty = new(ReadOnlyMemory<char>.Empty, 0);

    private readonly Rope? _left;
    private readonly Rope? _right;
    private readonly ReadOnlyMemory<char> _leaf;
    private readonly int _height;

    public int Length { get; }

    /// <summary>Number of '\n' characters.</summary>
    public int LineBreaks { get; }

    public int LineCount => LineBreaks + 1;

    private bool IsLeaf => _left is null;

    private Rope(ReadOnlyMemory<char> leaf, int lineBreaks)
    {
        _leaf = leaf;
        Length = leaf.Length;
        LineBreaks = lineBreaks;
    }

    private Rope(Rope left, Rope right)
    {
        _left = left;
        _right = right;
        Length = checked(left.Length + right.Length);
        LineBreaks = left.LineBreaks + right.LineBreaks;
        _height = Math.Max(left._height, right._height) + 1;
    }

    private static Rope Leaf(ReadOnlyMemory<char> text) =>
        text.Length == 0 ? Empty : new Rope(text, text.Span.Count('\n'));

    public static Rope From(string text) => From(text.AsMemory());

    /// <summary>Leaves reference slices of <paramref name="text"/>, so building a rope over a large paste copies nothing.</summary>
    public static Rope From(ReadOnlyMemory<char> text)
    {
        if (text.Length <= MaxLeaf) return Leaf(text);
        // Halving on leaf-sized boundaries yields a perfectly balanced tree.
        int leaves = (text.Length + MaxLeaf - 1) / MaxLeaf;
        int cut = leaves / 2 * MaxLeaf;
        return new Rope(From(text[..cut]), From(text[cut..]));
    }

    public char this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Length) throw new ArgumentOutOfRangeException(nameof(index));
            var node = this;
            while (!node.IsLeaf)
            {
                if (index < node._left!.Length) node = node._left;
                else
                {
                    index -= node._left.Length;
                    node = node._right!;
                }
            }
            return node._leaf.Span[index];
        }
    }

    public Rope Slice(int start, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (start + length > Length) throw new ArgumentOutOfRangeException(nameof(length));
        if (length == 0) return Empty;
        if (length == Length) return this;
        if (IsLeaf) return Leaf(_leaf.Slice(start, length));
        int leftLength = _left!.Length;
        if (start + length <= leftLength) return _left.Slice(start, length);
        if (start >= leftLength) return _right!.Slice(start - leftLength, length);
        return Concat(_left.Slice(start, leftLength - start), _right!.Slice(0, start + length - leftLength));
    }

    public Rope Replace(int start, int removed, Rope inserted)
    {
        var head = Slice(0, start);
        var tail = Slice(start + removed, Length - start - removed);
        return Concat(Concat(head, inserted), tail);
    }

    public Rope Replace(int start, int removed, string inserted) => Replace(start, removed, From(inserted));

    public static Rope Concat(Rope left, Rope right)
    {
        if (left.Length == 0) return right;
        if (right.Length == 0) return left;
        if (left.IsLeaf && right.IsLeaf && left.Length + right.Length <= MaxLeaf)
        {
            var merged = string.Create(left.Length + right.Length, (left, right), static (span, pair) =>
            {
                pair.left._leaf.Span.CopyTo(span);
                pair.right._leaf.Span.CopyTo(span[pair.left.Length..]);
            });
            return new Rope(merged.AsMemory(), left.LineBreaks + right.LineBreaks);
        }

        int difference = left._height - right._height;
        if (difference > 1) return Balance(left._left!, Concat(left._right!, right));
        if (difference < -1) return Balance(Concat(left, right._left!), right._right!);
        return new Rope(left, right);
    }

    private static Rope Balance(Rope left, Rope right)
    {
        int difference = left._height - right._height;
        if (difference > 1)
        {
            if (left._left!._height >= left._right!._height)
                return new Rope(left._left, new Rope(left._right, right));
            return new Rope(new Rope(left._left, left._right._left!), new Rope(left._right._right!, right));
        }
        if (difference < -1)
        {
            if (right._right!._height >= right._left!._height)
                return new Rope(new Rope(left, right._left), right._right);
            return new Rope(new Rope(left, right._left._left!), new Rope(right._left._right!, right._right));
        }
        return new Rope(left, right);
    }

    public void CopyTo(int start, Span<char> destination)
    {
        if (start < 0 || start + destination.Length > Length) throw new ArgumentOutOfRangeException(nameof(start));
        var node = this;
        while (destination.Length > 0)
        {
            if (node.IsLeaf)
            {
                node._leaf.Span.Slice(start, destination.Length).CopyTo(destination);
                return;
            }
            int leftLength = node._left!.Length;
            if (start < leftLength)
            {
                int take = Math.Min(destination.Length, leftLength - start);
                node._left.CopyTo(start, destination[..take]);
                destination = destination[take..];
                start = 0;
            }
            else
            {
                start -= leftLength;
            }
            node = node._right!;
        }
    }

    public string ToString(int start, int length)
    {
        if (length == 0) return string.Empty;
        return string.Create(length, (rope: this, start), static (span, state) => state.rope.CopyTo(state.start, span));
    }

    public override string ToString() => ToString(0, Length);

    /// <summary>The leaves in order. Lets writers stream a document without materialising one big string.</summary>
    public IEnumerable<ReadOnlyMemory<char>> Chunks()
    {
        if (Length == 0) yield break;
        var stack = new Stack<Rope>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node.IsLeaf)
            {
                yield return node._leaf;
                continue;
            }
            stack.Push(node._right!);
            stack.Push(node._left!);
        }
    }

    /// <summary>Zero-based line that contains <paramref name="offset"/>.</summary>
    public int LineOf(int offset)
    {
        if ((uint)offset > (uint)Length) throw new ArgumentOutOfRangeException(nameof(offset));
        var node = this;
        int line = 0;
        while (!node.IsLeaf)
        {
            if (offset < node._left!.Length) node = node._left;
            else
            {
                offset -= node._left.Length;
                line += node._left.LineBreaks;
                node = node._right!;
            }
        }
        return line + node._leaf.Span[..offset].Count('\n');
    }

    /// <summary>Offset of the first character of a zero-based line.</summary>
    public int LineStart(int line)
    {
        if (line <= 0) return 0;
        if (line > LineBreaks) return Length;
        var node = this;
        int offset = 0;
        while (!node.IsLeaf)
        {
            if (line <= node._left!.LineBreaks) node = node._left;
            else
            {
                line -= node._left.LineBreaks;
                offset += node._left.Length;
                node = node._right!;
            }
        }
        var span = node._leaf.Span;
        int position = 0;
        while (line > 0)
        {
            int next = span[position..].IndexOf('\n');
            Debug.Assert(next >= 0);
            position += next + 1;
            line--;
        }
        return offset + position;
    }

    /// <summary>End of a line without its terminator; a '\r' in front of '\n' counts as part of the terminator.</summary>
    public int LineEnd(int line)
    {
        if (line >= LineBreaks) return Length;
        int end = LineStart(line + 1) - 1;
        if (end > 0 && this[end - 1] == '\r' && end - 1 >= LineStart(line)) end--;
        return end;
    }

    public bool ContentEquals(Rope other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (Length != other.Length || LineBreaks != other.LineBreaks) return false;
        using var a = Chunks().GetEnumerator();
        using var b = other.Chunks().GetEnumerator();
        ReadOnlyMemory<char> x = default, y = default;
        int remaining = Length;
        while (remaining > 0)
        {
            if (x.Length == 0 && a.MoveNext()) x = a.Current;
            if (y.Length == 0 && b.MoveNext()) y = b.Current;
            int take = Math.Min(x.Length, y.Length);
            if (take > 0 && !x.Span[..take].SequenceEqual(y.Span[..take])) return false;
            x = x[take..];
            y = y[take..];
            remaining -= take;
        }
        return true;
    }

    internal int Height => _height;
}
