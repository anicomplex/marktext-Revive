using MarkText.Revive.Core.Highlighting;

namespace MarkText.Revive.Editor;

/// <summary>What the units of one leaf block share: highlighter states, column widths, a rendered preview.</summary>
internal sealed class LeafState
{
    public double ScrollX;
    public double WidestLine;

    // Code
    public string? Language;
    public Highlighter? Highlighter;

    /// <summary>State at the start of each chunk of lines, as far as it is known.</summary>
    public readonly List<LineState> ChunkStates = [LineState.Start];
    public bool IsHighlighting;

    // Tables
    public double[]? Columns;
    public int ColumnsVersion = -1;
    public Block? ColumnsOf;

    // Previews
    /// <summary>The last diagram that was complete, shown while a changed one is rendered.</summary>
    public DiagramEntry? Diagram;

    /// <summary>Collapsible sections of an HTML block that the reader opened or closed, by their order.</summary>
    public HashSet<int>? Toggled;
}

/// <summary>Positions of the units of one top-level block. Heights are estimates until a unit comes into view.</summary>
internal sealed class BlockLayout(EditorUnit[] units, int version)
{
    public EditorUnit[] Units { get; } = units;
    public int Version { get; } = version;
    public double[] Tops { get; } = new double[units.Length];
    public double[] Heights { get; } = new double[units.Length];
    public bool[] Visible { get; } = new bool[units.Length];
    public Dictionary<Block, LeafState> Leaves { get; } = [];
    public double Height { get; private set; }
    public double MarginTop { get; private set; }
    public double MarginBottom { get; private set; }
    public bool IsDirty { get; set; } = true;

    public LeafState Leaf(Block leaf)
    {
        if (!Leaves.TryGetValue(leaf, out var state)) Leaves[leaf] = state = new LeafState();
        return state;
    }

    public void Update(double scale)
    {
        if (!IsDirty) return;
        IsDirty = false;
        double y = 0, margin = -1;
        MarginTop = MarginBottom = 0;
        for (int i = 0; i < Units.Length; i++)
        {
            Tops[i] = y;
            if (!Visible[i]) continue;
            if (margin < 0) MarginTop = Units[i].MarginTop * scale;
            else y += Math.Max(margin, Units[i].MarginTop) * scale;
            Tops[i] = y;
            y += Heights[i];
            margin = Units[i].MarginBottom;
        }
        MarginBottom = Math.Max(0, margin) * scale;
        Height = y;
    }

    public int NextVisible(int index)
    {
        for (index++; index < Units.Length; index++) if (Visible[index]) return index;
        return -1;
    }

    public int PreviousVisible(int index)
    {
        for (index--; index >= 0; index--) if (Visible[index]) return index;
        return -1;
    }

    /// <summary>The visible unit at or above a height inside the block.</summary>
    public int UnitAt(double y)
    {
        int low = 0, high = Units.Length - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (Tops[middle] <= y) low = middle;
            else high = middle - 1;
        }
        while (low >= 0 && !Visible[low]) low--;
        return low >= 0 ? low : NextVisible(-1);
    }
}

/// <summary>Vertical positions of all blocks of a document, most of them estimated.</summary>
internal sealed class BlockMap
{
    private struct Slot
    {
        public double Top;
        public float Height, MarginTop, MarginBottom;
    }

    private Slot[] _slots = [];
    private int _valid;

    public int Count { get; private set; }

    public void Splice(int index, int removed, int added)
    {
        int count = Count - removed + added;
        if (count > _slots.Length || removed != added)
        {
            var target = count > _slots.Length ? new Slot[Math.Max(count, _slots.Length * 3 / 2)] : _slots;
            if (target != _slots) Array.Copy(_slots, target, index);
            Array.Copy(_slots, index + removed, target, index + added, Count - index - removed);
            _slots = target;
        }
        Count = count;
        _valid = Math.Min(_valid, index);
    }

    public void Set(int index, double height, double marginTop, double marginBottom)
    {
        ref var slot = ref _slots[index];
        if (slot.Height == (float)height && slot.MarginTop == (float)marginTop && slot.MarginBottom == (float)marginBottom && index < _valid) return;
        slot.Height = (float)height;
        slot.MarginTop = (float)marginTop;
        slot.MarginBottom = (float)marginBottom;
        _valid = Math.Min(_valid, index);
    }

    private void Update(int upTo)
    {
        if (_valid > upTo) return;
        int i = _valid;
        // The first block starts at the top, its margin would only add to the padding of the page.
        double y = 0, margin = double.NegativeInfinity;
        if (i > 0)
        {
            // Step back over blocks that show nothing, because they pass the margin above them on.
            while (i > 0 && _slots[i - 1].Height == 0) i--;
            if (i > 0) (y, margin) = (_slots[i - 1].Top + _slots[i - 1].Height, _slots[i - 1].MarginBottom);
        }
        for (; i < Count; i++)
        {
            ref var slot = ref _slots[i];
            if (slot.Height == 0)
            {
                slot.Top = y;
                continue;
            }
            if (!double.IsNegativeInfinity(margin)) y += Math.Max(margin, slot.MarginTop);
            slot.Top = y;
            y += slot.Height;
            margin = slot.MarginBottom;
        }
        _valid = Count;
    }

    public double Top(int index)
    {
        Update(index);
        return _slots[index].Top;
    }

    public double Total
    {
        get
        {
            if (Count == 0) return 0;
            Update(Count - 1);
            return _slots[Count - 1].Top + _slots[Count - 1].Height;
        }
    }

    public int IndexAt(double y)
    {
        if (Count == 0) return 0;
        Update(Count - 1);
        int low = 0, high = Count - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (_slots[middle].Top <= y) low = middle;
            else high = middle - 1;
        }
        return low;
    }
}
