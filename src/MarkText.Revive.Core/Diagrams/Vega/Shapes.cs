using System.Globalization;
using System.Text;

namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>Outlines of symbols, lines and slices, as the paths that d3-shape draws.</summary>
internal static class Shapes
{
    private static string N(double value) => Picture.N(value);

    /// <param name="size">Area of the square around the symbol.</param>
    public static string Symbol(string shape, double x, double y, double size)
    {
        double r = Math.Sqrt(Math.Max(0, size)) / 2, h = r * Math.Sqrt(3) / 2, s = r / 2.5;
        string P(params ReadOnlySpan<(double X, double Y)> points)
        {
            var path = new StringBuilder();
            foreach (var (px, py) in points) path.Append(path.Length == 0 ? 'M' : 'L').Append(N(x + px)).Append(',').Append(N(y + py));
            return path.Append('Z').ToString();
        }
        return shape switch
        {
            "circle" => $"M{N(x + r)},{N(y)}A{N(r)},{N(r)},0,1,1,{N(x - r)},{N(y)}A{N(r)},{N(r)},0,1,1,{N(x + r)},{N(y)}Z",
            "square" => P((-r, -r), (r, -r), (r, r), (-r, r)),
            "cross" => P((-r, -s), (-s, -s), (-s, -r), (s, -r), (s, -s), (r, -s), (r, s), (s, s), (s, r), (-s, r), (-s, s), (-r, s)),
            "diamond" => P((-r, 0), (0, -r), (r, 0), (0, r)),
            "triangle-up" or "triangle" => P((0, -h), (-r, h), (r, h)),
            "triangle-down" => P((0, h), (-r, -h), (r, -h)),
            "triangle-right" => P((h, 0), (-h, -r), (-h, r)),
            "triangle-left" => P((-h, 0), (h, -r), (h, r)),
            "stroke" => $"M{N(x - r)},{N(y)}L{N(x + r)},{N(y)}",
            "arrow" => P((r / 7, r), (r / 7, r / 7 - r / 2), (r / 2.5, r / 7 - r / 2), (0, -r), (-r / 2.5, r / 7 - r / 2), (-r / 7, r / 7 - r / 2), (-r / 7, r)),
            "wedge" => P((0, -h - (r - h) / 3), (-r / 4, h - (r - h) / 3), (r / 4, h - (r - h) / 3)),
            _ => throw new NotSupportedException($"The shape “{shape}” is not supported."),
        };
    }

    /// <summary>A slice of a ring. Angles begin at the top and grow clockwise.</summary>
    public static string Arc(double cx, double cy, double inner, double outer, double start, double end)
    {
        if (inner > outer) (inner, outer) = (outer, inner);
        if (start > end) (start, end) = (end, start);
        string At(double radius, double angle) => $"{N(cx + radius * Math.Sin(angle))},{N(cy - radius * Math.Cos(angle))}";
        if (end - start >= 2 * Math.PI - 1e-6)
        {
            string Ring(double radius, int sweep) => $"M{At(radius, 0)}A{N(radius)},{N(radius)},0,1,{sweep},{At(radius, Math.PI)}A{N(radius)},{N(radius)},0,1,{sweep},{At(radius, 0)}Z";
            return Ring(outer, 1) + (inner > 0.01 ? Ring(inner, 0) : "");
        }
        int isLarge = end - start > Math.PI ? 1 : 0;
        return $"M{At(outer, start)}A{N(outer)},{N(outer)},0,{isLarge},1,{At(outer, end)}" + (inner > 0.01 ? $"L{At(inner, end)}A{N(inner)},{N(inner)},0,{isLarge},0,{At(inner, start)}Z" : $"L{N(cx)},{N(cy)}Z");
    }

    /// <summary>A box whose corners can be rounded one by one, from the top left clockwise.</summary>
    public static string Box(double x, double y, double width, double height, double a, double b, double c, double d)
    {
        double most = Math.Min(width, height) / 2;
        (a, b, c, d) = (Math.Clamp(a, 0, most), Math.Clamp(b, 0, most), Math.Clamp(c, 0, most), Math.Clamp(d, 0, most));
        double right = x + width, bottom = y + height;
        static string Turn(double radius, double tx, double ty) => radius <= 0 ? "" : $"A{N(radius)},{N(radius)},0,0,1,{N(tx)},{N(ty)}";
        return $"M{N(x + a)},{N(y)}L{N(right - b)},{N(y)}{Turn(b, right, y + b)}L{N(right)},{N(bottom - c)}{Turn(c, right - c, bottom)}L{N(x + d)},{N(bottom)}{Turn(d, x, bottom - d)}L{N(x)},{N(y + a)}{Turn(a, x + a, y)}Z";
    }

    // ---- Lines through points ----------------------------------------------------------------------------------

    /// <summary>A piece of a line. Straight ones have no control points.</summary>
    private readonly record struct Piece((double X, double Y) End, (double X, double Y)? First = null, (double X, double Y)? Second = null);

    public static string Line(List<(double X, double Y)> points, string interpolation, bool isHorizontal)
    {
        var path = new StringBuilder();
        Append(path, points[0], Pieces(points, interpolation, isHorizontal), 'M');
        if (interpolation.EndsWith("-closed", StringComparison.Ordinal)) path.Append('Z');
        return path.ToString();
    }

    public static string Area(List<(double X, double Y)> top, List<(double X, double Y)> bottom, string interpolation, bool isHorizontal)
    {
        var path = new StringBuilder();
        Append(path, top[0], Pieces(top, interpolation, isHorizontal), 'M');
        var pieces = Pieces(bottom, interpolation, isHorizontal);
        var back = new List<Piece>();
        for (int i = pieces.Count - 1; i >= 0; i--) back.Add(new Piece(i == 0 ? bottom[0] : pieces[i - 1].End, pieces[i].Second, pieces[i].First));
        Append(path, bottom[^1], back, 'L');
        return path.Append('Z').ToString();
    }

    private static void Append(StringBuilder path, (double X, double Y) start, List<Piece> pieces, char command)
    {
        path.Append(CultureInfo.InvariantCulture, $"{command}{N(start.X)},{N(start.Y)}");
        foreach (var (end, first, second) in pieces)
        {
            if (first is { } a && second is { } b) path.Append(CultureInfo.InvariantCulture, $"C{N(a.X)},{N(a.Y)},{N(b.X)},{N(b.Y)},{N(end.X)},{N(end.Y)}");
            else path.Append(CultureInfo.InvariantCulture, $"L{N(end.X)},{N(end.Y)}");
        }
    }

    private static List<Piece> Pieces(List<(double X, double Y)> p, string interpolation, bool isHorizontal)
    {
        var pieces = new List<Piece>(p.Count);
        int last = p.Count - 1;
        switch (interpolation)
        {
            case "linear" or "linear-closed":
            case "basis" when last < 2:
                for (int i = 1; i <= last; i++) pieces.Add(new Piece(p[i]));
                break;
            case "step" or "step-before" or "step-after":
                for (int i = 1; i <= last; i++)
                {
                    var (a, b) = (p[i - 1], p[i]);
                    double part = interpolation == "step" ? 0.5 : interpolation == "step-before" ? 0 : 1;
                    if (isHorizontal)
                    {
                        double middle = a.Y + (b.Y - a.Y) * part;
                        pieces.Add(new Piece((a.X, middle)));
                        pieces.Add(new Piece((b.X, middle)));
                    }
                    else
                    {
                        double middle = a.X + (b.X - a.X) * part;
                        pieces.Add(new Piece((middle, a.Y)));
                        pieces.Add(new Piece((middle, b.Y)));
                    }
                    pieces.Add(new Piece(b));
                }
                break;
            case "monotone":
                Monotone(p, pieces, isHorizontal);
                break;
            case "basis":
                pieces.Add(new Piece(((5 * p[0].X + p[1].X) / 6, (5 * p[0].Y + p[1].Y) / 6)));
                for (int i = 1; i <= last; i++)
                {
                    var (a, b, c) = (p[i - 1], p[i], p[Math.Min(i + 1, last)]);
                    pieces.Add(new Piece(((a.X + 4 * b.X + c.X) / 6, (a.Y + 4 * b.Y + c.Y) / 6), ((2 * a.X + b.X) / 3, (2 * a.Y + b.Y) / 3), ((a.X + 2 * b.X) / 3, (a.Y + 2 * b.Y) / 3)));
                }
                pieces.Add(new Piece(p[last]));
                break;
            case "cardinal" or "catmull-rom" or "natural" or "bundle":
                for (int i = 1; i <= last; i++)
                {
                    var (before, a, b, after) = (p[Math.Max(0, i - 2)], p[i - 1], p[i], p[Math.Min(last, i + 1)]);
                    pieces.Add(new Piece(b, (a.X + (b.X - before.X) / 6, a.Y + (b.Y - before.Y) / 6), (b.X - (after.X - a.X) / 6, b.Y - (after.Y - a.Y) / 6)));
                }
                break;
            default: throw new NotSupportedException($"The interpolation “{interpolation}” is not supported.");
        }
        return pieces;
    }

    /// <summary>Smooth, but never higher or lower than the points (Steffen 1990, as in d3).</summary>
    private static void Monotone(List<(double X, double Y)> points, List<Piece> pieces, bool isHorizontal)
    {
        var p = isHorizontal ? points.ConvertAll(static q => (X: q.Y, Y: q.X)) : points;
        int last = p.Count - 1;
        var slope = new double[p.Count];
        double Rise(int i) => p[i + 1].X == p[i].X ? 0 : (p[i + 1].Y - p[i].Y) / (p[i + 1].X - p[i].X);
        for (int i = 1; i < last; i++)
        {
            double h0 = p[i].X - p[i - 1].X, h1 = p[i + 1].X - p[i].X, s0 = Rise(i - 1), s1 = Rise(i), middle = h0 + h1 == 0 ? 0 : (s0 * h1 + s1 * h0) / (h0 + h1);
            slope[i] = (Math.Sign(s0) + Math.Sign(s1)) * Math.Min(Math.Min(Math.Abs(s0), Math.Abs(s1)), 0.5 * Math.Abs(middle));
        }
        if (last == 1) slope[0] = slope[1] = Rise(0);
        else if (last > 1) (slope[0], slope[last]) = ((3 * Rise(0) - slope[1]) / 2, (3 * Rise(last - 1) - slope[last - 1]) / 2);
        for (int i = 1; i <= last; i++)
        {
            double dx = (p[i].X - p[i - 1].X) / 3;
            (double X, double Y) first = (p[i - 1].X + dx, p[i - 1].Y + dx * slope[i - 1]), second = (p[i].X - dx, p[i].Y - dx * slope[i]);
            pieces.Add(isHorizontal ? new Piece(points[i], (first.Y, first.X), (second.Y, second.X)) : new Piece(points[i], first, second));
        }
    }
}
