using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Editing;

/// <summary>Text of a unit without container prefixes, with the mapping to and from offsets in its <see cref="TopBlock"/>.</summary>
public sealed class UnitText
{
    private readonly IReadOnlyList<Segment> _segments;
    private readonly int[] _starts;

    public UnitText(Rope rope, int topStart, IReadOnlyList<Segment> segments)
    {
        _segments = segments;
        Text = BlockText.Compose(rope, topStart, segments);
        _starts = new int[segments.Count];
        for (int i = 1; i < _starts.Length; i++) _starts[i] = _starts[i - 1] + segments[i - 1].Length + segments[i - 1].Pad + 1;
    }

    public UnitText(Rope rope, int topStart, EditorUnit unit) : this(rope, topStart, unit.Segments) { }

    public string Text { get; }

    public int ToSource(int index)
    {
        if (_segments.Count == 0) return 0;
        int line = Array.BinarySearch(_starts, index);
        if (line < 0) line = ~line - 1;
        var segment = _segments[Math.Max(line, 0)];
        return segment.Start + Math.Clamp(index - _starts[Math.Max(line, 0)] - segment.Pad, 0, segment.Length);
    }

    public int FromSource(int offset)
    {
        if (_segments.Count == 0) return 0;
        int low = 0, high = _segments.Count - 1;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (_segments[middle].End < offset) low = middle + 1;
            else high = middle;
        }
        var segment = _segments[low];
        return _starts[low] + (offset <= segment.Start ? 0 : segment.Pad) + Math.Clamp(offset - segment.Start, 0, segment.Length);
    }
}
