namespace MarkText.Revive.Core.Text;

/// <summary>One contiguous replacement, expressed in the coordinates of the document before the change.</summary>
public readonly record struct TextChange(int Offset, int RemovedLength, int InsertedLength)
{
    public int Delta => InsertedLength - RemovedLength;

    /// <summary>Maps an offset across the change. Positions inside the removed range collapse to its start or end.</summary>
    public int Map(int offset, bool stickToEnd = true)
    {
        if (offset < Offset || (offset == Offset && !stickToEnd)) return offset;
        if (offset >= Offset + RemovedLength) return offset + Delta;
        return stickToEnd ? Offset + InsertedLength : Offset;
    }
}

public readonly record struct Selection(int Anchor, int Active)
{
    public int Start => Math.Min(Anchor, Active);
    public int End => Math.Max(Anchor, Active);
    public int Length => End - Start;
    public bool IsEmpty => Anchor == Active;
    public static Selection At(int offset) => new(offset, offset);
}

public enum EditKind { Other, Typing, Deleting, Composition }

public sealed class TextChangedEventArgs(Rope before, Rope after, TextChange change) : EventArgs
{
    public Rope Before { get; } = before;
    public Rope After { get; } = after;
    public TextChange Change { get; } = change;
}

/// <summary>
/// Mutable document over an immutable <see cref="Rope"/>, with grouped undo. Undo records hold only the replaced rope
/// slices (which share storage with the document), never a copy of the whole text.
/// </summary>
public sealed class TextDocument
{
    private readonly record struct Edit(int Offset, Rope Removed, Rope Inserted);

    private sealed class UndoUnit
    {
        public readonly List<Edit> Edits = [];
        public Selection Before;
        public Selection After;
        public EditKind Kind;
        public long Timestamp;
        public bool Sealed;
    }

    private const int MaxUndoUnits = 10_000;
    private const int MergeWindowMs = 1000;

    private readonly List<UndoUnit> _undo = [];
    private readonly List<UndoUnit> _redo = [];
    private UndoUnit? _open;
    private int _groupDepth;
    private Rope _saved;

    public TextDocument(Rope? text = null)
    {
        Text = text ?? Rope.Empty;
        _saved = Text;
    }

    public Rope Text { get; private set; }
    public int Version { get; private set; }
    public int Length => Text.Length;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>The caret and selection owner reports its state here so undo can restore it.</summary>
    public Func<Selection>? SelectionProvider { get; set; }

    /// <summary>Tests replace the clock to make undo grouping deterministic.</summary>
    public Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    public event EventHandler<TextChangedEventArgs>? Changed;

    public bool IsModified => !ReferenceEquals(_saved, Text) && !_saved.ContentEquals(Text);

    public void MarkSaved() => _saved = Text;
    public void MarkSaved(Rope snapshot) => _saved = snapshot;

    public void MarkUnsaved() => _saved = Rope.From("\0unsaved");

    public IDisposable Group(EditKind kind = EditKind.Other)
    {
        if (_groupDepth++ == 0)
        {
            _open = new UndoUnit { Before = CurrentSelection(), Kind = kind, Timestamp = Clock() };
        }
        return new GroupScope(this);
    }

    private sealed class GroupScope(TextDocument owner) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            owner.EndGroup();
        }
    }

    private void EndGroup()
    {
        if (--_groupDepth > 0) return;
        var unit = _open!;
        _open = null;
        if (unit.Edits.Count == 0) return;
        unit.After = CurrentSelection();
        Push(unit);
    }

    private Selection CurrentSelection() => SelectionProvider?.Invoke() ?? default;

    public void Replace(int offset, int removed, string inserted, EditKind kind = EditKind.Other) =>
        Replace(offset, removed, Rope.From(inserted), kind);

    public void Insert(int offset, string text, EditKind kind = EditKind.Other) => Replace(offset, 0, Rope.From(text), kind);

    public void Delete(int offset, int length, EditKind kind = EditKind.Other) => Replace(offset, length, Rope.Empty, kind);

    public void Replace(int offset, int removed, Rope inserted, EditKind kind = EditKind.Other)
    {
        if (removed == 0 && inserted.Length == 0) return;
        using (Group(kind))
        {
            var old = Text.Slice(offset, removed);
            _open!.Edits.Add(new Edit(offset, old, inserted));
            Apply(offset, removed, inserted);
        }
    }

    private void Apply(int offset, int removed, Rope inserted)
    {
        var before = Text;
        Text = before.Replace(offset, removed, inserted);
        Version++;
        Changed?.Invoke(this, new TextChangedEventArgs(before, Text, new TextChange(offset, removed, inserted.Length)));
    }

    /// <summary>Stops the next keystroke from joining the previous undo step, for example after the caret moved.</summary>
    public void SealUndo()
    {
        if (_undo.Count > 0) _undo[^1].Sealed = true;
    }

    /// <summary>Like <see cref="SealUndo"/>, but does nothing while an edit is in progress and moves the caret itself.</summary>
    public void SealUndoAfterMove()
    {
        if (_groupDepth == 0) SealUndo();
    }

    /// <summary>Records where the caret ended up when the owner moves it after the edit itself.</summary>
    public void UpdateLastSelection(Selection selection)
    {
        if (_groupDepth == 0 && _undo.Count > 0) _undo[^1].After = selection;
    }

    private void Push(UndoUnit unit)
    {
        _redo.Clear();
        if (_undo.Count > 0 && TryMerge(_undo[^1], unit)) return;
        _undo.Add(unit);
        if (_undo.Count > MaxUndoUnits) _undo.RemoveRange(0, MaxUndoUnits / 10);
    }

    private static bool TryMerge(UndoUnit last, UndoUnit next)
    {
        if (last.Sealed || last.Kind != next.Kind || next.Edits.Count != 1 || last.Edits.Count == 0) return false;
        if (next.Timestamp - last.Timestamp > MergeWindowMs) return false;
        var previous = last.Edits[^1];
        var edit = next.Edits[0];
        switch (next.Kind)
        {
            case EditKind.Typing:
                if (edit.Removed.Length != 0 || edit.Offset != previous.Offset + previous.Inserted.Length) return false;
                // A word boundary ends the step so undo steps back word by word.
                if (edit.Inserted.Length > 0 && previous.Inserted.Length > 0 &&
                    char.IsWhiteSpace(edit.Inserted[0]) && !char.IsWhiteSpace(previous.Inserted[previous.Inserted.Length - 1]))
                    return false;
                last.Edits[^1] = previous with { Inserted = Rope.Concat(previous.Inserted, edit.Inserted) };
                break;
            case EditKind.Deleting:
                if (edit.Inserted.Length != 0 || previous.Inserted.Length != 0) return false;
                if (edit.Offset + edit.Removed.Length == previous.Offset)
                    last.Edits[^1] = new Edit(edit.Offset, Rope.Concat(edit.Removed, previous.Removed), Rope.Empty);
                else if (edit.Offset == previous.Offset)
                    last.Edits[^1] = previous with { Removed = Rope.Concat(previous.Removed, edit.Removed) };
                else return false;
                break;
            default:
                return false;
        }
        last.After = next.After;
        last.Timestamp = next.Timestamp;
        return true;
    }

    public Selection? Undo()
    {
        if (_undo.Count == 0 || _groupDepth > 0) return null;
        var unit = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        for (int i = unit.Edits.Count - 1; i >= 0; i--)
        {
            var edit = unit.Edits[i];
            Apply(edit.Offset, edit.Inserted.Length, edit.Removed);
        }
        unit.Sealed = true;
        _redo.Add(unit);
        return unit.Before;
    }

    public Selection? Redo()
    {
        if (_redo.Count == 0 || _groupDepth > 0) return null;
        var unit = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        foreach (var edit in unit.Edits) Apply(edit.Offset, edit.Removed.Length, edit.Inserted);
        _undo.Add(unit);
        return unit.After;
    }

    public void ClearUndo()
    {
        _undo.Clear();
        _redo.Clear();
    }

    /// <summary>Characters kept alive only by undo history. Used by the memory tests.</summary>
    public long UndoCharacters => _undo.Concat(_redo).Sum(u => u.Edits.Sum(e => (long)e.Removed.Length + e.Inserted.Length));
}
