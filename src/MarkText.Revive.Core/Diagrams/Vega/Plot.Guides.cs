using System.Text.Json.Nodes;

namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>Axes and legends.</summary>
internal sealed partial class Plot
{
    // ---- Axes --------------------------------------------------------------------------------------------------

    /// <summary>A label with its place along the axis, measured from its start.</summary>
    private sealed class Tick
    {
        public object? Value;
        public double At;
        public string Text = "";
        public bool IsHidden;
        public double Anchor = 0.5;
    }

    private List<Tick> TicksOf(Place place, JsonNode? axis, string[] groups)
    {
        var main = place.Uses[0].Channel;
        var given = (axis.Child("values") as JsonArray)?.Select(v => v is JsonObject date ? Transforms.DateOf(date) : Value.Of(v)).ToList();
        string? format = axis.Text("format") ?? main.Definition.Text("format");
        List<Tick> ticks;
        if (place.Scale is DiscreteScale discrete)
            ticks = [.. (given ?? discrete.Domain).Select(v => new Tick { Value = v, At = discrete.Map(v), Text = v is DateTime t ? Formats.Time(t, format ?? (main.Unit is { } unit ? TimeUnit.FormatOf(unit) : "%b %d, %Y")) : v is double d && format is not null ? Formats.Number(d, format) : Value.Text(v) })];
        else
        {
            var scale = (ContinuousScale)place.Scale;
            bool isTime = scale.Kind == ScaleKind.Time, hasOwnRhythm = main.Unit is { Count: 1 } one && (one.Contains("month") || one.Contains("hours") || one.Contains("day") || one.Contains("quarter"));
            double count = Setting(axis, "tickCount", groups) is JsonValue c && Value.Of(c) is double wanted ? wanted : place.Bins is not null ? Math.Ceiling(place.Size / 10) : hasOwnRhythm || scale.Kind == ScaleKind.Log ? 10 : Math.Ceiling(place.Size / 40);
            double span = Math.Abs(scale.Domain[^1] - scale.Domain[0]);
            double least = axis.Number("tickMinStep") ?? (isTime && main.Unit is { } parts && Value.Date(scale.Domain[0]) is { } first ? Value.Number(TimeUnit.Next(TimeUnit.Floor(first, parts), parts)) - Value.Number(TimeUnit.Floor(first, parts)) : main.Aggregate is "count" or "distinct" && place.Uses[0].Layer.StackOffset != "normalize" ? 1 : 0);
            if (least > 0 && span > 0) count = Math.Min(count, Math.Max(1, Math.Floor(span / least)));
            var values = given ?? (place.Bins is { } bins ? Enumerable.Range(0, (int)Math.Clamp(Math.Round((bins.Stop - bins.Start) / bins.Step) + 1, 0, 1000)).Select(i => (object?)Math.Round(bins.Start + i * bins.Step, 12)).ToList() : scale.Ticks(count));
            if (format is null && isTime && main.Unit is { } own) format = TimeUnit.FormatOf(own);
            if (format is null && place.Uses.TrueForAll(static u => u.Layer.StackOffset == "normalize" && u.Layer.Stacked == u.Channel.Name)) format = ".0%";
            ticks = [.. values.Select(v => new Tick { Value = v, At = scale.Map(v), Text = scale.Format(v, format, count) }).Where(t => t.At >= -1 && t.At <= place.Size + 1)];
            if (given is null)
            {
                if (scale.Kind == ScaleKind.Log)
                {
                    double most = Math.Max(1, 10 * count / ticks.Count);
                    foreach (var tick in ticks) if (Value.Number(tick.Value) is var number && Math.Round(number / Math.Pow(10, Math.Floor(Math.Log10(number) + 1e-9)), 6) is var digit && (digit < 9.5 ? digit : 1) > most) tick.Text = "";
                }
                else if (place.Bins is not null && ticks.Count > 2)
                {
                    var ends = new List<Tick> { ticks[0], ticks[^1] };
                    while (ticks.Count > count && ticks.Count >= 3) ticks = [.. ticks.Where(static (_, i) => i % 2 == 0)];
                    if (ticks.Count < 3) ticks = ends;
                }
            }
        }
        if (axis.Text("labelExpr") is { } expression)
        {
            var label = Expression.Parse(expression);
            foreach (var (i, tick) in ticks.Index()) tick.Text = Value.Text(label(new Row { ["value"] = tick.Value, ["label"] = tick.Text, ["index"] = ticks.Count < 2 ? 0.0 : (double)i / (ticks.Count - 1) }));
        }
        double limit = Number(axis, "labelLimit", 180, groups), size = Number(axis, "labelFontSize", 10, groups);
        ticks.RemoveAll(static t => double.IsNaN(t.At));
        foreach (var tick in ticks) tick.Text = Shorten(tick.Text, size, limit);
        return ticks;
    }

    private static string Shorten(string text, double size, double limit)
    {
        if (limit <= 0 || text.Length * size * 1.1 < limit || Picture.Measure(text, size) <= limit) return text;
        int length = text.Length;
        while (length > 1 && Picture.Measure(text[..length], size) + size > limit) length--;
        if (char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length] + "…";
    }

    /// <summary>Hides every other label until none touches the next.</summary>
    private static void Thin(List<Tick> ticks, Func<Tick, (double From, double To)> extent, bool isGreedy)
    {
        ticks = [.. ticks.Where(static t => t.Text.Length > 0).OrderBy(static t => t.At)];
        if (isGreedy)
        {
            double end = double.NegativeInfinity;
            foreach (var tick in ticks)
            {
                var (from, to) = extent(tick);
                if (from < end) tick.IsHidden = true;
                else end = to;
            }
            return;
        }
        var shown = ticks;
        while (shown.Count >= 3 && Touches(shown)) shown = [.. shown.Where(static (_, i) => i % 2 == 0)];
        if (shown.Count == 2 && Touches(shown)) shown = [shown[0]];
        foreach (var tick in ticks) tick.IsHidden = !shown.Contains(tick);

        bool Touches(List<Tick> list)
        {
            for (int i = 1; i < list.Count; i++) if (extent(list[i - 1]).To > extent(list[i]).From) return true;
            return false;
        }
    }

    private static string TitleOf(Place place, JsonNode? axis)
    {
        if (axis.Has("title")) return axis.Child("title") is JsonArray lines ? string.Join('\n', lines) : axis.Text("title") ?? "";
        // A title that the document gives stands before those that follow from fields.
        var uses = place.Uses.Exists(static u => u.Channel.Definition.Has("title")) ? place.Uses.FindAll(static u => u.Channel.Definition.Has("title")) : place.Uses;
        return string.Join(", ", uses.SelectMany(static u => new[] { u.Channel.Title, u.Layer[u.Channel.Name + "2"]?.Title ?? "" }).Where(static t => t.Length > 0).Distinct());
    }

    /// <summary>Lines at pixels are sharp when they stand in the middle of them.</summary>
    private static double Sharp(double at) => Math.Round(at, MidpointRounding.AwayFromZero) + 0.5;

    private void DrawAxis(Unit unit, Place place, bool isSecond, bool hasLabels, Picture grid, Picture axes, ref double end)
    {
        var axis = place.Uses.Select(static u => u.Channel.Definition["axis"]).OfType<JsonObject>().FirstOrDefault();
        if (axis is null && place.Uses.TrueForAll(static u => u.Channel.Definition.Has("axis"))) return;
        bool isX = place.Name == "x";
        string side = isX ? "X" : "Y", kind = place.Scale is DiscreteScale d ? d.Band > 0 ? "Band" : "Point" : ((ContinuousScale)place.Scale).Kind == ScaleKind.Time ? "Temporal" : "Quantitative";
        string orient = Text(axis, "orient", isX ? "bottom" : isSecond ? "right" : "left", "axis" + side, "axis");
        string[] groups = [$"axis{side}{kind}", orient switch { "right" => "axisRight", "top" => "axisTop", "left" => "axisLeft", _ => "axisBottom" }, "axis" + side, "axis" + kind, "axis"];
        var main = place.Uses[0].Channel;
        double width = unit.Width, height = unit.Height, size = Number(axis, "labelFontSize", 10, groups);
        var ticks = TicksOf(place, axis, groups);
        bool isContinuous = place.Scale is ContinuousScale, isFar = orient is "right" or "top";
        if (!isSecond && Flag(axis, "grid", isContinuous && !place.Uses.Exists(static u => u.Channel.Bins is not null), groups))
        {
            string color = Paint(Text(axis, "gridColor", "#ddd", groups)), dash = Dash(Setting(axis, "gridDash", groups)) + Opacity(Number(axis, "gridOpacity", 1, groups));
            double thick = Number(axis, "gridWidth", 1, groups);
            foreach (var tick in ticks)
            {
                double at = Sharp(tick.At);
                if (isX) grid.Line(at, 0.5, at, height + 0.5, color, thick, dash);
                else grid.Line(0.5, at, width + 0.5, at, color, thick, dash);
            }
        }
        if (!hasLabels) return;

        // Everything else is drawn from the edge of the view outward.
        double edge = orient switch { "top" => 0, "right" => width, "left" => 0, _ => height }, sign = isFar == isX ? -1 : 1;
        double offset = Number(axis, "offset", 0, groups);
        edge += sign * offset;
        if (Flag(axis, "domain", true, groups))
        {
            string color = Paint(Text(axis, "domainColor", "#888", groups));
            double thick = Number(axis, "domainWidth", 1, groups);
            if (isX) axes.Line(0.5, edge + 0.5, width + 0.5, edge + 0.5, color, thick);
            else axes.Line(edge + 0.5, 0.5, edge + 0.5, height + 0.5, color, thick);
        }
        double length = Flag(axis, "ticks", true, groups) ? Number(axis, "tickSize", 5, groups) : 0;
        if (length > 0)
        {
            string color = Paint(Text(axis, "tickColor", "#888", groups));
            double thick = Number(axis, "tickWidth", 1, groups);
            foreach (var tick in ticks)
            {
                double at = Sharp(tick.At);
                if (isX) axes.Line(at, edge + 0.5, at, edge + 0.5 + sign * length, color, thick);
                else axes.Line(edge + 0.5, at, edge + 0.5 + sign * length, at, color, thick);
            }
        }
        double reach = length;
        if (Flag(axis, "labels", true, groups))
        {
            double padding = Number(axis, "labelPadding", 2, groups);
            bool isNamed = main.Type is "nominal" or "ordinal" && main.Unit is null;
            double angle = Number(axis, "labelAngle", isX && isNamed && !(main.Field?.EndsWith("_range", StringComparison.Ordinal) ?? false) ? -90 : 0, groups);
            double turn = (angle % 360 + 360) % 360;
            string color = Paint(Text(axis, "labelColor", "#000", groups));
            bool isBold = IsBold(axis, "labelFontWeight", false, groups);
            double anchor = isX ? turn is 0 or 180 ? 0.5 : turn < 180 != isFar ? 0 : 1 : isFar ? 0 : 1;
            string baseline = isX ? turn is > 45 and < 135 or > 225 and < 315 ? "middle" : (turn is <= 45 or >= 315) == isFar ? "bottom" : "top" : "middle";
            if (Setting(axis, "labelAlign", groups)?.ToString() is { } align) anchor = AnchorOf(align);
            if (!isX && turn is not 0 and not 180 && turn is > 45 and < 135 or > 225 and < 315) (anchor, baseline) = (0.5, turn < 180 != isFar ? "top" : "bottom");
            foreach (var tick in ticks) tick.Anchor = anchor;
            var overlap = Setting(axis, "labelOverlap", groups);
            bool thins = overlap is null ? !isNamed : overlap.ToString() != "false";
            if (isX && turn == 0 && Setting(axis, "labelFlush", groups)?.ToString() != "false" && isContinuous)
                foreach (var tick in ticks) tick.Anchor = Math.Abs(tick.At) < 1 ? 0 : Math.Abs(tick.At - width) < 1 ? 1 : 0.5;
            double cos = Math.Abs(Math.Cos(turn * Math.PI / 180)), sin = Math.Abs(Math.Sin(turn * Math.PI / 180));
            if (thins) Thin(ticks, tick =>
            {
                double text = Picture.Measure(tick.Text, size, isBold), room = isX ? turn == 0 ? text : Math.Min(text * cos + size * sin, sin > 0.1 ? size / sin : double.MaxValue) : Math.Max(size, text * sin);
                return (tick.At - room * (isX && turn == 0 ? tick.Anchor : 0.5), tick.At + room * (isX && turn == 0 ? 1 - tick.Anchor : 0.5));
            }, isContinuous && ((ContinuousScale)place.Scale).Kind is ScaleKind.Log or ScaleKind.Symlog || overlap?.ToString() == "greedy");
            var labels = new Picture();
            double away = sign * (length + padding);
            foreach (var tick in ticks)
            {
                if (tick.IsHidden || tick.Text.Length == 0) continue;
                double at = tick.At + (isContinuous ? 0.5 : 0);
                if (isX) labels.Text(tick.Text, at, edge + 0.5 + away, size, color, tick.Anchor, baseline, isBold, angle);
                else labels.Text(tick.Text, edge + 0.5 + away, at, size, color, tick.Anchor, baseline, isBold, angle);
            }
            if (double.IsFinite(labels.Top))
            {
                axes.Add(labels, 0, 0);
                reach = Math.Max(reach, (isX ? isFar ? edge - labels.Top : labels.Bottom - edge : isFar ? labels.Right - edge : edge - labels.Left) - (isFar == isX ? -0.5 : 0.5));
            }
        }
        reach = Math.Clamp(reach, Number(axis, "minExtent", 0, groups), Math.Max(0, Number(axis, "maxExtent", 200, groups)));
        string title = TitleOf(place, axis);
        if (title.Length > 0)
        {
            double titleSize = Number(axis, "titleFontSize", 11, groups), gap = Number(axis, "titlePadding", 4, groups), away = edge + 0.5 + sign * (reach + gap);
            string color = Paint(Text(axis, "titleColor", "#000", groups)), place2 = Text(axis, "titleAnchor", "middle", groups);
            bool isBold = IsBold(axis, "titleFontWeight", true, groups);
            double part = place2 == "start" ? 0 : place2 == "end" ? 1 : 0.5;
            double? angle = Setting(axis, "titleAngle", groups) is JsonValue a ? Value.Number(Value.Of(a)) : null;
            double? x = Setting(axis, "titleX", groups) is JsonValue tx ? Value.Number(Value.Of(tx)) : null, y = Setting(axis, "titleY", groups) is JsonValue ty ? Value.Number(Value.Of(ty)) : null;
            double anchor = Setting(axis, "titleAlign", groups) is JsonValue ta ? AnchorOf(ta.ToString()) : part;
            if (isX) axes.Text(title, (x ?? width * part) + 0.5, y ?? away, titleSize, color, anchor, isFar ? "bottom" : "top", isBold, angle ?? 0);
            // The place above the axis is meant for one on the left. On the other side it is mirrored.
            else if (angle == 0 && (x is not null || y is not null)) axes.Text(title, (isFar ? width - (x ?? 0) : x ?? 0) + 0.5, (y ?? -11) + 0.5, titleSize, color, isFar ? 1 - anchor : anchor, "bottom", isBold);
            else axes.Text(title, away + (angle == 0 ? sign * Picture.Measure(title, titleSize, isBold) / 2 : 0), (y ?? height * (isFar ? part : 1 - part)) + 0.5, titleSize, color, 0.5, angle == 0 ? "middle" : "bottom", isBold, angle ?? (isFar ? 90 : -90));
            if (!isX && isFar) reach += gap + (angle == 0 ? 0 : titleSize);
        }
        if (orient == "right") end = Math.Max(end, edge + reach);
    }

    private static double AnchorOf(string align) => align switch { "left" or "start" => 0, "right" or "end" => 1, _ => 0.5 };
    private static string Opacity(double value, string name = "opacity") => value == 1 ? "" : $" {name}=\"{Picture.N(value)}\"";
    private static string Dash(JsonNode? dash) => dash is JsonArray { Count: > 0 } list ? Dash(string.Join(',', list.Select(static d => Picture.N(Value.Number(Value.Of(d)))))) : "";
    private static string Dash(string dash) => dash.Length == 0 || dash == "1,0" || !dash.All(static c => char.IsAsciiDigit(c) || c is ',' or '.' or ' ') ? "" : $" stroke-dasharray=\"{dash}\"";

    // ---- Legends -----------------------------------------------------------------------------------------------

    private void DrawLegends(Picture picture)
    {
        const double Gap = 8;
        double offset = Number(null, "offset", 18, "legend");
        var sides = new Dictionary<string, List<Picture>>();
        // One legend explains all looks that follow from the same field.
        foreach (var group in _legends.GroupBy(static g => (g.Channel.Field, g.Channel.Type, g.Colors?.Ramp is not null, Owner: g.Uses[0].Unit)))
        {
            var guides = group.ToList();
            if (guides.TrueForAll(static g => g.Uses.TrueForAll(static u => u.Channel.Definition.Has("legend") && u.Channel.Definition["legend"] is null))) continue;
            var options = guides.SelectMany(static g => g.Uses).Select(static u => u.Channel.Definition["legend"]).OfType<JsonObject>().FirstOrDefault();
            if (Flag(options, "disable", false, "legend")) continue;
            string side = Text(options, "orient", "right", "legend");
            var legend = DrawLegend([.. guides.Where(static g => !g.Uses.TrueForAll(static u => u.Channel.Definition.Has("legend") && u.Channel.Definition["legend"] is null))], options, side is "top" or "bottom");
            if (!double.IsFinite(legend.Left)) continue;
            if (!sides.TryGetValue(side, out var list)) sides[side] = list = [];
            list.Add(legend);
        }
        double bottom = picture.Bottom, top = picture.Top, left = picture.Left, height = _units.Count == 1 ? _units[0].Height : picture.Bottom;
        foreach (var (side, legends) in sides)
        {
            double x = side switch { "right" => _end + offset, "left" => left - offset - legends.Max(static l => l.Right), "top-left" or "bottom-left" => 5, "top-right" or "bottom-right" => _width - 5 - legends.Max(static l => l.Right), _ => 0 };
            double y = side switch { "bottom" => bottom + offset, "top" => top - offset - legends.Max(static l => l.Bottom), "top-left" or "top-right" => 5, "bottom-left" or "bottom-right" => height - 5 - legends.Sum(static l => l.Bottom + Gap) + Gap, _ => 0 };
            foreach (var legend in legends)
            {
                picture.Add(legend, x, y);
                if (side is "top" or "bottom") x += Math.Ceiling(legend.Right) + 2 * Gap;
                else y += Math.Ceiling(legend.Bottom) + Gap;
            }
        }
    }

    private double UsualOpacity(Layer layer) => Number(layer.Definition, "opacity", !layer.IsAggregated && layer.Mark is "point" or "circle" or "square" ? 0.7 : 1, layer.Mark, "mark");

    private Picture DrawLegend(List<Guide> guides, JsonObject? options, bool isWide)
    {
        var picture = new Picture();
        var main = guides[0];
        var channel = main.Channel;
        string title = options.Has("title") ? options!["title"] is JsonArray lines ? string.Join('\n', lines) : options.Text("title") ?? "" : string.Join(", ", guides.SelectMany(static g => g.Uses).Select(static u => u.Channel.Title).Where(static t => t.Length > 0).Distinct());
        double size = Number(options, "labelFontSize", 10, "legend"), titleSize = Number(options, "titleFontSize", 11, "legend"), limit = Number(options, "labelLimit", 160, "legend"), y = 0;
        string color = Paint(Text(options, "labelColor", "#000", "legend"));
        if (title.Length > 0)
        {
            picture.Text(title, 0, 0, titleSize, Paint(Text(options, "titleColor", "#000", "legend")), 0, "top", IsBold(options, "titleFontWeight", true, "legend"));
            y = titleSize + (title.Split('\n').Length - 1) * titleSize * 1.16 + Number(options, "titlePadding", 5, "legend");
        }
        string? format = options.Text("format") ?? channel.Definition.Text("format");
        string Label(object? value) => value switch
        {
            DateTime t => Formats.Time(t, format ?? (channel.Unit is { } unit ? TimeUnit.FormatOf(unit) : "%b %d, %Y")),
            double d when format is not null => Formats.Number(d, format),
            _ => Value.Text(value),
        };
        var expression = options.Text("labelExpr") is { } source ? Expression.Parse(source) : null;
        string Shown(object? value, string label) => Shorten(expression is null ? label : Value.Text(expression(new Row { ["value"] = value, ["label"] = label })), size, limit);

        if (main.Colors is { Ramp: { } ramp } colors)
        {
            const double Thick = 16;
            double length = Number(options, "gradientLength", isWide ? 200 : Math.Clamp(main.Uses[0].Unit.Height, 64, 200), "legend"), count = options.Number("tickCount") ?? Math.Max(2, 2 * Math.Floor(length / 100)), last = ramp.Domain.Length - 1;
            int steps = (int)Math.Clamp(length / 2, 1, 200);
            var bar = new Picture();
            // Each box reaches to the end, so that no seams shine through. The smallest number stands below.
            for (int i = 0; i < steps; i++)
            {
                double at = length * i / steps;
                string paint = $" fill=\"{colors.At(isWide ? (i + 0.5) / steps : 1 - (i + 0.5) / steps)}\"";
                if (isWide) bar.Box(at, 0, length - at, Thick, paint);
                else bar.Box(0, at, Thick, length - at, paint);
            }
            Fade(bar, UsualOpacity(main.Uses[0].Layer));
            double low = ramp.Domain[0], high = ramp.Domain[^1];
            var scale = new ContinuousScale(ramp.Kind, [low, high], isWide ? [0, length] : [length, 0]);
            var values = (options.Child("values") as JsonArray)?.Select(Value.Of).ToList() ?? scale.Ticks(count);
            // Too few round numbers say less than the limits do.
            if (values.Count < 3 && options.Child("values") is null && low != high) values = ramp.Kind == ScaleKind.Time ? [Value.Date(low), Value.Date(high)] : [low, high];
            var ticks = values.ConvertAll(v => new Tick { Value = v, At = last == 1 ? scale.Map(v) : ramp.Map(v) is var part ? (isWide ? part : 1 - part) * length : 0, Text = Shown(v, v is DateTime ? Label(v) : ramp.Format(v, format, count)) });
            if (isWide) foreach (var tick in ticks) tick.Anchor = tick.At < 1 ? 0 : tick.At > length - 1 ? 1 : 0.5;
            Thin(ticks, t => isWide ? (t.At - t.Anchor * Picture.Measure(t.Text, size), t.At + (1 - t.Anchor) * Picture.Measure(t.Text, size)) : (t.At - size / 2, t.At + size / 2), false);
            foreach (var tick in ticks)
            {
                if (tick.IsHidden) continue;
                if (isWide) picture.Text(tick.Text, tick.At, y + Thick + 2, size, color, tick.Anchor, "top");
                // The first and the last label do not stand out over the ends.
                else picture.Text(tick.Text, Thick + 2, y + Math.Clamp(tick.At, size / 2, length - size / 2), size, color, 0, "middle");
            }
            return picture;
        }

        void Fade(Picture bar, double usual)
        {
            double opacity = Number(options, "gradientOpacity", usual, "legend");
            picture.Raw($"<g transform=\"translate(0,{Picture.N(y)})\"{Opacity(opacity)}>{bar.Svg}</g>");
            picture.Include(0, y);
            picture.Include(bar.Right, y + bar.Bottom);
        }

        if (channel.Bins is { Step: > 0 } bins && main.Colors is { Limits: { } limits } binned && !isWide)
        {
            const double Thick = 16;
            double length = Number(options, "gradientLength", Math.Clamp(main.Uses[0].Unit.Height, 64, 200), "legend"), step = length / (limits.Length + 1);
            var bar = new Picture();
            for (int i = 0; i <= limits.Length; i++) bar.Box(0, length - (i + 1) * step, Thick, step, $" fill=\"{binned.Colors[Math.Min(i, binned.Colors.Count - 1)]}\"");
            Fade(bar, 1);
            var ticks = limits.Select((v, i) => new Tick { Value = v, At = length - (i + 1) * step, Text = Shown(v, format is null ? Formats.Number(v, ",") : Formats.Number(v, format)) }).ToList();
            Thin(ticks, t => (t.At - size / 2, t.At + size / 2), false);
            foreach (var tick in ticks) if (!tick.IsHidden) picture.Text(tick.Text, Thick + 2, y + tick.At, size, color, 0, "middle");
            return picture;
        }

        var entries = new List<(object? Value, string Label)>();
        if (options.Child("values") is JsonArray chosen) entries = [.. chosen.Select(v => (Value.Of(v), Label(Value.Of(v))))];
        else if (main.Colors?.Limits is { } steps)
        {
            string Write(double number) => format is null ? Formats.Number(number, ",") : Formats.Number(number, format);
            for (int i = 0; i <= steps.Length; i++)
            {
                double? from = i > 0 ? steps[i - 1] : channel.Bins?.Start, to = i < steps.Length ? steps[i] : channel.Bins?.Stop;
                object value = from is { } f ? f : to is { } t ? t - Math.Max(1, Math.Abs(t)) : 0.0;
                entries.Add((value, from is null ? $"< {Write(to ?? 0)}" : to is null ? $"≥ {Write(from.Value)}" : $"{Write(from.Value)} – {Write(to.Value)}"));
            }
        }
        else if ((main.Colors?.Categories ?? main.Categories) is { } categories) entries = [.. categories.Select(c => (c, Label(c)))];
        else if (main.Sizes is ContinuousScale numbers)
        {
            double count = options.Number("tickCount") ?? 5;
            entries = [.. numbers.Ticks(count).Select(v => (v, v is DateTime ? Label(v) : numbers.Format(v, format, count)))];
        }
        if (entries.Count > 200) entries = entries.GetRange(0, 200);

        var layers = guides.SelectMany(static g => g.Uses).Select(static u => u.Layer).Distinct().ToList();
        var points = layers.Find(static l => l.Mark is "point" or "circle" or "square");
        var strokes = layers.Find(static l => l.Mark is "line" or "rule" or "trail");
        var sample = points ?? layers[0];
        bool isStroke = points is null && strokes is not null;
        string shape = Text(options, "symbolType", isStroke ? "stroke" : sample.Mark is "bar" or "rect" or "square" ? "square" : sample.Definition.Text("shape") ?? "circle", "legend");
        bool isFilled = sample.IsFilled && !isStroke, isSize = main.Name == "size" && !isStroke && sample.Mark is not ("bar" or "text" or "tick"), hasOutline = !isFilled || strokes is not null;
        double line = Number(options, "symbolStrokeWidth", strokes is null ? 1.5 : Number(strokes.Definition, "strokeWidth", 1.5, strokes.Mark), "legend"), usual = Number(options, "symbolSize", 100, "legend");
        double SizeAt(object? value) => isSize && main.Of(value) is double s ? Math.Max(1, s) : usual;
        double widest = entries.Count == 0 ? 0 : entries.Max(e => Math.Ceiling(Math.Sqrt(SizeAt(e.Value)) + line)), x = 0, row = y, tallest = 0, above = 0;
        int columns = (int)(options.Number("columns") ?? (isWide ? int.MaxValue : 1)), index = 0;
        foreach (var (value, label) in entries)
        {
            double area = SizeAt(value), extent = Math.Sqrt(area), half = Math.Max(Math.Ceiling(extent + line), size) / 2, reach = Math.Max(shape == "stroke" ? 2 * line : extent / 2 + (hasOutline || isSize ? 2 * line : 0), size / 2);
            // Corners of thick outlines reach into the space between the entries.
            if (row > y || index >= columns) above = Math.Max(0, -Math.Floor(half - reach));
            double middle = row + above + half;
            string? paint = null;
            string more = "", own = shape;
            double thick = line;
            foreach (var guide in guides)
            {
                switch (guide.Of(value))
                {
                    case string text when guide.Name is "color" or "fill" or "stroke": paint = text; break;
                    case string text when guide.Name == "shape": own = text; break;
                    case string text: more += Dash(text); break;
                    case double number when guide.Name is "opacity" or "fillOpacity" or "strokeOpacity": more += Opacity(number); break;
                    case double number when guide.Name == "strokeWidth" || guide.Name == "size" && isStroke: thick = number; break;
                }
            }
            paint ??= guides.Exists(static g => g.Colors is not null) ? "none" : sample.Channels.Values.Any(static c => c.Name is "color" or "fill" or "stroke" && c.Field is not null) ? isFilled ? "#000" : "#888" : ColorOf(sample, isFilled);
            if (!more.Contains("opacity", StringComparison.Ordinal)) more += Opacity(Number(options, "symbolOpacity", UsualOpacity(sample) * (paint == "#000" && isSize ? 0.7 : 1), "legend"));
            picture.Path(Shapes.Symbol(own, x + widest / 2, middle, area), (isFilled ? $" fill=\"{Paint(paint)}\"" : "") + (hasOutline ? $" stroke=\"{Paint(paint)}\" stroke-width=\"{Picture.N(thick)}\"" : "") + more);
            picture.Include(x, row);
            picture.Include(x + widest, middle + reach);
            string text2 = Shown(value, label);
            picture.Text(text2, x + widest + 4, middle, size, color, 0, "middle");
            tallest = Math.Max(tallest, Math.Ceiling(half + reach) + above);
            if (++index % columns == 0) (x, row, tallest) = (0, row + tallest + 2, 0);
            else x += widest + 4 + Math.Ceiling(isWide ? Picture.Measure(text2, size) : entries.Max(e => Picture.Measure(Shown(e.Value, e.Label), size))) + 10;
        }
        return picture;
    }
}
