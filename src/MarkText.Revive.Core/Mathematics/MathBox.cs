namespace MarkText.Revive.Core.Mathematics;

/// <summary>Draws a formula. Lengths are in em of the formula, y grows downwards from the baseline.</summary>
public interface IMathCanvas
{
    void Glyph(ushort glyph, double x, double y, double size, string? color);
    void Text(string text, double x, double y, double size, bool isBold, bool isItalic, string? color);
    void Rectangle(double x, double y, double width, double height, string? color);
    void Line(double x1, double y1, double x2, double y2, double thickness, string? color);
}

/// <summary>Measures characters that the formula font does not have, in em.</summary>
public delegate (double Width, double Height, double Depth) MathTextMeasure(string text, bool isBold, bool isItalic);

public sealed class MathBox
{
    private readonly List<(MathBox Box, double X, double Y)> _children = [];
    private Action<IMathCanvas, double, double>? _draw;

    public double Width { get; internal set; }
    public double Height { get; internal set; }
    public double Depth { get; internal set; }

    /// <summary>How far a slanted character leans over its width.</summary>
    internal double Italic { get; set; }

    /// <summary>Set for a single character, whose scripts are placed by its shape rather than by its box.</summary>
    internal ushort? Character { get; set; }

    internal static MathBox Drawing(double width, double height, double depth, Action<IMathCanvas, double, double> draw) => new() { Width = width, Height = height, Depth = depth, _draw = draw };

    /// <summary>Puts a box with its baseline at y and grows to hold it vertically.</summary>
    internal void Add(MathBox box, double x, double y)
    {
        _children.Add((box, x, y));
        Height = Math.Max(Height, box.Height - y);
        Depth = Math.Max(Depth, box.Depth + y);
    }

    internal void Clear()
    {
        _children.Clear();
        _draw = null;
    }

    public void Draw(IMathCanvas canvas, double x = 0, double y = 0)
    {
        _draw?.Invoke(canvas, x, y);
        foreach (var (box, dx, dy) in _children) box.Draw(canvas, x + dx, y + dy);
    }
}

/// <summary>A formula that is ready to be drawn, or the reason why it cannot be.</summary>
public sealed class Formula
{
    private readonly MathNode? _node, _tag;
    private readonly string? _label;
    private readonly List<ReferenceNode> _references;

    private Formula(MathParser.Result parsed, bool isDisplay) => (_node, _tag, _label, Labels, _references, IsDisplay) = (parsed.Node, parsed.Tag, parsed.Label, parsed.Labels, parsed.References, isDisplay);
    private Formula(MathException e, bool isDisplay) => (Labels, _references, Error, ErrorPosition, IsDisplay) = ([], [], e.Message, e.Position, isDisplay);

    public string? Error { get; }

    /// <summary>How many of the running numbers of the document the formula takes.</summary>
    public int NumberCount => _node is null ? 0 : (_tag is NumberNode ? 1 : 0) + Numbered(_node).Sum(static a => a.Tags!.Count(static t => t is NumberNode));
    public int ErrorPosition { get; }
    public bool IsDisplay { get; }

    public static Formula Parse(string source, bool isDisplay)
    {
        try
        {
            return new Formula(MathParser.Parse(source, isDisplay), isDisplay);
        }
        catch (MathException e) { return new Formula(e, isDisplay); }
    }

    /// <summary>Names that other formulas can refer to.</summary>
    internal IReadOnlyList<EquationLabel> Labels { get; }

    /// <summary>The label of a formula that is nothing but a reference, so all of it can be a link.</summary>
    public string? OnlyReference => _node is ListNode { Items: [ReferenceNode reference] } ? reference.Label : null;

    /// <summary>Fills in the numbers that \ref and \eqref show.</summary>
    public Formula Resolve(Markdown.EquationLabels labels)
    {
        foreach (var reference in _references) reference.Target = labels.Find(reference.Label);
        return this;
    }

    /// <summary>The environments that can have numbers: those that do not stand inside of something else.</summary>
    internal static IEnumerable<ArrayNode> Numbered(MathNode node) =>
        node is ArrayNode { Tags: not null } array ? [array] : node is ListNode list ? list.Items.OfType<ArrayNode>().Where(static a => a.Tags is not null) : [];

    /// <param name="firstNumber">Number of the first equation that has one.</param>
    /// <returns>The formula, and what belongs to its right margin with the distance of each baseline from that of the formula.</returns>
    public (MathBox Body, List<(MathBox Box, double Y)> Tags) Layout(MathTextMeasure measure, int firstNumber = 1)
    {
        var layout = new MathLayout(measure);
        var body = layout.Build(_node!, IsDisplay ? MathStyle.Display : MathStyle.Text);
        var tags = new List<(MathBox, double)>();
        if (_tag is not null) tags.Add((layout.Build(_tag is NumberNode ? NumberNode.Of(firstNumber++) : _tag, MathStyle.Text), 0));
        foreach (var array in Numbered(_node!))
            for (int r = 0; r < array.Rows.Count; r++)
                if (array.Tags![r] is { } tag) tags.Add((layout.Build(tag is NumberNode ? NumberNode.Of(firstNumber++) : tag, MathStyle.Text), layout.BaselinesOf(array)[r]));
        return (body, tags);
    }

    /// <summary>MathML that browsers show without any script or font of ours.</summary>
    public string ToMathML(int firstNumber = 1) => MathMLWriter.Write(_node!, _tag, _label, IsDisplay, firstNumber);

    /// <summary>Id of the element in MathML that has a label.</summary>
    public static string IdOf(string label) => MathMLWriter.IdOf(label);
}

/// <summary>A name for an equation.</summary>
/// <param name="Index">Which of the numbers of its formula or block the equation has, if it has no tag.</param>
internal sealed record EquationLabel(string Name, int Index)
{
    public MathNode? Tag { get; init; }

    /// <summary>Tells tags apart.</summary>
    public string? TagText { get; init; }
    public bool Equals(EquationLabel? other) => other is not null && (Name, Index, TagText) == (other.Name, other.Index, other.TagText);
    public override int GetHashCode() => HashCode.Combine(Name, Index, TagText);
}
