using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Automation.Text;

namespace MarkText.Revive.Editor;

/// <summary>
/// The document as screen readers and other assistive technology see it: a text with a selection. Positions are offsets
/// of the Markdown source, so what is read out is the source as well.
/// </summary>
internal sealed class EditorAutomationPeer(EditorView view) : FrameworkElementAutomationPeer(view), ITextProvider
{
    internal EditorView View => view;
    internal EditorSession Session => view.Session;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Document;
    protected override string GetClassNameCore() => nameof(EditorView);
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;
    protected override bool IsKeyboardFocusableCore() => true;
    public override object? GetPattern(PatternInterface pattern) => pattern == PatternInterface.Text ? this : base.GetPattern(pattern);

    internal IRawElementProviderSimple Provider => ProviderFromPeer(this);
    internal Point ToScreen(Point point) => PresentationSource.FromVisual(view) is null ? point : view.PointToScreen(point);

    // ---- ITextProvider -----------------------------------------------------------------------------------------

    public ITextRangeProvider DocumentRange => new EditorRange(this, 0, Session.Text.Length);
    public SupportedTextSelection SupportedTextSelection => SupportedTextSelection.Single;
    public ITextRangeProvider[] GetSelection() => [new EditorRange(this, Session.Selection.Start, Session.Selection.End)];
    public ITextRangeProvider RangeFromChild(IRawElementProviderSimple childElement) => DocumentRange;

    public ITextRangeProvider[] GetVisibleRanges()
    {
        view.EnsureValid();
        var placed = view.PlacedUnits;
        return placed.Count == 0 ? [] : [new EditorRange(this, placed[0].Origin + placed[0].Unit.Start, placed[^1].Origin + placed[^1].Unit.End)];
    }

    public ITextRangeProvider RangeFromPoint(Point screenLocation)
    {
        int offset = view.HitTest(view.PointFromScreen(screenLocation)).Offset;
        return new EditorRange(this, offset, offset);
    }
}

internal sealed class EditorRange(EditorAutomationPeer peer, int start, int end) : ITextRangeProvider
{
    private int _start = start, _end = Math.Max(start, end);

    private EditorSession Session => peer.Session;
    private int Length => Session.Text.Length;

    /// <summary>The text may have become shorter since the range was made.</summary>
    private void Clamp() => (_start, _end) = (Math.Clamp(_start, 0, Length), Math.Clamp(_end, _start > Length ? Length : Math.Max(0, _start), Length));

    public ITextRangeProvider Clone() => new EditorRange(peer, _start, _end);
    public bool Compare(ITextRangeProvider range) => range is EditorRange other && (other._start, other._end) == (_start, _end);
    public int CompareEndpoints(TextPatternRangeEndpoint endpoint, ITextRangeProvider targetRange, TextPatternRangeEndpoint targetEndpoint) => At(endpoint).CompareTo(((EditorRange)targetRange).At(targetEndpoint));
    private int At(TextPatternRangeEndpoint endpoint) => endpoint == TextPatternRangeEndpoint.Start ? _start : _end;

    // ---- Units -------------------------------------------------------------------------------------------------

    private (int Start, int End) Around(int offset, TextUnit unit)
    {
        offset = Math.Clamp(offset, 0, Length);
        switch (unit)
        {
            case TextUnit.Character or TextUnit.Format:
            {
                if (offset == Length) return (offset, offset);
                if (offset > 0 && char.IsLowSurrogate(Session.Text[offset]) && char.IsHighSurrogate(Session.Text[offset - 1])) offset--;
                string near = Session.Text.ToString(offset, Math.Min(64, Length - offset));
                return (offset, offset + Math.Max(1, System.Globalization.StringInfo.GetNextTextElementLength(near)));
            }
            case TextUnit.Word:
            {
                var (from, to) = Session.WordAt(offset);
                // Space and what lies between two blocks is no part of a word, but it has to be passed.
                return offset >= from && offset < to ? (from, to) : Around(offset, TextUnit.Character);
            }
            case TextUnit.Line:
                return peer.View.LineAround(offset) ?? SourceLine(offset);
            case TextUnit.Paragraph:
                return SourceLine(offset);
            default:
                return (0, Length);
        }
    }

    private (int Start, int End) SourceLine(int offset)
    {
        int line = Session.Text.LineOf(offset);
        return (Session.Text.LineStart(line), line + 1 < Session.Text.LineCount ? Session.Text.LineStart(line + 1) : Length);
    }

    private int Step(int offset, TextUnit unit, bool forwards)
    {
        if (forwards) return Around(offset, unit) is var (_, end) && end > offset ? end : Math.Min(Length, offset + 1);
        return offset == 0 ? 0 : Around(offset - 1, unit).Start;
    }

    public void ExpandToEnclosingUnit(TextUnit unit)
    {
        Clamp();
        (_start, _end) = Around(_start, unit);
    }

    public int Move(TextUnit unit, int count)
    {
        Clamp();
        bool wasEmpty = _start == _end;
        int at = Around(_start, unit).Start, moved = 0;
        while (moved != count)
        {
            int next = Step(at, unit, count > 0);
            if (next == at || count > 0 && next >= Length && unit != TextUnit.Character) break;
            at = next;
            moved += Math.Sign(count);
        }
        (_start, _end) = wasEmpty ? (at, at) : Around(at, unit);
        return moved;
    }

    public int MoveEndpointByUnit(TextPatternRangeEndpoint endpoint, TextUnit unit, int count)
    {
        Clamp();
        int at = At(endpoint), moved = 0;
        while (moved != count)
        {
            int next = Step(at, unit, count > 0);
            if (next == at) break;
            at = next;
            moved += Math.Sign(count);
        }
        Set(endpoint, at);
        return moved;
    }

    public void MoveEndpointByRange(TextPatternRangeEndpoint endpoint, ITextRangeProvider targetRange, TextPatternRangeEndpoint targetEndpoint) => Set(endpoint, ((EditorRange)targetRange).At(targetEndpoint));

    private void Set(TextPatternRangeEndpoint endpoint, int offset)
    {
        if (endpoint == TextPatternRangeEndpoint.Start) (_start, _end) = (offset, Math.Max(offset, _end));
        else (_start, _end) = (Math.Min(_start, offset), offset);
    }

    // ---- Content -----------------------------------------------------------------------------------------------

    public string GetText(int maxLength)
    {
        Clamp();
        int length = _end - _start;
        return Session.Text.ToString(_start, maxLength < 0 ? length : Math.Min(length, maxLength));
    }

    public double[] GetBoundingRectangles()
    {
        Clamp();
        var result = new List<double>();
        foreach (var bounds in peer.View.BoundsOf(_start, _end))
        {
            Point from = peer.ToScreen(bounds.TopLeft), to = peer.ToScreen(bounds.BottomRight);
            result.AddRange([from.X, from.Y, Math.Max(1, to.X - from.X), to.Y - from.Y]);
        }
        return [.. result];
    }

    public ITextRangeProvider? FindText(string text, bool backward, bool ignoreCase)
    {
        Clamp();
        string all = GetText(-1);
        var comparison = ignoreCase ? StringComparison.CurrentCultureIgnoreCase : StringComparison.CurrentCulture;
        int at = backward ? all.LastIndexOf(text, comparison) : all.IndexOf(text, comparison);
        return at < 0 ? null : new EditorRange(peer, _start + at, _start + at + text.Length);
    }

    public ITextRangeProvider? FindAttribute(int attribute, object value, bool backward) => null;

    public object? GetAttributeValue(int attribute)
    {
        if (attribute == TextPatternIdentifiers.IsReadOnlyAttribute.Id) return Session.IsReadOnly;
        if (attribute == TextPatternIdentifiers.FontSizeAttribute.Id) return peer.View.Palette.FontSize * 0.75;
        return AutomationElementIdentifiers.NotSupported;
    }

    public IRawElementProviderSimple[] GetChildren() => [];
    public IRawElementProviderSimple GetEnclosingElement() => peer.Provider;

    public void Select()
    {
        Clamp();
        peer.View.Execute(s => s.Select(_start, _end));
    }

    public void AddToSelection() => throw new InvalidOperationException();
    public void RemoveFromSelection() => throw new InvalidOperationException();

    public void ScrollIntoView(bool alignToTop)
    {
        Clamp();
        peer.View.ScrollToOffset(_start);
    }
}
