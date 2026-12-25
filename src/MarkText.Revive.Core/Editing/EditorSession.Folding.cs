using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Editing;

/// <summary>
/// Sections that are hidden below their headings. That is part of the view and never of the text. A heading in a quote or
/// in a list hides what follows it there, up to the next heading of its level or the end of the quote or item.
/// </summary>
public sealed partial class EditorSession
{
    private readonly Dictionary<TopBlock, HashSet<Block>> _folded = [];

    /// <summary>Indices of hidden blocks as ascending ranges, the ends exclusive.</summary>
    private readonly List<(int From, int To)> _hidden = [];

    /// <summary>Raised when sections were hidden or shown again.</summary>
    public event EventHandler? FoldingChanged;

    public bool HasFolds => _folded.Count > 0 && !_sourceMode;

    public static bool CanFold(Block block) => block is { Kind: BlockKind.Heading, IsSetext: false };

    public bool IsFolded(int block, Block heading) => _folded.TryGetValue(Markdown.Blocks[block], out var headings) && headings.Contains(heading);

    /// <summary>Whether a block is out of sight as a whole, and the range of hidden blocks around it.</summary>
    public bool IsHidden(int block, out (int From, int To) range)
    {
        range = default;
        if (!HasFolds) return false;
        int low = 0, high = _hidden.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            range = _hidden[middle];
            if (block < range.From) high = middle - 1;
            else if (block >= range.To) low = middle + 1;
            else return true;
        }
        return false;
    }

    public bool IsHidden(int block) => IsHidden(block, out _);

    public void ToggleFold(int block, Block heading)
    {
        var top = Markdown.Blocks[block];
        if (_sourceMode || !CanFold(heading)) return;
        if (!_folded.TryGetValue(top, out var headings)) _folded[top] = headings = [];
        if (!headings.Remove(heading)) headings.Add(heading);
        if (headings.Count == 0) _folded.Remove(top);
        FindHidden();
        if (top.Units is { } known) HideUnits(top, known.Units);
        // Where the text around the caret goes away, the caret waits at the heading.
        if (IsOutOfSight(Caret) || IsOutOfSight(_selection.Anchor))
        {
            int end = Markdown.StartOf(block) + heading.End;
            Select(end, end);
        }
        FoldingChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool IsOutOfSight(int offset)
    {
        var unit = Locate(offset);
        return IsHidden(unit.Block) || unit.Unit.IsHidden;
    }

    /// <summary>Folds or unfolds the section whose heading holds the caret.</summary>
    public bool ToggleFoldAtCaret()
    {
        var unit = Locate(Caret);
        if (_sourceMode || !CanFold(unit.Unit.Leaf)) return false;
        ToggleFold(unit.Block, unit.Unit.Leaf);
        return true;
    }

    public void UnfoldAll()
    {
        if (_folded.Count == 0) return;
        var tops = _folded.Keys.ToArray();
        _folded.Clear();
        _hidden.Clear();
        foreach (var top in tops) if (top.Units is { } known) HideUnits(top, known.Units);
        FoldingChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Opens the sections that hide a place in the text.</summary>
    public void Reveal(int offset)
    {
        if (!HasFolds) return;
        int block = Markdown.IndexOf(offset);
        bool isHidden = IsHidden(block);
        var place = Locate(offset);
        if (!isHidden && !place.Unit.IsHidden) return;
        if (isHidden)
        {
            int level = int.MaxValue;
            for (int i = block; i >= 0; i--)
            {
                int own = LevelOf(Markdown.Blocks[i]);
                if (own == 0 || own >= level) continue;
                level = own;
                if (i < block) _folded.Remove(Markdown.Blocks[i]);
            }
            FindHidden();
        }
        var top = Markdown.Blocks[block];
        if (place.Unit.IsHidden && _folded.TryGetValue(top, out var headings))
        {
            headings.RemoveWhere(h => IsInSection(h, place.Unit));
            if (headings.Count == 0) _folded.Remove(top);
            HideUnits(top, UnitsOf(block));
        }
        FoldingChanged?.Invoke(this, EventArgs.Empty);
    }

    private static int LevelOf(TopBlock block)
    {
        if (block.Kind != BlockKind.Heading) return 0;
        foreach (var child in block.Children) if (child.Kind == BlockKind.Heading) return child.Level;
        return 0;
    }

    /// <summary>First block behind the section of a heading.</summary>
    private int SectionEnd(int heading)
    {
        int level = LevelOf(Markdown.Blocks[heading]), end = heading + 1;
        for (; end < Markdown.Blocks.Count; end++)
            if (LevelOf(Markdown.Blocks[end]) is > 0 and var next && next <= level) break;
        return end;
    }

    /// <summary>Whether a unit belongs to the section of a heading that stands in the same quote, item or footnote.</summary>
    private static bool IsInSection(Block heading, EditorUnit unit)
    {
        if (unit.Start <= heading.End || heading.Parent is not { } parent || Array.IndexOf(unit.Containers, parent) < 0) return false;
        foreach (var sibling in parent.Children)
            if (sibling.Kind == BlockKind.Heading && sibling.Start > heading.Start && sibling.Level <= heading.Level) return unit.Start < sibling.Start;
        return true;
    }

    /// <summary>Tells the units of a quote or a list whether a heading in there hides them.</summary>
    private void HideUnits(TopBlock top, EditorUnit[] units)
    {
        var headings = _sourceMode ? null : _folded.GetValueOrDefault(top);
        foreach (var unit in units) unit.IsHidden = headings is not null && unit.Containers.Length > 0 && headings.Any(h => IsInSection(h, unit));
    }

    private void FindHidden()
    {
        _hidden.Clear();
        if (_folded.Count == 0) return;
        for (int i = 0; i < Markdown.Blocks.Count; i++)
        {
            if (Markdown.Blocks[i].Kind != BlockKind.Heading || !_folded.ContainsKey(Markdown.Blocks[i])) continue;
            int end = SectionEnd(i);
            if (end > i + 1) _hidden.Add((i + 1, end));
            i = end - 1;
        }
    }

    /// <summary>A heading that was edited stays folded as long as it is one.</summary>
    private void CarryFolds(BlocksChangedEventArgs e)
    {
        if (_folded.Count == 0) return;
        int start = e.Start;
        HashSet<int>? kept = null;
        foreach (var top in e.Removed)
        {
            if (_folded.Remove(top, out var headings))
            {
                foreach (var heading in headings)
                {
                    int at = start + heading.Start;
                    (kept ??= []).Add(e.Change is { } change && at > change.Offset ? Math.Max(change.Offset, at + change.Delta) : at);
                }
            }
            start += top.Length;
        }
        if (kept is not null)
        {
            start = e.Start;
            foreach (var top in e.Added)
            {
                int from = start;
                start += top.Length;
                if (top.IsPending || !kept.Any(at => at >= from && at < from + top.Length)) continue;
                foreach (var block in top.Children) Find(block);

                void Find(Block block)
                {
                    if (CanFold(block) && kept.Contains(from + block.Start))
                    {
                        if (!_folded.TryGetValue(top, out var headings)) _folded[top] = headings = [];
                        headings.Add(block);
                    }
                    foreach (var child in block.Children) Find(child);
                }
            }
        }
        FindHidden();
    }
}
