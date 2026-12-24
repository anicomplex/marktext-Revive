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

    private Formula(MathNode? node, MathNode? tag, string? error, int errorPosition, bool isDisplay) =>
        (_node, _tag, Error, ErrorPosition, IsDisplay) = (node, tag, error, errorPosition, isDisplay);

    public string? Error { get; }
    public int ErrorPosition { get; }
    public bool IsDisplay { get; }

    public static Formula Parse(string source, bool isDisplay)
    {
        try
        {
            var (node, tag) = MathParser.Parse(source, isDisplay);
            return new Formula(node, tag, null, 0, isDisplay);
        }
        catch (MathException e) { return new Formula(null, null, e.Message, e.Position, isDisplay); }
    }

    public (MathBox Body, MathBox? Tag) Layout(MathTextMeasure measure)
    {
        var layout = new MathLayout(measure);
        return (layout.Build(_node!, IsDisplay ? MathStyle.Display : MathStyle.Text), _tag is null ? null : layout.Build(_tag, MathStyle.Text));
    }

    /// <summary>MathML that browsers show without any script or font of ours.</summary>
    public string ToMathML() => MathMLWriter.Write(_node!, _tag, IsDisplay);
}
