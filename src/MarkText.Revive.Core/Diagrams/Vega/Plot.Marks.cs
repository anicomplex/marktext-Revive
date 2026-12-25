using System.Text;
using System.Text.Json.Nodes;

namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>Draws the marks of a view.</summary>
internal sealed partial class Plot
{
    private int _clips;

    private Picture DrawUnit(Unit unit, Func<Row, bool>? filter, bool hasXLabels, bool hasYLabels, out double end)
    {
        if (filter is not null && (IsIndependent(unit, "x") || IsIndependent(unit, "y"))) Prepare(unit, filter);
        var (width, height) = (unit.Width, unit.Height);
        var frame = new Picture();
        var grid = new Picture();
        var axes = new Picture();
        var view = unit.Definition["view"];
        frame.Include(0, 0);
        frame.Include(width, height);
        if (unit.Places.Count > 0)
        {
            bool hasStroke = !(view.Has("stroke") ? view!["stroke"] is null : config.Child("view").Has("stroke") && config["view"]!["stroke"] is null);
            string stroke = hasStroke ? Paint(Text(view, "stroke", "#ddd", "view")) : "none", fill = Paint(Text(view, "fill", "none", "view"));
            if (stroke is not "none" and not "transparent" || fill != "none") frame.Box(0.5, 0.5, width, height, $" fill=\"{fill}\" stroke=\"{stroke}\"", Number(view, "cornerRadius", 0, "view"));
        }
        end = width;
        foreach (string name in (string[])["x", "y"])
        {
            bool isSecond = false;
            foreach (var place in unit.Places.Where(p => p.Name == name))
            {
                DrawAxis(unit, place, isSecond, name == "x" ? hasXLabels : hasYLabels, grid, axes, ref end);
                isSecond = true;
            }
        }
        frame.Add(grid, 0, 0);
        frame.Add(axes, 0, 0);
        foreach (var layer in unit.Layers)
        {
            var marks = new Picture();
            var rows = filter is null ? layer.Rows : layer.Rows.FindAll(new Predicate<Row>(filter));
            if (rows.Count > 50_000) throw new NotSupportedException("The chart has too many marks.");
            new MarkPainter(this, unit, layer, marks).Draw(rows);
            if (marks.Svg.Length == 0) continue;
            if (Flag(layer.Definition, "clip", false, layer.Mark, "mark"))
            {
                // Several charts can stand in the same page, so the name must be its own.
                string id = $"clip-{Hash(root.ToJsonString()):x8}-{++_clips}";
                frame.Raw($"<clipPath id=\"{id}\"><rect x=\"0\" y=\"0\" width=\"{Picture.N(width)}\" height=\"{Picture.N(height)}\"/></clipPath><g clip-path=\"url(#{id})\">{marks.Svg}</g>");
            }
            else frame.Add(marks, 0, 0);
        }
        return frame;
    }

    private static uint Hash(string text)
    {
        uint hash = 2166136261;
        foreach (char c in text) hash = (hash ^ c) * 16777619;
        return hash;
    }

    /// <summary>Color of a mark that follows from no field.</summary>
    private string ColorOf(Layer layer, bool isFilled)
    {
        string own = isFilled ? "fill" : "stroke";
        foreach (string channel in (string[])[own, "color"]) if (layer[channel]?.Whole.Child("value") is JsonValue value) return value.ToString();
        foreach (var source in (JsonNode?[])[layer.Definition, config.Child(layer.Mark)])
            foreach (string name in (string[])[own, "color"])
            {
                if (source.Has(name) && source![name] is null) return "none";
                if (source.Child(name) is JsonValue value) return value.ToString();
            }
        return config.Child("mark").Text(own) ?? config.Child("mark").Text("color") ?? (layer.Mark is "text" or "rule" ? "black" : "#4c78a8");
    }

    private sealed class MarkPainter
    {
        private readonly Plot _plot;
        private readonly Unit _unit;
        private readonly Layer _layer;
        private readonly Picture _picture;
        private readonly Place? _x, _y;
        private readonly bool _isFilled;
        private readonly string _fill, _stroke;
        private readonly double _opacity, _fillOpacity, _strokeOpacity, _strokeWidth;
        private readonly string _more;

        public MarkPainter(Plot plot, Unit unit, Layer layer, Picture picture)
        {
            (_plot, _unit, _layer, _picture) = (plot, unit, layer, picture);
            (_x, _y) = (PlaceOf(unit, layer, "x"), PlaceOf(unit, layer, "y"));
            _isFilled = layer.IsFilled;
            string color = plot.ColorOf(layer, _isFilled), other = _isFilled ? "stroke" : "fill";
            string rest = layer[other]?.Whole.Child("value")?.ToString() ?? layer.Definition.Text(other) ?? plot.Config.Child(layer.Mark).Text(other) ?? "none";
            (_fill, _stroke) = _isFilled ? (color, rest) : (rest, color);
            _opacity = Own("opacity", layer.Mark is "point" or "circle" or "square" or "tick" && !layer.IsAggregated ? 0.7 : 1);
            (_fillOpacity, _strokeOpacity) = (Own("fillOpacity", 1), Own("strokeOpacity", 1));
            _strokeWidth = Own("strokeWidth", layer.Mark is "line" or "point" or "circle" or "square" ? 2 : 1);
            _more = layer["strokeDash"] is null ? Dash(plot.Setting(layer.Definition, "strokeDash", layer.Mark, "mark")) : "";
            string cap = plot.Text(layer.Definition, "strokeCap", "", layer.Mark, "mark"), join = plot.Text(layer.Definition, "strokeJoin", "", layer.Mark, "mark");
            if (cap is "round" or "square") _more += $" stroke-linecap=\"{cap}\"";
            if (join is "round" or "bevel") _more += $" stroke-linejoin=\"{join}\"";
        }

        private double Own(string name, double other) => _plot.Number(_layer.Definition, name, other, _layer.Mark, "mark");
        private string OwnText(string name, string other) => _plot.Text(_layer.Definition, name, other, _layer.Mark, "mark");

        // ---- Values ------------------------------------------------------------------------------------------------

        /// <summary>What a channel says about a record, or null when it says nothing.</summary>
        private object? Resolve(string name, Row row, out bool isNone)
        {
            isNone = false;
            if (_layer[name] is not { } channel) return null;
            bool isException = !ReferenceEquals(channel.Definition, channel.Whole);
            foreach (var (test, node) in channel.Conditions)
            {
                if (!test(row)) continue;
                if (node.Has("value")) return Constant(node["value"], out isNone);
                return isException ? Scaled(channel, row) : null;
            }
            if (channel.Whole.Has("value")) return Constant(channel.Whole["value"], out isNone);
            return isException || channel.Field is null && !channel.HasDatum ? null : Scaled(channel, row);
        }

        private static object? Constant(JsonNode? value, out bool isNone)
        {
            isNone = value is null;
            return value is JsonArray dash ? string.Join(',', dash) : Value.Of(value);
        }

        private object? Scaled(Channel channel, Row row) => _plot._guides.TryGetValue((_layer, channel.Name), out var guide) ? guide.Of(channel.Of(row)) : channel.Of(row);

        private double Number(string name, Row row, double other) => Resolve(name, row, out _) is { } value && Value.Number(value) is var number && double.IsFinite(number) ? number : other;

        /// <summary>Attributes for the looks of a mark.</summary>
        private string Look(Row row, bool isFilled, string? fixedFill = null)
        {
            string fill = _fill, stroke = _stroke;
            if (Resolve("color", row, out bool isNone) is { } color) (fill, stroke) = isFilled ? (Value.Text(color), stroke) : (fill, Value.Text(color));
            else if (isNone || _layer["color"] is { Field: not null } known && known.Definition == known.Whole && known.Conditions.Count == 0) (fill, stroke) = isFilled ? ("none", stroke) : (fill, "none");
            if (Resolve("fill", row, out isNone) is { } own) fill = Value.Text(own);
            else if (isNone) fill = "none";
            if (Resolve("stroke", row, out isNone) is { } line) stroke = Value.Text(line);
            else if (isNone) stroke = "none";
            fill = fixedFill ?? fill;
            var text = new StringBuilder();
            if (fill is not "none" and not "transparent") text.Append($" fill=\"{Paint(fill)}\"");
            if (stroke is not "none" and not "transparent")
            {
                text.Append($" stroke=\"{Paint(stroke)}\" stroke-width=\"{Picture.N(Number("strokeWidth", row, _layer.Mark is "line" or "rule" ? Number("size", row, _strokeWidth) : _strokeWidth))}\"").Append(_more);
                if (Resolve("strokeDash", row, out _) is { } dash) text.Append(Dash(Value.Text(dash)));
            }
            return text.Append(Opacity(Number("opacity", row, _opacity))).Append(Opacity(Number("fillOpacity", row, _fillOpacity), "fill-opacity")).Append(Opacity(Number("strokeOpacity", row, _strokeOpacity), "stroke-opacity")).ToString();
        }

        // ---- Places ------------------------------------------------------------------------------------------------

        private Place? On(string axis) => axis == "x" ? _x : _y;
        private double SizeOf(string axis) => axis == "x" ? _unit.Width : _unit.Height;

        private double Fixed(Channel channel, string axis) => channel.Whole.Child("value") is JsonValue v ? v.ToString() is "width" or "height" ? SizeOf(axis) : Value.Number(Value.Of(v)) : double.NaN;

        /// <summary>Distance from the middle of a group, and the room that its parts have.</summary>
        private double OffsetOf(string axis, Row row)
        {
            double own = _plot.Number(_layer.Definition, axis + "Offset", 0);
            if (_layer[axis + "Offset"] is not { } offset) return own;
            return own + (On(axis)?.Offset is { } scale && offset.Field is not null ? scale.Map(offset.Of(row)) : Fixed(offset, axis) is var value && double.IsFinite(value) ? value : 0);
        }

        /// <summary>The point that stands for a record on one of the axes.</summary>
        private double At(string axis, Row row)
        {
            if (_layer[axis] is not { } channel) return SizeOf(axis) / 2;
            double offset = OffsetOf(axis, row);
            if (channel.Whole.Has("value")) return Fixed(channel, axis) + offset;
            if (On(axis) is not { } place) return Value.Measure(channel.Of(row)) + offset;
            double part = channel.Definition.Number("bandPosition") ?? -1;
            if (channel.HasDatum || channel.EndField is null || place.Scale.IsDiscrete)
            {
                double at = place.Scale.Map(channel.Of(row));
                return at + offset + (part >= 0 ? (part - 0.5) * place.Scale.Band : 0);
            }
            double from = place.Scale.Map(Value.Get(row, channel.Field!)), to = place.Scale.Map(Value.Get(row, channel.EndField));
            if (part < 0) part = _layer.Stacked == axis ? 1 : channel.Bins is not null ? 0.5 : _layer.Mark is "bar" or "rect" or "tick" ? 0.5 : 0;
            return from + (to - from) * part + offset;
        }

        /// <summary>The far end of a range, such as "x2".</summary>
        private double Second(string axis, Row row)
        {
            if (_layer[axis + "2"] is not { } channel) return double.NaN;
            if (channel.Whole.Has("value")) return Fixed(channel, axis);
            return On(axis) is { } place ? place.Scale.Map(channel.Of(row)) : double.NaN;
        }

        /// <summary>Where lengths begin: at zero, or at the edge when zero is not shown.</summary>
        private double Base(string axis)
        {
            if (On(axis)?.Scale is not ContinuousScale scale) return axis == "x" ? 0 : SizeOf(axis);
            double zero = scale.Kind is ScaleKind.Log or ScaleKind.Time ? double.NaN : scale.Map(0.0);
            return double.IsFinite(zero) && zero >= -0.5 && zero <= SizeOf(axis) + 0.5 ? zero : scale.Map(scale.Domain[0]);
        }

        /// <summary>Both ends of a mark that shows its value by its length.</summary>
        private (double From, double To) Length(string axis, Row row)
        {
            var channel = _layer[axis];
            if (channel is null) return (0, SizeOf(axis));
            double second = Second(axis, row);
            if (double.IsFinite(second)) return (channel.Whole.Has("value") ? Fixed(channel, axis) : On(axis)!.Scale.Map(channel.Of(row)), second);
            if (channel.EndField is not null && On(axis) is { } place) return (place.Scale.Map(Value.Get(row, channel.Field!)), place.Scale.Map(Value.Get(row, channel.EndField)));
            return (Base(axis), At(axis, row));
        }

        /// <summary>Both sides of a bar, box or tick on the axis that tells what it belongs to.</summary>
        private (double From, double To) Band(string axis, Row row, double spacing)
        {
            var channel = _layer[axis];
            var place = On(axis);
            double? own = _layer["size"] is not null && _layer.Mark is "bar" or "tick" ? Number("size", row, 5) : null;
            var width = _layer.Definition[axis == "x" ? "width" : "height"];
            if (own is null && _layer.Mark is "bar" or "tick") own = _layer.Definition.Number("size") ?? (width is JsonValue w ? Value.Number(Value.Of(w)) : null);
            double part = width.Number("band") ?? 1;
            if (channel is null)
            {
                double room = SizeOf(axis), size = own ?? room * (_layer.Mark == "bar" ? 0.9 : _layer.Mark == "tick" ? 0.75 : 1) * part;
                return ((room - size) / 2, (room + size) / 2);
            }
            double second = Second(axis, row);
            if (double.IsFinite(second))
            {
                double first = On(axis)?.Scale.Map(channel.Of(row)) ?? Fixed(channel, axis), band = place?.Scale.Band / 2 ?? 0;
                return first < second ? (first - band, second + band) : (first + band, second - band);
            }
            if (own is null && place is { Scale.IsDiscrete: false } && channel.EndField is not null && _layer.Stacked != axis)
            {
                double from = place.Scale.Map(Value.Get(row, channel.Field!)), to = place.Scale.Map(Value.Get(row, channel.EndField));
                if (from > to) (from, to) = (to, from);
                double gap = Math.Min(spacing, (to - from) * 0.75), less = (to - from - gap) * (1 - part) / 2;
                return (from + gap / 2 + less, to - gap / 2 - less);
            }
            double at = At(axis, row), full = place?.Offset?.Band ?? place?.Scale.Band ?? 0;
            if (full <= 0) full = place?.Scale is DiscreteScale points ? points.Step * 0.9 : _layer.Mark == "tick" ? 15 : Own("continuousBandSize", 5);
            double half = Math.Max(0.25, own ?? full * part) / 2;
            return (at - half, at + half);
        }

        // ---- Marks -------------------------------------------------------------------------------------------------

        public void Draw(List<Row> rows)
        {
            if (_layer["order"] is { Field: { } order } sorted && _layer.Mark is not ("line" or "trail" or "area") && _layer.Stacked is null)
                rows = [.. rows.Order(Comparer<Row>.Create((a, b) => Transforms.CompareBy(a, b, [(order, sorted.Definition.Text("sort") == "descending")])))];
            switch (_layer.Mark)
            {
                case "bar" or "rect": foreach (var row in rows) DrawBox(row); break;
                case "tick": foreach (var row in rows) DrawTick(row); break;
                case "rule": foreach (var row in rows) DrawRule(row); break;
                case "point" or "circle" or "square": foreach (var row in rows) DrawPoint(row); break;
                case "text": DrawTexts(rows); break;
                case "arc": DrawArcs(rows); break;
                default: DrawLines(rows); break;
            }
        }

        private void DrawBox(Row row)
        {
            bool isBar = _layer.Mark == "bar", isAcross = _layer.IsHorizontal;
            double spacing = isBar ? Own("binSpacing", 1) : 0;
            var (left, right) = isBar && isAcross ? Length("x", row) : Band("x", row, spacing);
            var (top, bottom) = isBar && !isAcross ? Length("y", row) : Band("y", row, spacing);
            if (!double.IsFinite(left + right + top + bottom)) return;
            double end = Own("cornerRadiusEnd", 0), all = Own("cornerRadius", 0);
            bool isReversed = isAcross ? right < left : bottom > top;
            if (left > right) (left, right) = (right, left);
            if (top > bottom) (top, bottom) = (bottom, top);
            string look = Look(row, _isFilled);
            var corners = ((double[])[Own("cornerRadiusTopLeft", all), Own("cornerRadiusTopRight", all), Own("cornerRadiusBottomRight", all), Own("cornerRadiusBottomLeft", all)]).ToArray();
            if (end > 0 && isBar)
                foreach (int corner in isAcross ? isReversed ? [0, 3] : (int[])[1, 2] : isReversed ? [2, 3] : [0, 1]) corners[corner] = end;
            if (corners.Distinct().Count() == 1) _picture.Box(left, top, right - left, bottom - top, look, Math.Min(corners[0], Math.Min(right - left, bottom - top) / 2));
            else
            {
                _picture.Path(Shapes.Box(left, top, right - left, bottom - top, corners[0], corners[1], corners[2], corners[3]), look);
                _picture.Include(left, top);
                _picture.Include(right, bottom);
            }
        }

        private void DrawTick(Row row)
        {
            double thick = Own("thickness", 1);
            string along = _layer.IsUpright ? "x" : "y", across = _layer.IsUpright ? "y" : "x";
            double at = At(along, row);
            var (from, to) = Band(across, row, 0);
            if (!double.IsFinite(at + from + to)) return;
            if (_layer.IsUpright) _picture.Box(at - thick / 2, from, thick, to - from, Look(row, true));
            else _picture.Box(from, at - thick / 2, to - from, thick, Look(row, true));
        }

        private void DrawRule(Row row)
        {
            bool hasX = _layer["x"] is not null, hasY = _layer["y"] is not null;
            double x1 = hasX ? At("x", row) : 0, y1 = hasY ? At("y", row) : 0, x2 = Second("x", row), y2 = Second("y", row);
            if (double.IsNaN(x2)) x2 = hasX ? double.IsFinite(y2) || !hasY || !_layer.IsHorizontal ? x1 : Base("x") : _unit.Width;
            if (double.IsNaN(y2)) y2 = hasY ? double.IsFinite(Second("x", row)) || !hasX || _layer.IsHorizontal ? y1 : Base("y") : _unit.Height;
            if (double.IsFinite(x1 + x2 + y1 + y2)) _picture.Path($"M{Picture.N(x1)},{Picture.N(y1)}L{Picture.N(x2)},{Picture.N(y2)}", Look(row, false));
        }

        private void DrawPoint(Row row)
        {
            double x = At("x", row), y = At("y", row), size = Number("size", row, Own("size", 30));
            if (!double.IsFinite(x + y)) return;
            string shape = _layer.Mark is "circle" or "square" ? _layer.Mark : Resolve("shape", row, out _) is { } own ? Value.Text(own) : OwnText("shape", "circle");
            _picture.Path(Shapes.Symbol(shape, x, y, size), Look(row, _isFilled));
            double r = Math.Sqrt(Math.Max(0, size)) / 2 + (_isFilled ? 0 : _strokeWidth / 2);
            _picture.Include(x - r, y - r);
            _picture.Include(x + r, y + r);
        }

        private string? TextOf(Row row)
        {
            if (_layer["text"] is not { } channel) return _layer.Definition.Text("text");
            if (Resolve("text", row, out _) is not { } value)
            {
                if (channel.Field is null || channel.Definition != channel.Whole) return null;
                value = channel.Of(row)!;
            }
            return value is null ? null : value is List<object?> lines ? string.Join('\n', lines.Select(Value.Text))
                : value is double d && channel.Definition.Text("format") is { } format ? Formats.Number(d, format)
                : value is double number && channel.Bins is null ? Formats.Number(number, "") : value is DateTime ? Shown(value, channel) : Value.Text(value);
        }

        private void DrawTexts(List<Row> rows)
        {
            double size = Own("fontSize", 11), dx = Own("dx", 0), dy = Own("dy", 0), angle = Own("angle", 0);
            string align = OwnText("align", "center"), baseline = OwnText("baseline", "middle");
            bool isBold = _plot.IsBold(_layer.Definition, "fontWeight", false, "text", "mark");
            string style = OwnText("fontStyle", "") == "italic" ? " font-style=\"italic\"" : "";
            var angles = _layer["theta"] is null ? null : Angles(rows);
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (TextOf(row) is not { Length: > 0 } text) continue;
                double x, y;
                if (angles is not null)
                {
                    double radius = _layer["radius"] is { } r ? r.Whole.Has("value") ? Fixed(r, "x") : RadiusOf(rows)(row) : Own("radius", Math.Min(_unit.Width, _unit.Height) / 2);
                    radius += Own("radiusOffset", 0);
                    double middle = (angles[i].From + angles[i].To) / 2;
                    (x, y) = (_unit.Width / 2 + radius * Math.Sin(middle), _unit.Height / 2 - radius * Math.Cos(middle));
                }
                else (x, y) = (At("x", row), At("y", row));
                if (!double.IsFinite(x + y)) continue;
                double own = Number("size", row, size);
                string look = Look(row, true), color = "#000";
                int from = look.IndexOf(" fill=\"", StringComparison.Ordinal);
                if (from < 0) continue;
                int to = look.IndexOf('"', from + 7);
                color = look[(from + 7)..to];
                _picture.Text(Shorten(text, own, Own("limit", 0)), x + dx, y + dy, own, color, AnchorOf(align), baseline, isBold, Number("angle", row, angle), look.Remove(from, to + 1 - from) + style);
            }
        }

        // ---- Slices ------------------------------------------------------------------------------------------------

        private List<(double From, double To)> Angles(List<Row> rows)
        {
            const double Full = 2 * Math.PI;
            var channel = _layer["theta"];
            var angles = new List<(double, double)>();
            if (channel is null || channel.Whole.Has("value"))
            {
                double from = Own("theta", 0), to = channel is null ? Own("theta2", Full) : Value.Number(Value.Of(channel.Whole["value"]));
                return rows.ConvertAll(_ => (from, to));
            }
            var second = _layer["theta2"];
            var limits = channel.Definition.Child("scale");
            var range = limits.Child("range") as JsonArray;
            double start = range is { Count: 2 } ? Value.Number(Value.Of(range[0])) : 0, end = range is { Count: 2 } ? Value.Number(Value.Of(range[1])) : Full;
            if (!channel.IsContinuous)
            {
                var categories = Categories([(_layer, channel)]);
                var scale = new DiscreteScale(categories, start, end, 0, 0, false);
                return rows.ConvertAll(r => scale.Map(channel.Of(r)) is var at ? (at - scale.Band / 2, at + scale.Band / 2) : default);
            }
            // All layers of a view share the full circle.
            double most = limits.Child("domain") is JsonArray { Count: 2 } domain ? Value.Number(Value.Of(domain[1])) : _unit.Layers.Where(static l => l["theta"]?.Field is not null).SelectMany(l => (l == _layer ? rows : l.Rows).SelectMany(r => new[] { l["theta"]!.Field, l["theta"]!.EndField, l["theta2"]?.Field }.Select(f => f is null ? 0 : Value.Measure(Value.Get(r, f))))).Where(double.IsFinite).DefaultIfEmpty(1).Max();
            double Map(object? value) => Value.Measure(value) is var v && double.IsFinite(v) && most > 0 ? start + (end - start) * v / most : double.NaN;
            foreach (var row in rows)
            {
                if (channel.EndField is not null) angles.Add((Map(Value.Get(row, channel.Field!)), Map(Value.Get(row, channel.EndField))));
                else angles.Add((second is null ? start : Map(second.Of(row)), Map(channel.Of(row))));
            }
            return angles;
        }

        private Func<Row, double> RadiusOf(List<Row> rows)
        {
            double full = Math.Min(_unit.Width, _unit.Height) / 2;
            if (_layer["radius"] is not { } channel) return _ => Own("outerRadius", Own("radius", full));
            if (channel.Whole.Has("value")) return _ => Fixed(channel, "x");
            var limits = channel.Definition.Child("scale");
            if (!channel.IsContinuous) return new DiscreteScale(Categories([(_layer, channel)]), 0, full, 0, 0, false) is var bands ? r => bands.Map(channel.Of(r)) + bands.Band / 2 : null!;
            var (low, high) = Extent([(_layer, channel)], null);
            double least = limits.Number("rangeMin") ?? 0, most = limits.Number("rangeMax") ?? full;
            if (limits.Child("range") is JsonArray { Count: 2 } range) (least, most) = (Value.Number(Value.Of(range[0])), Value.Number(Value.Of(range[1])));
            var kind = KindOf([channel], out double exponent);
            var scale = new ContinuousScale(kind, [limits.Flag("zero") == false || kind == ScaleKind.Log ? low : Math.Min(0, low), high], [least, most], exponent);
            return r => scale.Map(channel.Of(r));
        }

        private void DrawArcs(List<Row> rows)
        {
            double inner = Own("innerRadius", Own("radius2", 0)), pad = Own("padAngle", 0), more = Own("radiusOffset", 0), x = _layer["x"] is null ? _unit.Width / 2 : double.NaN, y = _layer["y"] is null ? _unit.Height / 2 : double.NaN;
            var angles = Angles(rows);
            var radius = RadiusOf(rows);
            for (int i = 0; i < rows.Count; i++)
            {
                var (from, to) = angles[i];
                double outer = radius(rows[i]) + more, cx = double.IsNaN(x) ? At("x", rows[i]) : x, cy = double.IsNaN(y) ? At("y", rows[i]) : y;
                if (!double.IsFinite(from + to + outer + cx + cy) || from == to) continue;
                if (pad > 0 && Math.Abs(to - from) > pad) (from, to) = (from + pad / 2, to - pad / 2);
                _picture.Path(Shapes.Arc(cx, cy, inner < 0 ? outer + inner : inner, Math.Max(0, outer), from, to), Look(rows[i], true));
            }
        }

        // ---- Lines and areas ---------------------------------------------------------------------------------------

        private void DrawLines(List<Row> rows)
        {
            bool isAcross = _layer.IsHorizontal, isArea = _layer.Mark == "area";
            string along = isAcross ? "y" : "x", across = isAcross ? "x" : "y", interpolation = OwnText("interpolate", "linear");
            var by = _layer.Channels.Values.Where(static c => c.Name is "color" or "fill" or "stroke" or "opacity" or "strokeDash" or "strokeWidth" or "size" or "shape" && c.Field is not null && c.Aggregate is null && !c.IsMeasure).Concat(_layer.Details.Where(static d => d.Name == "detail" && d.Field is not null)).Select(static c => c.Field!).Distinct().ToList();
            if (_layer.Mark == "trail" && _layer["size"]?.Field is { } width) by.Remove(width);
            foreach (var group in Transforms.Groups(rows, by))
            {
                var ordered = group;
                if (_layer["order"] is { Field: { } order } sorted) ordered = [.. group.Order(Comparer<Row>.Create((a, b) => Transforms.CompareBy(a, b, [(order, sorted.Definition.Text("sort") == "descending")])))];
                else if (_layer["order"] is null && _layer[along] is not null && On(along) is not null) ordered = [.. group.Select(r => (Row: r, At: At(along, r))).OrderBy(static r => r.At).Select(static r => r.Row)];
                string look = Look(group[0], _isFilled);
                var first = new List<(double X, double Y)>();
                var second = new List<(double X, double Y)>();
                var sizes = new List<double>();
                foreach (var row in ordered)
                {
                    double at = At(along, row);
                    var (from, to) = isArea ? Length(across, row) : (0, At(across, row));
                    // A record without a value leaves a gap.
                    if (!double.IsFinite(at + from + to))
                    {
                        Finish();
                        continue;
                    }
                    first.Add(isAcross ? (to, at) : (at, to));
                    second.Add(isAcross ? (from, at) : (at, from));
                    if (_layer.Mark == "trail") sizes.Add(Number("size", row, Own("size", 2)));
                }
                Finish();

                void Finish()
                {
                    if (first.Count == 0) return;
                    foreach (var (px, py) in first) _picture.Include(px, py);
                    if (isArea) _picture.Path(Shapes.Area(first, second, interpolation, isAcross), look);
                    else if (_layer.Mark == "trail") for (int i = 0; i < first.Count; i++) DrawTrail(first, sizes, i, look);
                    else _picture.Path(Shapes.Line(first, interpolation, isAcross), look);
                    first.Clear();
                    second.Clear();
                    sizes.Clear();
                }
            }
        }

        private void DrawTrail(List<(double X, double Y)> points, List<double> sizes, int i, string look)
        {
            var (x, y) = points[i];
            _picture.Path(Shapes.Symbol("circle", x, y, sizes[i] * sizes[i]), look);
            if (i == 0) return;
            var (px, py) = points[i - 1];
            double length = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
            if (length == 0) return;
            double nx = -(y - py) / length / 2, ny = (x - px) / length / 2;
            _picture.Path($"M{Picture.N(px + nx * sizes[i - 1])},{Picture.N(py + ny * sizes[i - 1])}L{Picture.N(x + nx * sizes[i])},{Picture.N(y + ny * sizes[i])}L{Picture.N(x - nx * sizes[i])},{Picture.N(y - ny * sizes[i])}L{Picture.N(px - nx * sizes[i - 1])},{Picture.N(py - ny * sizes[i - 1])}Z", look);
        }
    }
}
