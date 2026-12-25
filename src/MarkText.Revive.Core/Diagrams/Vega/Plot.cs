using System.Globalization;
using System.Text.Json.Nodes;

namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>Divides a chart into its views, finds the scales they share and puts the drawn parts next to each other.</summary>
internal sealed partial class Plot(JsonObject root, JsonObject config)
{
    /// <summary>One coordinate system with its layers.</summary>
    private sealed class Unit
    {
        public List<Layer> Layers { get; } = [];
        public required JsonObject Definition { get; init; }
        public JsonNode? Resolve { get; init; }

        /// <summary>Fields and values that divide the records, from top to bottom and from left to right.</summary>
        public Channel? Row { get; set; }
        public Channel? Column { get; set; }
        public int Wrap { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public List<Place> Places { get; } = [];
    }

    private readonly List<Unit> _units = [];

    private JsonObject Config => config;

    // ---- Settings ----------------------------------------------------------------------------------------------

    /// <summary>Colors go into attributes of files that others open, so nothing but a color may pass.</summary>
    public static string Paint(string color) =>
        color.Length > 0 && color.All(static c => char.IsAsciiLetterOrDigit(c) || c is '#' or '(' or ')' or ',' or '.' or '%' or ' ' or '-') && !color.StartsWith("url", StringComparison.OrdinalIgnoreCase) ? color : throw new FormatException($"“{color}” is not a color.");

    /// <summary>A setting of a part of the chart: its own, or that of the first group of the configuration that has it.</summary>
    private JsonNode? Setting(JsonNode? own, string name, params ReadOnlySpan<string> groups)
    {
        if (own.Has(name)) return own![name];
        foreach (string group in groups) if (config.Child(group).Has(name)) return config[group]![name];
        return null;
    }

    private double Number(JsonNode? own, string name, double other, params ReadOnlySpan<string> groups) => Setting(own, name, groups) is JsonValue v && Value.Number(Value.Of(v)) is var number && double.IsFinite(number) ? number : other;
    private string Text(JsonNode? own, string name, string other, params ReadOnlySpan<string> groups) => Setting(own, name, groups) is JsonValue v ? v.ToString() : other;
    private bool Flag(JsonNode? own, string name, bool other, params ReadOnlySpan<string> groups) => Setting(own, name, groups) is JsonValue v && v.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False ? v.GetValue<bool>() : other;
    private bool IsBold(JsonNode? own, string name, bool other, params ReadOnlySpan<string> groups) => Setting(own, name, groups) is JsonValue v ? v.ToString() is "bold" or "bolder" or "600" or "700" or "800" or "900" : other;

    // ---- Views -------------------------------------------------------------------------------------------------

    public Picture Draw()
    {
        var composed = Compose(root, null, []);
        FindGuides();
        foreach (var unit in _units) Prepare(unit);
        var picture = composed();
        DrawLegends(picture);
        DrawTitle(picture);
        return picture;
    }

    /// <summary>Width that titles are centered over, and the end of axes, where legends begin.</summary>
    private double _width, _end;

    private Func<Picture> Compose(JsonObject spec, List<Row>? rows, JsonObject encoding)
    {
        Effort.Spend(1000);
        rows = spec["data"] is null ? rows ?? [] : Transforms.Load(spec["data"], root["datasets"]);
        rows = Transforms.Apply(rows, spec["transform"], root["datasets"]);
        if (spec["encoding"] is JsonObject own)
        {
            encoding = (JsonObject)encoding.DeepClone();
            foreach (var (name, value) in own)
            {
                // A layer can change a part of what it shares with the others.
                if (value is JsonObject change && encoding[name] is JsonObject known && !change.Has("field") && !change.Has("aggregate") && !change.Has("datum") && !change.Has("value")) VegaLite.Merge(known, change);
                else encoding[name] = value?.DeepClone();
            }
        }
        foreach (var (kind, isRow) in ((string, bool)[])[("hconcat", true), ("vconcat", false), ("concat", true)])
        {
            if (spec[kind] is not JsonArray parts) continue;
            int columns = kind == "vconcat" ? 1 : (int)(spec.Number("columns") ?? int.MaxValue);
            return Arrange([.. parts.OfType<JsonObject>().Select(p => Compose(p, rows, encoding))], Math.Max(1, columns), spec);
        }
        if (spec["repeat"] is { } repeat && spec["spec"] is JsonObject repeated) return Repeat(repeat, repeated, spec, rows, encoding);
        var definition = spec;
        if (spec["facet"] is { } facet && spec["spec"] is JsonObject inner)
        {
            encoding = (JsonObject)encoding.DeepClone();
            if (facet is not JsonObject) throw new FormatException("“facet” must be an object in braces.");
            if (facet.Has("field")) encoding["facet"] = facet.DeepClone();
            else foreach (string side in (string[])["row", "column"]) if (facet[side] is { } one) encoding[side] = one.DeepClone();
            definition = (JsonObject)inner.DeepClone();
            if (spec["columns"] is { } columns) definition["columns"] = columns.DeepClone();
            foreach (string name in (string[])["resolve", "spacing"]) if (spec[name] is { } setting && definition[name] is null) definition[name] = setting.DeepClone();
            rows = Transforms.Apply(inner["data"] is null ? rows : Transforms.Load(inner["data"], root["datasets"]), inner["transform"], root["datasets"]);
            if (inner["encoding"] is JsonObject more) foreach (var (name, value) in more) encoding[name] = value?.DeepClone();
        }
        var unit = new Unit { Definition = definition, Resolve = definition["resolve"] };
        _units.Add(unit);
        if (_units.Count > 100) throw new NotSupportedException("The chart has too many views.");
        rows = Divide(unit, encoding, rows);
        AddLayers(unit, definition, rows, encoding, 0);
        return () => Assemble(unit);
    }

    /// <summary>Finds what divides the records into views of their own.</summary>
    private static List<Row> Divide(Unit unit, JsonObject encoding, List<Row> rows)
    {
        foreach (string side in (string[])["row", "column", "facet"])
        {
            if (encoding[side] is not JsonObject definition || definition.Text("field") is not { } field) continue;
            var channel = new Channel { Name = side, Definition = definition, Field = field, Type = definition.Text("type") ?? "nominal", Title = definition.Has("title") ? definition.Text("title") ?? "" : definition.Child("header").Has("title") ? definition.Child("header").Text("title") ?? "" : field };
            if (definition.Text("timeUnit") is { } timeUnit)
            {
                channel.Unit = TimeUnit.PartsOf(timeUnit);
                channel.Field = $"{timeUnit}_{field}";
                channel.Title += $" ({timeUnit})";
                rows = Transforms.AddTimeUnit(rows, field, timeUnit, 1, channel.Field);
            }
            if (side == "row") unit.Row = channel;
            else unit.Column = channel;
            if (side == "facet") unit.Wrap = Math.Max(1, (int)(definition.Number("columns") ?? unit.Definition.Number("columns") ?? int.MaxValue));
        }
        return rows;
    }

    private void AddLayers(Unit unit, JsonObject spec, List<Row> rows, JsonObject encoding, int depth)
    {
        if (spec["layer"] is JsonArray layers)
        {
            foreach (var layer in layers.OfType<JsonObject>())
            {
                var own = Transforms.Apply(layer["data"] is null ? rows : Transforms.Load(layer["data"], root["datasets"]), layer["transform"], root["datasets"]);
                var merged = (JsonObject)encoding.DeepClone();
                if (layer["encoding"] is JsonObject more)
                    foreach (var (name, value) in more)
                    {
                        if (value is JsonObject change && merged[name] is JsonObject known && !change.Has("field") && !change.Has("aggregate") && !change.Has("datum") && !change.Has("value")) VegaLite.Merge(known, change);
                        else merged[name] = value?.DeepClone();
                    }
                if (depth > 5) throw new NotSupportedException("The layers are nested too deeply.");
                AddLayers(unit, layer, own, merged, depth + 1);
            }
            return;
        }
        if (spec["mark"] is not { } mark) throw new FormatException("A view needs a “mark”.");
        string kind = (mark is JsonObject o ? o.Text("type") : mark.ToString()) ?? "";
        if (kind is "boxplot" or "errorbar" or "errorband")
        {
            foreach (var (part, data, channels) in Composite.Expand(kind, mark as JsonObject ?? [], encoding, rows, Fields(unit))) Add(new JsonObject { ["mark"] = part }, channels, data);
            return;
        }
        // Points on lines and lines on areas are layers of their own.
        var style = mark as JsonObject;
        var overlay = new List<JsonObject>();
        if (kind == "area" && Setting(style, "line", "area") is { } line && line.ToString() != "false") overlay.Add(Part("line", line));
        if (kind is "line" or "area" && Setting(style, "point", kind) is { } point && point.ToString() is not "false") overlay.Add(Part("point", point));
        Add(spec, encoding, rows);
        foreach (var part in overlay)
        {
            Add(new JsonObject { ["mark"] = part }, encoding, rows);
            unit.Layers[^1].IsOverlay = true;
            if (kind == "area" && unit.Layers[^2] is { Stacked: not null } area) unit.Layers[^1].FollowEndOf(area);
        }

        JsonObject Part(string type, JsonNode options)
        {
            var result = options as JsonObject is { } given ? (JsonObject)given.DeepClone() : new JsonObject();
            result["type"] = type;
            if (type == "point")
            {
                result["filled"] ??= options.ToString() != "transparent";
                if (options.ToString() == "transparent") result["opacity"] = 0;
                else result["opacity"] ??= 1;
            }
            if (style?["color"] is { } color && result["color"] is null) result["color"] = color.DeepClone();
            if (style?["interpolate"] is { } curve && type == "line") result["interpolate"] = curve.DeepClone();
            return result;
        }

        void Add(JsonNode layer, JsonObject channels, List<Row> data) => unit.Layers.Add(Layer.Create(layer, channels, data, Fields(unit), name => Setting(null, name, (layer["mark"] is JsonObject m ? m.Text("type") : layer["mark"]?.ToString()) ?? "", "mark")));
    }

    private static List<string> Fields(Unit unit) => [.. new[] { unit.Row, unit.Column }.OfType<Channel>().Select(static c => c.Field!)];

    private Func<Picture> Repeat(JsonNode repeat, JsonObject spec, JsonObject outer, List<Row> rows, JsonObject encoding)
    {
        if (repeat is JsonArray list) return Arrange([.. list.Select(f => Compose(Fill(spec, "repeat", f?.ToString() ?? ""), rows, encoding))], (int)(outer.Number("columns") ?? int.MaxValue), outer);
        if (repeat is not JsonObject) throw new FormatException("“repeat” must be a list or an object in braces.");
        if (repeat["layer"] is JsonArray layers)
        {
            var layered = new JsonObject { ["layer"] = new JsonArray([.. layers.Select(f => (JsonNode)Fill(spec, "layer", f?.ToString() ?? ""))]) };
            foreach (string name in (string[])["width", "height"]) if (spec[name] is { } size) layered[name] = size.DeepClone();
            return Compose(layered, rows, encoding);
        }
        var down = Transforms.Names(repeat["row"]);
        var across = Transforms.Names(repeat["column"]);
        var parts = new List<Func<Picture>>();
        foreach (string? row in down.Count == 0 ? [null] : down.Cast<string?>())
            foreach (string? column in across.Count == 0 ? [null] : across.Cast<string?>())
            {
                var filled = row is null ? spec : Fill(spec, "row", row);
                parts.Add(Compose(column is null ? filled : Fill(filled, "column", column), rows, encoding));
            }
        return Arrange(parts, Math.Max(1, across.Count), outer);

        static JsonObject Fill(JsonObject spec, string name, string field)
        {
            var copy = (JsonObject)spec.DeepClone();
            Visit(copy);
            return copy;

            void Visit(JsonNode? node)
            {
                if (node is JsonObject o)
                    foreach (var (key, value) in o.ToList())
                    {
                        if (value is JsonObject reference && reference.Count == 1 && reference.Text("repeat") == name) o[key] = field;
                        else Visit(value);
                    }
                else if (node is JsonArray a) foreach (var item in a) Visit(item);
            }
        }
    }

    /// <summary>Views next to each other. Their frames stand in line, whatever is around them.</summary>
    private Func<Picture> Arrange(List<Func<Picture>> parts, int columns, JsonObject spec) => () =>
    {
        const double Spacing = 20;
        double gap = spec["spacing"] is JsonValue v ? Value.Number(Value.Of(v)) : Spacing;
        var pictures = parts.ConvertAll(static p => p());
        if (pictures.Count == 0) throw new FormatException("The chart has no parts.");
        columns = Math.Clamp(columns, 1, Math.Max(1, pictures.Count));
        var result = new Picture();
        int rows = (pictures.Count + columns - 1) / columns;
        var x = new double[columns + 1];
        var y = new double[rows + 1];
        for (int c = 0; c < columns; c++)
        {
            var column = pictures.Where((_, i) => i % columns == c).ToList();
            double left = Math.Min(0, column.Min(static p => p.Left));
            if (c > 0) x[c] += Math.Ceiling(gap - left);
            x[c + 1] = x[c] + column.Max(static p => p.Right);
        }
        for (int r = 0; r < rows; r++)
        {
            var row = pictures.Skip(r * columns).Take(columns).ToList();
            if (r > 0) y[r] += Math.Ceiling(gap - Math.Min(0, row.Min(static p => p.Top)));
            y[r + 1] = y[r] + row.Max(static p => p.Bottom);
        }
        for (int i = 0; i < pictures.Count; i++) result.Add(pictures[i], x[i % columns], y[i / columns]);
        (_width, _end) = (x[columns], x[columns]);
        return result;
    };

    /// <summary>Draws a view, or one for each part of the records with a title above or beside it.</summary>
    private Picture Assemble(Unit unit)
    {
        if (unit.Row is null && unit.Column is null)
        {
            var single = DrawUnit(unit, null, true, true, out double end);
            (_width, _end) = (unit.Width, end);
            if (!ReferenceEquals(unit.Definition, root) && unit.Definition["title"] is not null) DrawTitle(single, unit.Definition["title"], unit.Width);
            return single;
        }
        const double Spacing = 20;
        double gap = unit.Definition["spacing"] is JsonValue v ? Value.Number(Value.Of(v)) : Spacing;
        List<object?> down = unit.Row is null ? [null] : Categories([.. unit.Layers.Select(l => (l, unit.Row))]), across = unit.Column is null ? [null] : Categories([.. unit.Layers.Select(l => (l, unit.Column))]);
        if (down.Count == 0 || across.Count == 0) throw new FormatException("The chart has no data.");
        var cells = new List<(object? Row, object? Column, int X, int Y)>();
        int columns = unit.Wrap > 0 ? Math.Min(unit.Wrap, across.Count) : across.Count, rows = unit.Wrap > 0 ? (across.Count + columns - 1) / Math.Max(1, columns) : down.Count;
        if (unit.Wrap > 0) for (int i = 0; i < across.Count; i++) cells.Add((null, across[i], i % columns, i / columns));
        else for (int r = 0; r < down.Count; r++) for (int c = 0; c < across.Count; c++) cells.Add((down[r], across[c], c, r));
        if (cells.Count > 400) throw new NotSupportedException("The chart has too many parts.");
        var result = new Picture();
        var labels = new Picture();
        double size = Number(null, "labelFontSize", 10, "header"), titleSize = Number(null, "titleFontSize", 11, "header");
        string color = Paint(Text(null, "labelColor", "#000", "header")), titleColor = Paint(Text(null, "titleColor", "#000", "header"));
        bool sharesY = unit.Resolve.Child("scale").Text("y") != "independent", sharesX = unit.Resolve.Child("scale").Text("x") != "independent";
        var pictures = cells.ConvertAll(cell => (cell, Picture: DrawUnit(unit, r => (unit.Row is null || Value.Key(Value.Get(r, unit.Row.Field!)) == Value.Key(cell.Row)) && (unit.Column is null || Value.Key(Value.Get(r, unit.Column.Field!)) == Value.Key(cell.Column)),
            !sharesX || cell.Y == rows - 1 || unit.Wrap > 0 && cell.Y * columns + cell.X + columns >= across.Count, !sharesY || cell.X == 0, out _)));
        // The frames stand in line. Between them is room for what stands out on both sides.
        double Most(IEnumerable<double> values) => Math.Ceiling(values.DefaultIfEmpty(0).Max());
        double step = Most(pictures.Select(static p => p.Picture.Right)) + gap + Most(pictures.Where(static p => p.cell.X > 0).Select(static p => -p.Picture.Left));
        bool hasLabelsInside = unit.Column is not null && unit.Wrap > 0;
        double y = 0, right = (columns - 1) * step + unit.Width;
        for (int r = 0; r < rows; r++)
        {
            var row = pictures.FindAll(p => p.cell.Y == r);
            double above = Most(row.Select(static p => -p.Picture.Top));
            if (r > 0) y += (hasLabelsInside ? size + 10 : 0) + (sharesX ? 0 : above);
            foreach (var ((rowValue, columnValue, cx, _), picture) in row)
            {
                double x = cx * step;
                result.Add(picture, x, y);
                if (unit.Column is not null && (hasLabelsInside || r == 0)) labels.Text(Shown(columnValue, unit.Column), x + unit.Width / 2, y - (r == 0 || !sharesX ? above : 0) + (r == 0 && above > 10 ? 4 : -10), size, color, 0.5, "bottom");
                if (unit.Row is not null && cx == 0) labels.Text(Shown(rowValue, unit.Row), Math.Min(0, row.Min(static p => p.Picture.Left)) - 10, y + unit.Height / 2, size, color, 0.5, "bottom", angle: -90);
            }
            y += Most(row.Select(static p => p.Picture.Bottom)) + gap;
        }
        result.Add(labels, 0, 0);
        if (unit.Column is { Title.Length: > 0 } column) result.Text(column.Title, right / 2, result.Top - 18, titleSize, titleColor, 0.5, "bottom", true);
        if (unit.Row is { Title.Length: > 0 } side) result.Text(side.Title, result.Left - 10, (y - gap) / 2, titleSize, titleColor, 0.5, "bottom", true, -90);
        (_width, _end) = (right, right);
        return result;
    }

    private static string Shown(object? value, Channel channel) => value switch
    {
        DateTime t => (channel.Definition.Text("format") ?? channel.Definition.Child("header").Text("format")) is { } format ? Formats.Time(t, format) : channel.Unit is { } unit ? Formats.Time(t, TimeUnit.FormatOf(unit)) : Formats.Time(t),
        double d when channel.Definition.Text("format") is { } format => Formats.Number(d, format),
        _ => Value.Text(value),
    };

    private void DrawTitle(Picture picture) => DrawTitle(picture, root["title"], _width);

    private void DrawTitle(Picture picture, JsonNode? title, double width)
    {
        if (title is null) return;
        string Lines(JsonNode? node) => node is JsonArray lines ? string.Join('\n', lines) : node?.ToString() ?? "";
        string text = Lines(title is JsonObject ? title["text"] : title), subtitle = title is JsonObject ? Lines(title["subtitle"]) : "";
        string anchor = Text(title, "anchor", "middle", "title");
        double size = Number(title, "fontSize", 13, "title"), offset = Number(title, "offset", 4, "title"), small = Number(title, "subtitleFontSize", 11, "title");
        double part = anchor == "start" ? 0 : anchor == "end" ? 1 : 0.5, x = anchor == "start" ? picture.Left : width * part;
        double y = picture.Top - offset;
        if (subtitle.Length > 0)
        {
            picture.Text(subtitle, x, y - (subtitle.Split('\n').Length - 1) * small * 1.16, small, Paint(Text(title, "subtitleColor", "#000", "title")), part, "bottom");
            y = picture.Top - 3;
        }
        if (text.Length > 0) picture.Text(text, x, y - (text.Split('\n').Length - 1) * size * 1.16, size, Paint(Text(title, "color", "#000", "title")), part, "bottom", IsBold(title, "fontWeight", true, "title"));
    }
}
