using System.Globalization;
using System.Net;
using System.Text;

namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>A part of a chart as SVG, with the room it takes.</summary>
internal sealed class Picture
{
    private readonly StringBuilder _svg = new();

    public double Left { get; private set; } = double.PositiveInfinity;
    public double Top { get; private set; } = double.PositiveInfinity;
    public double Right { get; private set; } = double.NegativeInfinity;
    public double Bottom { get; private set; } = double.NegativeInfinity;
    public string Svg => _svg.ToString();

    public static string N(double value) => Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);
    public static string Escape(string text) => WebUtility.HtmlEncode(text);

    /// <summary>About as wide as the characters of a common sans-serif font are, in units of its size.</summary>
    public static double Measure(string text, double size, bool isBold = false)
    {
        double width = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            width += rune.Value switch
            {
                'i' or 'l' or 'j' or 'I' or '|' or '\'' or '.' or ',' or ':' or ';' or '!' => 0.26,
                'f' or 't' or 'r' or '(' or ')' or '[' or ']' or '-' or ' ' or '/' => 0.32,
                'm' or 'M' or 'W' or '%' or '@' => 0.87,
                'w' => 0.74,
                >= '0' and <= '9' => 0.56,
                >= 'A' and <= 'Z' => 0.67,
                < 0x1100 => 0.56,
                _ => 1,
            };
        }
        return width * size * (isBold ? 1.07 : 1);
    }

    public void Include(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) return;
        (Left, Top, Right, Bottom) = (Math.Min(Left, x), Math.Min(Top, y), Math.Max(Right, x), Math.Max(Bottom, y));
    }

    public void Add(Picture other, double x, double y)
    {
        if (other._svg.Length == 0) return;
        if (x == 0 && y == 0) _svg.Append(other._svg);
        else _svg.Append(CultureInfo.InvariantCulture, $"<g transform=\"translate({N(x)},{N(y)})\">").Append(other._svg).Append("</g>");
        Include(x + other.Left, y + other.Top);
        Include(x + other.Right, y + other.Bottom);
    }

    /// <summary>The program that shows the picture has work with every shape, too.</summary>
    private static void Count(int length) => Effort.Spend(200 + length);

    public void Raw(string svg)
    {
        Count(svg.Length);
        _svg.Append(svg);
    }

    public void Line(double x1, double y1, double x2, double y2, string stroke, double width = 1, string more = "")
    {
        Count(0);
        _svg.Append(CultureInfo.InvariantCulture, $"<line x1=\"{N(x1)}\" y1=\"{N(y1)}\" x2=\"{N(x2)}\" y2=\"{N(y2)}\" stroke=\"{Escape(stroke)}\" stroke-width=\"{N(width)}\"{more}/>");
        Include(x1, y1);
        Include(x2, y2);
    }

    /// <param name="paint">Attributes for fill and stroke, with a space before each.</param>
    public void Box(double x, double y, double width, double height, string paint, double radius = 0)
    {
        Count(0);
        _svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{N(x)}\" y=\"{N(y)}\" width=\"{N(width)}\" height=\"{N(height)}\"{(radius > 0 ? $" rx=\"{N(radius)}\"" : "")}{paint}/>");
        Include(x, y);
        Include(x + width, y + height);
    }

    public void Path(string data, string paint)
    {
        Count(data.Length);
        _svg.Append(CultureInfo.InvariantCulture, $"<path d=\"{data}\"{paint}/>");
    }

    /// <param name="anchor">0 when x is the start of the text, 0.5 for its middle and 1 for its end.</param>
    /// <param name="baseline">Which part of the line stands at y: "top", "middle", "bottom" or "alphabetic".</param>
    public void Text(string text, double x, double y, double size, string color, double anchor = 0, string baseline = "alphabetic", bool isBold = false, double angle = 0, string more = "")
    {
        Count(text.Length);
        var lines = text.Split('\n');
        double drop = baseline switch { "top" or "line-top" => 0.79 * size, "middle" => 0.3 * size, "bottom" or "line-bottom" => -0.21 * size, _ => 0 };
        if (lines.Length > 1 && baseline == "middle") drop -= (lines.Length - 1) * size * 0.58;
        double turn = angle * Math.PI / 180, longest = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            double down = Math.Round(drop + i * size * 1.16);
            string place = angle == 0 ? $"x=\"{N(x)}\" y=\"{N(y + down)}\"" : $"transform=\"translate({N(x)},{N(y)}) rotate({N(angle)})\" y=\"{N(down)}\"";
            _svg.Append(CultureInfo.InvariantCulture, $"<text {place} text-anchor=\"{(anchor == 0 ? "start" : anchor == 1 ? "end" : "middle")}\" font-size=\"{N(size)}\" fill=\"{Escape(color)}\"{(isBold ? " font-weight=\"700\"" : "")}{more}>{Escape(lines[i])}</text>");
            longest = Math.Max(longest, Measure(lines[i], size, isBold));
        }
        double top = drop - 0.79 * size, bottom = drop + 0.21 * size + (lines.Length - 1) * size * 1.16;
        foreach (double dx in (double[])[-anchor * longest, (1 - anchor) * longest])
            foreach (double dy in (double[])[top, bottom]) Include(x + dx * Math.Cos(turn) - dy * Math.Sin(turn), y + dx * Math.Sin(turn) + dy * Math.Cos(turn));
    }
}
