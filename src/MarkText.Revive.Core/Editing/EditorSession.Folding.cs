using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.Editing;

/// <summary>Sections that are hidden below their headings. That is part of the view and never of the text.</summary>
public sealed partial class EditorSession
{
    private readonly HashSet<TopBlock> _folded = [];

    /// <summary>Indices of hidden blocks as ascending ranges, the ends exclusive.</summary>
    private readonly List<(int From, int To)> _hidden = [];

    /// <summary>Raised when sections were hidden or shown again.</summary>
    public event EventHandler? FoldingChanged;

    public bool HasFolds => _folded.Count > 0 && !_sourceMode;

    public static bool CanFold(TopBlock block) => LevelOf(block) > 0 && block.Children.First(static c => c.Kind == BlockKind.Heading) is { IsSetext: false };

    public bool IsFolded(TopBlock block) => _folded.Contains(block);

    /// <summary>Whether a block is out of sight, and the range of hidden blocks around it.</summary>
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

    public void ToggleFold(int block)
    {
        var top = Markdown.Blocks[block];
        if (_sourceMode || !CanFold(top)) return;
        if (!_folded.Remove(top)) _folded.Add(top);
        FindHidden();
        // Where the text around the caret goes away, the caret waits at the heading.
        if (IsHidden(Markdown.IndexOf(Caret)) || IsHidden(Markdown.IndexOf(_selection.Anchor))) Select(Locate(Markdown.StartOf(block)).End, Locate(Markdown.StartOf(block)).End);
        FoldingChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Folds or unfolds the section whose heading holds the caret.</summary>
    public bool ToggleFoldAtCaret()
    {
        int block = Markdown.IndexOf(Caret);
        if (_sourceMode || !CanFold(Markdown.Blocks[block])) return false;
        ToggleFold(block);
        return true;
    }

    public void UnfoldAll()
    {
        if (_folded.Count == 0) return;
        _folded.Clear();
        _hidden.Clear();
        FoldingChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Opens the sections that hide a place in the text.</summary>
    public void Reveal(int offset)
    {
        int block = Markdown.IndexOf(offset);
        if (!IsHidden(block)) return;
        int level = int.MaxValue;
        for (int i = block; i >= 0; i--)
        {
            int own = LevelOf(Markdown.Blocks[i]);
            if (own == 0 || own >= level) continue;
            level = own;
            if (i < block) _folded.Remove(Markdown.Blocks[i]);
        }
        FindHidden();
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

    private void FindHidden()
    {
        _hidden.Clear();
        if (_folded.Count == 0) return;
        for (int i = 0; i < Markdown.Blocks.Count; i++)
        {
            if (Markdown.Blocks[i].Kind != BlockKind.Heading || !_folded.Contains(Markdown.Blocks[i])) continue;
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
            if (_folded.Remove(top)) (kept ??= []).Add(e.Change is { } change && start > change.Offset ? Math.Max(change.Offset, start + change.Delta) : start);
            start += top.Length;
        }
        if (kept is not null)
        {
            start = e.Start;
            foreach (var top in e.Added)
            {
                if (kept.Contains(start) && !top.IsPending && CanFold(top)) _folded.Add(top);
                start += top.Length;
            }
        }
        FindHidden();
    }
}
