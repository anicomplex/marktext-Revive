using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace MarkText.Revive.Editor;

/// <summary>
/// Turns the static part of SVG into WPF drawings, for diagrams and for picture files. Nothing outside of the file is
/// ever loaded, and scripts, animations and filters have no meaning here.
/// </summary>
internal sealed partial class Svg
{
    private const int MostElements = 200_000, DeepestNesting = 60;

    private readonly Dictionary<string, XElement> _byId = [];
    private readonly List<(string Selector, Dictionary<string, string> Declarations, int Weight)> _rules = [];
    private readonly SvgOptions _options;
    private readonly double _viewWidth, _viewHeight;
    private int _count;

    public sealed record SvgOptions(Brush? CurrentColor = null, FontFamily? Font = null);

    /// <summary>Inherited state while walking down the tree.</summary>
    private sealed record State
    {
        public string Fill = "black", Stroke = "none", Color = "black", FontFamily = "", FontWeight = "normal", FontStyle = "normal", Anchor = "start", Baseline = "auto", LineCap = "butt", LineJoin = "miter", FillRule = "nonzero", Dashes = "none";
        public string MarkerStart = "none", MarkerMid = "none", MarkerEnd = "none", Decoration = "none";
        public double StrokeWidth = 1, FillOpacity = 1, StrokeOpacity = 1, FontSize = 16, MiterLimit = 4, DashOffset;
        public bool IsVisible = true;
    }

    public static bool LooksLikeSvg(byte[] bytes)
    {
        string head = System.Text.Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 4096));
        return head.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith('<') && head.Contains("<svg", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Typeface s_hand = new(Fonts.Family(Core.Diagrams.DiagramColors.HandFonts, "Open Sans", false), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    /// <summary>Width of a line in the font for hand-drawn diagrams, in units of the font size.</summary>
    public static double MeasureHand(string line) => new FormattedText(line, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_hand, 100, Brushes.Black, 1).Width / 100;

    /// <summary>Draws a file. The result is frozen, so this may run on any thread.</summary>
    public static (Drawing Drawing, Size Size) Render(string svg, SvgOptions? options = null)
    {
        using var reader = XmlReader.Create(new StringReader(svg), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersFromEntities = 1 << 20 });
        var root = XDocument.Load(reader).Root ?? throw new FormatException("The picture is empty.");
        if (root.Name.LocalName != "svg") throw new FormatException("This is not an SVG picture.");
        var instance = new Svg(root, options ?? new SvgOptions());
        var size = new Size(instance._viewWidth, instance._viewHeight);
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.PushClip(new RectangleGeometry(new Rect(size)));
            // Keeps empty margins, which a drawing would lose otherwise.
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(size));
            instance.Viewport(dc, root, new State(), size.Width, size.Height, 0);
        }
        group.Freeze();
        return (group, size);
    }

    private Svg(XElement root, SvgOptions options)
    {
        _options = options;
        foreach (var element in root.DescendantsAndSelf())
        {
            if (++_count > MostElements) throw new FormatException("The picture is too complex.");
            if (element.Attribute("id")?.Value is { } id) _byId.TryAdd(id, element);
            if (element.Name.LocalName == "style") ReadStyles(element.Value);
        }
        _count = 0;
        var box = ViewBox(root);
        double? width = Length(root.Attribute("width")?.Value, null), height = Length(root.Attribute("height")?.Value, null);
        if (box is { } b)
        {
            (width, height) = (width, height) switch
            {
                (null, null) => (b.Width, b.Height),
                (null, { } h) => (h * b.Width / Math.Max(1e-6, b.Height), h),
                ({ } w, null) => (w, w * b.Height / Math.Max(1e-6, b.Width)),
                _ => (width, height),
            };
        }
        _viewWidth = Math.Clamp(width ?? 300, 1, 20000);
        _viewHeight = Math.Clamp(height ?? 150, 1, 20000);
    }

    // ---- Styles ------------------------------------------------------------------------------------------------

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)] private static partial Regex Comments();
    [GeneratedRegex(@"([^{}]+)\{([^{}]*)\}")] private static partial Regex Rules();
    [GeneratedRegex(@"[+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?")] private static partial Regex NumberPattern();
    [GeneratedRegex(@"(\w+)\s*\(([^)]*)\)")] private static partial Regex Functions();

    private void ReadStyles(string css)
    {
        foreach (Match rule in Rules().Matches(Comments().Replace(css, "")))
        {
            var declarations = Declarations(rule.Groups[2].Value);
            foreach (string selector in rule.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (selector.StartsWith('@') || selector.Contains(':')) continue;
                _rules.Add((selector, declarations, selector.Count(static c => c == '#') * 100 + selector.Count(static c => c is '.' or '[') * 10));
            }
        }
        // A stable sort keeps the later of two equal rules in front.
        var sorted = _rules.OrderBy(static r => r.Weight).ToList();
        _rules.Clear();
        _rules.AddRange(sorted);
    }

    private static Dictionary<string, string> Declarations(string text)
    {
        var result = new Dictionary<string, string>();
        foreach (string part in text.Split(';'))
        {
            int colon = part.IndexOf(':');
            if (colon > 0) result[part[..colon].Trim()] = part[(colon + 1)..].Replace("!important", "", StringComparison.Ordinal).Trim();
        }
        return result;
    }

    private static bool Matches(XElement element, string selector)
    {
        var parts = selector.Replace(">", " ", StringComparison.Ordinal).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        XElement? at = element;
        for (int i = parts.Length - 1; i >= 0; i--)
        {
            if (i == parts.Length - 1)
            {
                if (!MatchesSimple(element, parts[i])) return false;
                at = element.Parent;
                continue;
            }
            while (at is not null && !MatchesSimple(at, parts[i])) at = at.Parent;
            if (at is null) return false;
            at = at.Parent;
        }
        return parts.Length > 0;
    }

    private static bool MatchesSimple(XElement element, string selector)
    {
        int i = 0;
        while (i < selector.Length)
        {
            char kind = selector[i];
            int start = kind is '.' or '#' ? i + 1 : i, end = start;
            while (end < selector.Length && selector[end] is not ('.' or '#' or '[')) end++;
            string name = selector[start..end];
            if (kind == '[') return false;
            bool matches = kind switch
            {
                '.' => (element.Attribute("class")?.Value ?? "").Split(' ').Contains(name),
                '#' => element.Attribute("id")?.Value == name,
                _ => name == "*" || element.Name.LocalName == name,
            };
            if (!matches) return false;
            i = Math.Max(end, i + 1);
        }
        return true;
    }

    private Dictionary<string, string> StyleOf(XElement element)
    {
        var result = new Dictionary<string, string>();
        foreach (var attribute in element.Attributes()) if (!attribute.IsNamespaceDeclaration) result[attribute.Name.LocalName] = attribute.Value;
        foreach (var (selector, declarations, _) in _rules)
            if (Matches(element, selector)) foreach (var (name, value) in declarations) result[name] = value;
        if (element.Attribute("style")?.Value is { } style) foreach (var (name, value) in Declarations(style)) result[name] = value;
        return result;
    }

    private State Apply(State state, Dictionary<string, string> style)
    {
        var next = state with { };
        foreach (var (name, raw) in style)
        {
            string value = raw.Trim();
            if (value == "inherit") continue;
            switch (name)
            {
                case "fill": next.Fill = value; break;
                case "stroke": next.Stroke = value; break;
                case "color": next.Color = value; break;
                case "stroke-width": next.StrokeWidth = Length(value, 100) ?? next.StrokeWidth; break;
                case "fill-opacity": next.FillOpacity = Opacity(value); break;
                case "stroke-opacity": next.StrokeOpacity = Opacity(value); break;
                case "stroke-dasharray": next.Dashes = value; break;
                case "stroke-dashoffset": next.DashOffset = Length(value, 100) ?? 0; break;
                case "stroke-linecap": next.LineCap = value; break;
                case "stroke-linejoin": next.LineJoin = value; break;
                case "stroke-miterlimit": next.MiterLimit = Length(value, null) ?? 4; break;
                case "fill-rule": next.FillRule = value; break;
                case "font-family": next.FontFamily = value; break;
                case "font-weight": next.FontWeight = value; break;
                case "font-style": next.FontStyle = value; break;
                case "font-size": next.FontSize = value.EndsWith('%') || value.EndsWith("em", StringComparison.Ordinal) ? Relative(value, state.FontSize) : Length(value, null) ?? state.FontSize; break;
                case "text-anchor": next.Anchor = value; break;
                case "dominant-baseline" or "alignment-baseline": next.Baseline = value; break;
                case "text-decoration": next.Decoration = value; break;
                case "marker-start": next.MarkerStart = value; break;
                case "marker-mid": next.MarkerMid = value; break;
                case "marker-end": next.MarkerEnd = value; break;
                case "marker": next.MarkerStart = next.MarkerMid = next.MarkerEnd = value; break;
                case "visibility": next.IsVisible = value == "visible"; break;
            }
        }
        return next;
    }

    private static double Relative(string value, double of)
    {
        var match = NumberPattern().Match(value);
        if (!match.Success) return of;
        double number = double.Parse(match.Value, CultureInfo.InvariantCulture);
        return value.EndsWith('%') ? number / 100 * of : value.EndsWith("rem", StringComparison.Ordinal) ? number * 16 : number * of;
    }

    private static double Opacity(string value) => Math.Clamp(Relative(value.EndsWith('%') ? value : value + "em", 1), 0, 1);

    /// <param name="percentOf">What a percentage refers to, or null where it says nothing about the size.</param>
    private static double? Length(string? value, double? percentOf)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var match = NumberPattern().Match(value);
        if (!match.Success || !double.TryParse(match.Value, CultureInfo.InvariantCulture, out double number)) return null;
        return value[(match.Index + match.Length)..].Trim() switch
        {
            "" or "px" => number, "%" => percentOf * number / 100, "pt" => number * 4 / 3, "pc" => number * 16, "mm" => number * 96 / 25.4, "cm" => number * 96 / 2.54, "in" => number * 96, "em" or "rem" => number * 16, "ex" => number * 8, _ => number,
        };
    }

    private double Get(Dictionary<string, string> style, string name, double fallback, bool isVertical = false) =>
        style.TryGetValue(name, out var value) ? Length(value, isVertical ? _viewHeight : _viewWidth) ?? fallback : fallback;

    private static Rect? ViewBox(XElement element)
    {
        if (element.Attribute("viewBox")?.Value is not { } text) return null;
        var numbers = Numbers(text);
        return numbers.Count >= 4 && numbers[2] > 0 && numbers[3] > 0 ? new Rect(numbers[0], numbers[1], numbers[2], numbers[3]) : null;
    }

    private static List<double> Numbers(string text)
    {
        var result = new List<double>();
        foreach (Match match in NumberPattern().Matches(text)) if (double.TryParse(match.Value, CultureInfo.InvariantCulture, out double number)) result.Add(number);
        return result;
    }

    private static Transform? TransformOf(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var matrix = Matrix.Identity;
        foreach (Match match in Functions().Matches(text))
        {
            var n = Numbers(match.Groups[2].Value);
            if (n.Count == 0) continue;
            var next = Matrix.Identity;
            switch (match.Groups[1].Value)
            {
                case "translate": next.Translate(n[0], n.Count > 1 ? n[1] : 0); break;
                case "scale": next.Scale(n[0], n.Count > 1 ? n[1] : n[0]); break;
                case "rotate" when n.Count >= 3: next.RotateAt(n[0], n[1], n[2]); break;
                case "rotate": next.Rotate(n[0]); break;
                case "skewX": next.Skew(n[0], 0); break;
                case "skewY": next.Skew(0, n[0]); break;
                case "matrix" when n.Count >= 6: next = new Matrix(n[0], n[1], n[2], n[3], n[4], n[5]); break;
            }
            matrix.Prepend(next);
        }
        return matrix.IsIdentity ? null : new MatrixTransform(matrix);
    }

    // ---- Brushes -----------------------------------------------------------------------------------------------

    private static Color? ColorOf(string value) => Rgba.Parse(value) is { } c ? Color.FromArgb(c.A, c.R, c.G, c.B) : null;

    private Brush? BrushOf(string paint, double opacity, State state, Rect bounds)
    {
        paint = paint.Trim();
        if (paint is "none" or "transparent" or "" || opacity <= 0) return null;
        if (paint is "currentColor" or "currentcolor" or "context-stroke" or "context-fill")
        {
            if (state.Color == "black" && _options.CurrentColor is { } current) return current;
            paint = state.Color;
        }
        if (paint.StartsWith("url(", StringComparison.Ordinal))
        {
            int close = paint.IndexOf(')');
            if (Reference(paint) is { } target && Gradient(target, opacity, state, bounds) is { } gradient) return gradient;
            string fallback = close > 0 ? paint[(close + 1)..].Trim() : "";
            return fallback.Length > 0 ? BrushOf(fallback, opacity, state, bounds) : null;
        }
        var color = ColorOf(paint) ?? Colors.Black;
        color.A = (byte)Math.Round(color.A * opacity);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private XElement? Reference(string value)
    {
        int hash = value.IndexOf('#');
        if (hash < 0) return null;
        return _byId.GetValueOrDefault(value[(hash + 1)..].TrimEnd(')', ' ', '"', '\'').Split(')')[0].TrimEnd('"', '\''));
    }

    private GradientBrush? Gradient(XElement element, double opacity, State state, Rect bounds)
    {
        var style = new Dictionary<string, string>();
        var stops = element;
        // Gradients may take their stops and settings from another one.
        for (int i = 0; i < 8; i++)
        {
            foreach (var (name, value) in StyleOf(stops)) style.TryAdd(name, value);
            if (stops.Elements().Any(static e => e.Name.LocalName == "stop") || Href(stops) is not { } href || Reference(href) is not { } next) break;
            stops = next;
        }
        var collection = new GradientStopCollection();
        foreach (var stop in stops.Elements().Where(static e => e.Name.LocalName == "stop"))
        {
            var stopStyle = StyleOf(stop);
            string paint = stopStyle.GetValueOrDefault("stop-color", "black");
            var color = ColorOf(paint == "currentColor" ? state.Color : paint) ?? Colors.Black;
            color.A = (byte)(color.A * opacity * Opacity(stopStyle.GetValueOrDefault("stop-opacity", "1")));
            collection.Add(new GradientStop(color, Math.Clamp(Relative(stopStyle.GetValueOrDefault("offset", "0") is var o && o.EndsWith('%') ? o : o + "em", 1), 0, 1)));
        }
        if (collection.Count == 0) return null;
        bool isUser = style.GetValueOrDefault("gradientUnits") == "userSpaceOnUse";
        GradientBrush brush;
        double Value(string name, string fallback, double whole) => Length(style.GetValueOrDefault(name, fallback), whole) ?? 0;
        double w = isUser ? _viewWidth : 1, h = isUser ? _viewHeight : 1;
        if (element.Name.LocalName == "linearGradient")
            brush = new LinearGradientBrush(collection, new Point(Value("x1", "0%", w), Value("y1", "0%", h)), new Point(Value("x2", "100%", w), Value("y2", "0%", h)));
        else if (element.Name.LocalName == "radialGradient")
        {
            var center = new Point(Value("cx", "50%", w), Value("cy", "50%", h));
            double radius = Value("r", "50%", (w + h) / 2);
            brush = new RadialGradientBrush(collection) { Center = center, RadiusX = radius, RadiusY = radius, GradientOrigin = new Point(Value("fx", style.GetValueOrDefault("cx", "50%"), w), Value("fy", style.GetValueOrDefault("cy", "50%"), h)) };
        }
        else return null;
        brush.MappingMode = isUser ? BrushMappingMode.Absolute : BrushMappingMode.RelativeToBoundingBox;
        brush.SpreadMethod = style.GetValueOrDefault("spreadMethod") switch { "reflect" => GradientSpreadMethod.Reflect, "repeat" => GradientSpreadMethod.Repeat, _ => GradientSpreadMethod.Pad };
        if (TransformOf(style.GetValueOrDefault("gradientTransform")) is { } transform)
        {
            if (isUser) brush.Transform = transform;
            else brush.RelativeTransform = transform;
        }
        brush.Freeze();
        return brush;
    }

    private Pen? PenOf(State state, Rect bounds)
    {
        if (state.StrokeWidth <= 0 || BrushOf(state.Stroke, state.StrokeOpacity, state, bounds) is not { } brush) return null;
        var pen = new Pen(brush, state.StrokeWidth)
        {
            LineJoin = state.LineJoin switch { "round" => PenLineJoin.Round, "bevel" => PenLineJoin.Bevel, _ => PenLineJoin.Miter },
            MiterLimit = Math.Max(1, state.MiterLimit),
        };
        pen.StartLineCap = pen.EndLineCap = pen.DashCap = state.LineCap switch { "round" => PenLineCap.Round, "square" => PenLineCap.Square, _ => PenLineCap.Flat };
        if (state.Dashes != "none" && Numbers(state.Dashes) is { Count: > 0 } dashes && dashes.Sum() > 0)
        {
            if (dashes.Count % 2 == 1) dashes.AddRange([.. dashes]);
            pen.DashStyle = new DashStyle(dashes.Select(d => Math.Max(0, d) / state.StrokeWidth), state.DashOffset / state.StrokeWidth);
        }
        pen.Freeze();
        return pen;
    }

    private static string? Href(XElement element) => element.Attributes().FirstOrDefault(static a => a.Name.LocalName == "href")?.Value;

    // ---- Elements ----------------------------------------------------------------------------------------------

    private void Viewport(DrawingContext dc, XElement element, State state, double width, double height, int depth)
    {
        var style = StyleOf(element);
        int pushed = 0;
        if (ViewBox(element) is { } box)
        {
            string ratio = element.Attribute("preserveAspectRatio")?.Value ?? "xMidYMid meet";
            double sx = width / box.Width, sy = height / box.Height;
            if (!ratio.StartsWith("none", StringComparison.Ordinal)) sx = sy = ratio.Contains("slice", StringComparison.Ordinal) ? Math.Max(sx, sy) : Math.Min(sx, sy);
            double x = ratio.Contains("xMin") ? 0 : ratio.Contains("xMax") ? width - box.Width * sx : (width - box.Width * sx) / 2;
            double y = ratio.Contains("YMin") ? 0 : ratio.Contains("YMax") ? height - box.Height * sy : (height - box.Height * sy) / 2;
            if (ratio.StartsWith("none", StringComparison.Ordinal)) x = y = 0;
            dc.PushTransform(new MatrixTransform(sx, 0, 0, sy, x - box.X * sx, y - box.Y * sy));
            pushed++;
        }
        var next = Apply(state, style);
        if (style.TryGetValue("background", out var background) || style.TryGetValue("background-color", out background))
            if (BrushOf(background, 1, next, default) is { } brush) dc.DrawRectangle(brush, null, ViewBox(element) ?? new Rect(0, 0, width, height));
        foreach (var child in element.Elements()) Element(dc, child, next, depth + 1);
        while (pushed-- > 0) dc.Pop();
    }

    private void Element(DrawingContext dc, XElement element, State inherited, int depth)
    {
        if (depth > DeepestNesting || ++_count > MostElements) return;
        string name = element.Name.LocalName;
        if (name is "defs" or "style" or "title" or "desc" or "metadata" or "marker" or "clipPath" or "mask" or "symbol" or "linearGradient" or "radialGradient" or "pattern" or "filter" or "script" or "foreignObject") return;
        var style = StyleOf(element);
        if (style.GetValueOrDefault("display") == "none") return;
        var state = Apply(inherited, style);
        int pushed = 0;
        if (TransformOf(style.GetValueOrDefault("transform")) is { } transform)
        {
            dc.PushTransform(transform);
            pushed++;
        }
        if (style.TryGetValue("opacity", out var opacity) && Opacity(opacity) is < 1 and var o)
        {
            dc.PushOpacity(o);
            pushed++;
        }
        if (style.TryGetValue("clip-path", out var clip) && Reference(clip) is { } clipElement)
        {
            var geometry = new GeometryGroup { FillRule = FillRule.Nonzero };
            foreach (var child in clipElement.Elements())
                if (Shape(child, StyleOf(child)) is { } part)
                {
                    if (TransformOf(child.Attribute("transform")?.Value) is { } move)
                    {
                        part = part.Clone();
                        part.Transform = move;
                    }
                    geometry.Children.Add(part);
                }
            dc.PushClip(geometry);
            pushed++;
        }
        switch (name)
        {
            case "g" or "a" or "switch":
                foreach (var child in element.Elements()) Element(dc, child, state, depth + 1);
                break;
            case "svg":
                dc.PushTransform(new TranslateTransform(Get(style, "x", 0), Get(style, "y", 0, true)));
                Viewport(dc, element, inherited, Get(style, "width", _viewWidth), Get(style, "height", _viewHeight, true), depth);
                dc.Pop();
                break;
            case "use" when Href(element) is { } href && Reference(href) is { } target && !element.Ancestors().Contains(target):
                dc.PushTransform(new TranslateTransform(Get(style, "x", 0), Get(style, "y", 0, true)));
                if (target.Name.LocalName is "symbol" or "svg") Viewport(dc, target, state, Get(style, "width", ViewBox(target)?.Width ?? _viewWidth), Get(style, "height", ViewBox(target)?.Height ?? _viewHeight, true), depth);
                else Element(dc, target, state, depth + 1);
                dc.Pop();
                break;
            case "text":
                if (state.IsVisible) Text(dc, element, state, style);
                break;
            case "image" when Href(element) is { } source && source.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase):
                Picture(dc, source, new Rect(Get(style, "x", 0), Get(style, "y", 0, true), Get(style, "width", 0), Get(style, "height", 0, true)));
                break;
            default:
                if (!state.IsVisible || Shape(element, style) is not { } shape) break;
                var bounds = shape.Bounds;
                if (state.FillRule == "evenodd" && shape is StreamGeometry stream)
                {
                    shape = stream.Clone();
                    ((StreamGeometry)shape).FillRule = FillRule.EvenOdd;
                }
                dc.DrawGeometry(name == "line" ? null : BrushOf(state.Fill, state.FillOpacity, state, bounds), PenOf(state, bounds), shape);
                if (name is "line" or "path" or "polyline" or "polygon") Markers(dc, element, state, style, depth);
                break;
        }
        while (pushed-- > 0) dc.Pop();
    }

    private Geometry? Shape(XElement element, Dictionary<string, string> style)
    {
        switch (element.Name.LocalName)
        {
            case "rect":
                double width = Get(style, "width", 0), height = Get(style, "height", 0, true);
                if (width <= 0 || height <= 0) return null;
                double rx = Get(style, "rx", -1), ry = Get(style, "ry", -1, true);
                if (rx < 0) rx = Math.Max(0, ry);
                if (ry < 0) ry = rx;
                return new RectangleGeometry(new Rect(Get(style, "x", 0), Get(style, "y", 0, true), width, height), Math.Min(rx, width / 2), Math.Min(ry, height / 2));
            case "circle":
                double r = Get(style, "r", 0);
                return r <= 0 ? null : new EllipseGeometry(new Point(Get(style, "cx", 0), Get(style, "cy", 0, true)), r, r);
            case "ellipse":
                return new EllipseGeometry(new Point(Get(style, "cx", 0), Get(style, "cy", 0, true)), Math.Max(0, Get(style, "rx", 0)), Math.Max(0, Get(style, "ry", 0, true)));
            case "line":
                return new LineGeometry(new Point(Get(style, "x1", 0), Get(style, "y1", 0, true)), new Point(Get(style, "x2", 0), Get(style, "y2", 0, true)));
            case "polyline" or "polygon":
                var points = PointsOf(style);
                if (points.Count < 2) return null;
                var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
                using (var context = geometry.Open())
                {
                    context.BeginFigure(points[0], true, element.Name.LocalName == "polygon");
                    context.PolyLineTo(points[1..], true, false);
                }
                geometry.Freeze();
                return geometry;
            case "path":
                return style.TryGetValue("d", out var data) ? new PathReader(data).Read().Geometry : null;
            case "text" or "use" or "g":
                return null;
            default:
                return null;
        }
    }

    private static List<Point> PointsOf(Dictionary<string, string> style)
    {
        var numbers = Numbers(style.GetValueOrDefault("points", ""));
        var points = new List<Point>();
        for (int i = 0; i + 1 < numbers.Count; i += 2) points.Add(new Point(numbers[i], numbers[i + 1]));
        return points;
    }

    private void Markers(DrawingContext dc, XElement element, State state, Dictionary<string, string> style, int depth)
    {
        if (state.MarkerStart == "none" && state.MarkerMid == "none" && state.MarkerEnd == "none") return;
        List<(Point Point, Vector In, Vector Out)> vertices;
        if (element.Name.LocalName == "path") vertices = new PathReader(style.GetValueOrDefault("d", "")).Read().Vertices;
        else
        {
            var points = element.Name.LocalName == "line" ? [new Point(Get(style, "x1", 0), Get(style, "y1", 0, true)), new Point(Get(style, "x2", 0), Get(style, "y2", 0, true))] : PointsOf(style);
            if (element.Name.LocalName == "polygon" && points.Count > 0) points.Add(points[0]);
            vertices = [.. points.Select((p, i) => (p, i > 0 ? p - points[i - 1] : default, i + 1 < points.Count ? points[i + 1] - p : default))];
        }
        var plain = state with { MarkerStart = "none", MarkerMid = "none", MarkerEnd = "none" };
        for (int i = 0; i < vertices.Count; i++)
        {
            string reference = i == 0 ? state.MarkerStart : i == vertices.Count - 1 ? state.MarkerEnd : state.MarkerMid;
            if (reference == "none" || Reference(reference) is not { Name.LocalName: "marker" } marker) continue;
            var (point, incoming, outgoing) = vertices[i];
            var markerStyle = StyleOf(marker);
            string orient = markerStyle.GetValueOrDefault("orient", "0");
            double angle;
            if (orient.StartsWith("auto", StringComparison.Ordinal))
            {
                Vector a = incoming, b = outgoing;
                if (a.Length > 0) a.Normalize();
                if (b.Length > 0) b.Normalize();
                var direction = a + b;
                if (direction.Length < 1e-6) direction = a.Length > 0 ? a : b;
                angle = Math.Atan2(direction.Y, direction.X) * 180 / Math.PI;
                if (i == 0 && orient == "auto-start-reverse") angle += 180;
            }
            else angle = Length(orient.Replace("deg", "", StringComparison.Ordinal), null) ?? 0;
            double scale = markerStyle.GetValueOrDefault("markerUnits") == "userSpaceOnUse" ? 1 : state.StrokeWidth;
            double width = Get(markerStyle, "markerWidth", 3), height = Get(markerStyle, "markerHeight", 3, true);
            var box = ViewBox(marker) ?? new Rect(0, 0, width, height);
            double zoom = Math.Min(width / box.Width, height / box.Height);
            var matrix = Matrix.Identity;
            matrix.Translate(-Get(markerStyle, "refX", 0), -Get(markerStyle, "refY", 0, true));
            matrix.Scale(zoom * scale, zoom * scale);
            matrix.Rotate(angle);
            matrix.Translate(point.X, point.Y);
            dc.PushTransform(new MatrixTransform(matrix));
            var inner = Apply(new State { Color = state.Color }, markerStyle);
            // Shapes that take the colour of the line they sit on.
            if (inner.Fill.StartsWith("context", StringComparison.Ordinal)) inner.Fill = plain.Stroke;
            foreach (var child in marker.Elements())
            {
                var childStyle = StyleOf(child);
                if (childStyle.GetValueOrDefault("fill", "").StartsWith("context", StringComparison.Ordinal) || childStyle.GetValueOrDefault("stroke", "").StartsWith("context", StringComparison.Ordinal)) inner.Color = plain.Stroke;
                Element(dc, child, inner, depth + 1);
            }
            dc.Pop();
        }
    }

    private static void Picture(DrawingContext dc, string source, Rect bounds)
    {
        try
        {
            int comma = source.IndexOf(',');
            if (comma < 0 || !source[..comma].Contains("base64", StringComparison.Ordinal) || source.StartsWith("data:image/svg", StringComparison.OrdinalIgnoreCase)) return;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = new MemoryStream(Convert.FromBase64String(source[(comma + 1)..]));
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            if (bounds.Width <= 0) bounds.Width = bitmap.PixelWidth;
            if (bounds.Height <= 0) bounds.Height = bitmap.PixelHeight;
            dc.DrawImage(bitmap, bounds);
        }
        catch (Exception e) when (e is FormatException or NotSupportedException or IOException or ArgumentException or System.Runtime.InteropServices.COMException) { }
    }

    // ---- Text --------------------------------------------------------------------------------------------------

    private sealed record TextPiece(FormattedText Text, State State, double Dx, double Dy);

    private void Text(DrawingContext dc, XElement element, State state, Dictionary<string, string> style)
    {
        double x = Get(style, "x", 0), y = Get(style, "y", 0, true);
        var pieces = new List<TextPiece>();
        double dx = TextOffset(style, "dx", state), dy = TextOffset(style, "dy", state);
        foreach (var node in element.Nodes())
        {
            if (node is XText text)
            {
                Add(text.Value, state, dx, dy);
                (dx, dy) = (0, 0);
            }
            else if (node is XElement { Name.LocalName: "tspan" or "a" or "textPath" } span)
            {
                var spanStyle = StyleOf(span);
                var spanState = Apply(state, spanStyle);
                // A new position starts a new line, with its own alignment.
                if (spanStyle.ContainsKey("x") || spanStyle.ContainsKey("y"))
                {
                    Flush();
                    x = Get(spanStyle, "x", x);
                    y = Get(spanStyle, "y", y, true);
                }
                double spanDy = dy + TextOffset(spanStyle, "dy", spanState);
                string value = string.Concat(span.DescendantNodes().OfType<XText>().Select(static t => t.Value));
                Add(value, spanState, dx + TextOffset(spanStyle, "dx", spanState), spanDy);
                (dx, dy) = (0, 0);
            }
        }
        Flush();

        void Add(string value, State pieceState, double offsetX, double offsetY)
        {
            value = Regex.Replace(value, @"\s+", " ");
            if (pieces.Count == 0) value = value.TrimStart();
            if (value.Length == 0)
            {
                y += offsetY;
                return;
            }
            string family = pieceState.FontFamily;
            var font = _options.Font ?? Fonts.Family(family.Length == 0 ? "Open Sans" : family.Replace("\"", "", StringComparison.Ordinal), "Open Sans", family.Contains("mono", StringComparison.OrdinalIgnoreCase));
            var weight = pieceState.FontWeight switch { "bold" or "bolder" or "700" or "800" or "900" => FontWeights.Bold, "600" => FontWeights.SemiBold, "500" => FontWeights.Medium, _ => FontWeights.Normal };
            var typeface = new Typeface(font, pieceState.FontStyle is "italic" or "oblique" ? FontStyles.Italic : FontStyles.Normal, weight, FontStretches.Normal);
            var formatted = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, Math.Clamp(pieceState.FontSize, 0.5, 2000), BrushOf(pieceState.Fill, pieceState.FillOpacity, pieceState, default) ?? Brushes.Transparent, 1);
            if (pieceState.Decoration.Contains("underline", StringComparison.Ordinal)) formatted.SetTextDecorations(TextDecorations.Underline);
            else if (pieceState.Decoration.Contains("line-through", StringComparison.Ordinal)) formatted.SetTextDecorations(TextDecorations.Strikethrough);
            pieces.Add(new TextPiece(formatted, pieceState, offsetX, offsetY));
        }

        void Flush()
        {
            if (pieces.Count == 0) return;
            double total = pieces.Sum(static p => p.Dx + p.Text.WidthIncludingTrailingWhitespace);
            double at = pieces[0].State.Anchor switch { "middle" => x - total / 2, "end" => x - total, _ => x };
            foreach (var piece in pieces)
            {
                at += piece.Dx;
                y += piece.Dy;
                double size = piece.State.FontSize;
                double shift = piece.State.Baseline switch { "middle" => size * 0.26, "central" => size * 0.35, "hanging" or "text-before-edge" or "text-top" => size * 0.8, "text-after-edge" or "ideographic" => -size * 0.2, _ => 0 };
                dc.DrawText(piece.Text, new Point(at, y + shift - piece.Text.Baseline));
                at += piece.Text.WidthIncludingTrailingWhitespace;
            }
            x = at;
            pieces.Clear();
        }
    }

    private static double TextOffset(Dictionary<string, string> style, string name, State state) =>
        !style.TryGetValue(name, out var value) ? 0 : value.EndsWith("em", StringComparison.Ordinal) ? Relative(value, state.FontSize) : Length(value, null) ?? 0;

    // ---- Paths -------------------------------------------------------------------------------------------------

    /// <summary>Reads path data. WPF's own parser rejects the compact arc flags that most drawing programs write.</summary>
    private sealed class PathReader(string data)
    {
        private int _at;

        public (Geometry Geometry, List<(Point, Vector, Vector)> Vertices) Read()
        {
            var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
            var vertices = new List<(Point Point, Vector In, Vector Out)>();
            Point at = default, start = default, control = default;
            char command = '\0', before = '\0';
            bool isOpen = false;
            using (var g = geometry.Open())
            {
                while (true)
                {
                    Skip();
                    if (_at >= data.Length) break;
                    if (char.IsAsciiLetter(data[_at])) command = data[_at++];
                    else if (command == '\0') break;
                    else if (command == 'M') command = 'L';
                    else if (command == 'm') command = 'l';
                    bool isRelative = char.IsLower(command);
                    char kind = char.ToUpperInvariant(command);
                    if (kind == 'Z')
                    {
                        if (isOpen) Vertex(start, start - at, default);
                        isOpen = false;
                        at = start;
                        before = kind;
                        // Numbers after a closing need a command of their own.
                        command = '\0';
                        continue;
                    }
                    int count = kind switch { 'M' or 'L' or 'T' => 2, 'H' or 'V' => 1, 'S' or 'Q' => 4, 'C' => 6, 'A' => 7, _ => 0 };
                    if (count == 0) break;
                    var n = new double[count];
                    bool isComplete = true;
                    for (int i = 0; i < count && isComplete; i++) isComplete = kind == 'A' && i is 3 or 4 ? Flag(out n[i]) : Number(out n[i]);
                    if (!isComplete) break;
                    var from = at;
                    Point P(int i) => isRelative ? new Point(from.X + n[i], from.Y + n[i + 1]) : new Point(n[i], n[i + 1]);
                    if (kind == 'M')
                    {
                        at = start = P(0);
                        g.BeginFigure(at, true, ClosesLater());
                        isOpen = true;
                        vertices.Add((at, default, default));
                        before = kind;
                        continue;
                    }
                    if (!isOpen)
                    {
                        g.BeginFigure(at, true, ClosesLater());
                        start = at;
                        isOpen = true;
                    }
                    switch (kind)
                    {
                        case 'L':
                            at = P(0);
                            g.LineTo(at, true, false);
                            Vertex(at, at - from, at - from);
                            break;
                        case 'H':
                            at = new Point(isRelative ? at.X + n[0] : n[0], at.Y);
                            g.LineTo(at, true, false);
                            Vertex(at, at - from, at - from);
                            break;
                        case 'V':
                            at = new Point(at.X, isRelative ? at.Y + n[0] : n[0]);
                            g.LineTo(at, true, false);
                            Vertex(at, at - from, at - from);
                            break;
                        case 'C' or 'S':
                            var c1 = kind == 'C' ? P(0) : before is 'C' or 'S' ? at + (at - control) : at;
                            var c2 = P(kind == 'C' ? 2 : 0);
                            at = P(kind == 'C' ? 4 : 2);
                            g.BezierTo(c1, c2, at, true, false);
                            control = c2;
                            Vertex(at, at - c2 is { Length: > 0 } tangent ? tangent : at - c1, c1 - from is { Length: > 0 } first ? first : c2 - from);
                            break;
                        case 'Q' or 'T':
                            control = kind == 'Q' ? P(0) : before is 'Q' or 'T' ? at + (at - control) : at;
                            at = P(kind == 'Q' ? 2 : 0);
                            g.QuadraticBezierTo(control, at, true, false);
                            Vertex(at, at - control, control - from);
                            break;
                        case 'A':
                            at = P(5);
                            if (n[0] == 0 || n[1] == 0) g.LineTo(at, true, false);
                            else g.ArcTo(at, new Size(Math.Abs(n[0]), Math.Abs(n[1])), n[2], n[3] != 0, n[4] != 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true, false);
                            Vertex(at, at - from, at - from);
                            break;
                    }
                    before = kind;
                }
            }
            geometry.Freeze();
            return (geometry, vertices);

            void Vertex(Point point, Vector incoming, Vector outgoingOfPrevious)
            {
                if (vertices.Count > 0 && vertices[^1].Out == default) vertices[^1] = vertices[^1] with { Out = outgoingOfPrevious };
                vertices.Add((point, incoming, default));
            }
        }

        /// <summary>Whether the figure that starts here ends with a closing command, which WPF wants to know first.</summary>
        private bool ClosesLater()
        {
            for (int i = _at; i < data.Length; i++)
            {
                if (data[i] is 'z' or 'Z') return true;
                if (data[i] is 'm' or 'M') return false;
            }
            return false;
        }

        private void Skip()
        {
            while (_at < data.Length && (char.IsWhiteSpace(data[_at]) || data[_at] == ',')) _at++;
        }

        private bool Flag(out double value)
        {
            Skip();
            value = 0;
            if (_at >= data.Length || data[_at] is not ('0' or '1')) return false;
            value = data[_at++] - '0';
            return true;
        }

        private bool Number(out double value)
        {
            Skip();
            int start = _at;
            if (_at < data.Length && data[_at] is '+' or '-') _at++;
            while (_at < data.Length && char.IsAsciiDigit(data[_at])) _at++;
            if (_at < data.Length && data[_at] == '.')
            {
                _at++;
                while (_at < data.Length && char.IsAsciiDigit(data[_at])) _at++;
            }
            if (_at < data.Length && data[_at] is 'e' or 'E' && _at + 1 < data.Length && (char.IsAsciiDigit(data[_at + 1]) || data[_at + 1] is '-' or '+'))
            {
                _at += 2;
                while (_at < data.Length && char.IsAsciiDigit(data[_at])) _at++;
            }
            return double.TryParse(data.AsSpan(start, _at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
