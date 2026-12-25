using System.Text.Json.Nodes;

namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>The scales of a chart: places along the axes, and colors, sizes and shapes that views share.</summary>
internal sealed partial class Plot
{
    /// <summary>A scale along one side of a view, with the layers that use it.</summary>
    private sealed class Place
    {
        public required string Name { get; init; }
        public required List<(Layer Layer, Channel Channel)> Uses { get; init; }
        public required Scale Scale { get; init; }

        /// <summary>Places bars of a group next to each other, seen from the middle of the group.</summary>
        public DiscreteScale? Offset { get; init; }
        public (double Start, double Stop, double Step)? Bins { get; init; }
        public double Size { get; init; }
    }

    /// <summary>A scale for looks, which a legend explains.</summary>
    private sealed class Guide
    {
        public required string Name { get; init; }
        public required List<(Unit Unit, Layer Layer, Channel Channel)> Uses { get; init; }
        public ColorScale? Colors { get; init; }
        public Scale? Sizes { get; init; }
        public IReadOnlyList<object?>? Categories { get; init; }
        public IReadOnlyList<string>? Looks { get; init; }
        public Channel Channel => Uses[0].Channel;

        public object? Of(object? value)
        {
            if (Colors is not null) return Colors.Of(value);
            if (Sizes is not null) return Sizes.Map(value) is var size && double.IsFinite(size) ? size : null;
            string key = Value.Key(value);
            for (int i = 0; i < Categories!.Count; i++) if (Value.Key(Categories[i]) == key) return Looks![i % Looks.Count];
            return null;
        }
    }

    private static readonly string[] s_looks = ["color", "fill", "stroke", "opacity", "fillOpacity", "strokeOpacity", "size", "shape", "strokeWidth", "strokeDash", "angle"];
    private static readonly string[] s_shapes = ["circle", "square", "triangle-up", "cross", "diamond", "triangle-right", "triangle-down", "triangle-left"];
    private static readonly string[] s_dashes = ["1,0", "4,2", "2,1", "1,1", "1,2,4,2"];

    private readonly Dictionary<(Layer, string), Guide> _guides = [];
    private readonly List<Guide> _legends = [];

    // ---- Domains -----------------------------------------------------------------------------------------------

    private static JsonNode? ScaleOf(IEnumerable<Channel> channels, string name) => channels.Select(c => c.Definition.Child("scale").Child(name)).FirstOrDefault(static n => n is not null);

    /// <summary>All values of a channel in the order in which the axis or legend shows them.</summary>
    private static List<object?> Categories(List<(Layer Layer, Channel Channel)> uses)
    {
        if (ScaleOf(uses.Select(static u => u.Channel), "domain") is JsonArray given) return [.. given.Select(Value.Of)];
        var values = new Dictionary<string, object?>();
        foreach (var (layer, channel) in uses)
        {
            if (channel.HasDatum) values.TryAdd(Value.Key(channel.Datum), channel.Datum);
            else foreach (var row in layer.RawRows.Count > 0 && channel.Aggregate is null ? layer.RawRows : layer.Rows) if (channel.Of(row) is { } value) values.TryAdd(Value.Key(value), value);
        }
        if (values.Count > 5000) throw new NotSupportedException($"“{uses[0].Channel.Title}” has too many different values for categories.");
        var (first, main) = uses.Find(static u => u.Channel.Definition.Has("sort")) is { Channel: not null } sorted ? sorted : uses[0];
        var sort = main.Definition["sort"];
        var list = values.Values.ToList();
        if (sort is null && main.Definition.Has("sort")) return list;
        if (sort is JsonArray order)
        {
            var places = order.Select((o, i) => (Key: Value.Key(o is JsonObject date ? Transforms.DateOf(date) : Value.Of(o)), i)).DistinctBy(static o => o.Key).ToDictionary(static o => o.Key, static o => o.i);
            return [.. list.OrderBy(v => places.GetValueOrDefault(Value.Key(v), int.MaxValue))];
        }
        string? by = sort is JsonObject ? sort.Text("encoding") : sort is JsonValue && sort.ToString() is var word && word is not ("ascending" or "descending") ? word.TrimStart('-') : null;
        bool isDescending = sort is JsonObject ? sort.Text("order") == "descending" : sort?.ToString() is { } text && (text == "descending" || text.StartsWith('-'));
        string? field = (sort as JsonObject).Text("field"), op = (sort as JsonObject).Text("op");
        if (by is not null)
        {
            if (first[by] is not { } other) throw new FormatException($"Cannot sort by “{by}”, which the chart does not have.");
            (field, op) = (other.Definition.Text("field"), other.Aggregate ?? (first.Stacked == by ? "sum" : "min"));
        }
        if (field is not null || op == "count")
        {
            var ranks = Transforms.Groups(first.RawRows, [main.Field!]).ToDictionary(g => Value.Key(Value.Get(g[0], main.Field!)), g => Transforms.Summary(op ?? "min", field, g));
            var comparer = Comparer<object?>.Create((a, b) => Value.Compare(ranks.GetValueOrDefault(Value.Key(a)), ranks.GetValueOrDefault(Value.Key(b))));
            return isDescending ? [.. list.OrderDescending(comparer)] : [.. list.Order(comparer)];
        }
        var natural = Comparer<object?>.Create(Value.Compare);
        // Ranges of bins are text but follow each other as their numbers do.
        if (main.Field is { } range && range.StartsWith("bin_", StringComparison.Ordinal) && range.EndsWith("_range", StringComparison.Ordinal))
        {
            var starts = first.RawRows.Where(r => r[range] is not null).DistinctBy(r => Value.Key(r[range])).ToDictionary(r => Value.Key(r[range]), r => r[range[..^6]]);
            natural = Comparer<object?>.Create((a, b) => Value.Compare(starts.GetValueOrDefault(Value.Key(a)), starts.GetValueOrDefault(Value.Key(b))));
        }
        return isDescending ? [.. list.OrderDescending(natural)] : [.. list.Order(natural)];
    }

    private static double NumberOf(JsonNode? node, bool isTime) => node is JsonObject date ? Value.Number(Transforms.DateOf(date)) : Value.Of(node) is var value && isTime ? Value.Date(value) is { } t ? Value.Number(t) : double.NaN : Value.Measure(value);

    /// <summary>Smallest and largest number of a channel, with the ends of its ranges.</summary>
    private static (double Low, double High) Extent(List<(Layer Layer, Channel Channel)> uses, Func<Row, bool>? filter)
    {
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        void Add(object? value)
        {
            double number = value is string text && Value.Date(text) is { } t && double.IsNaN(Value.Number(text)) ? Value.Number(t) : Value.Measure(value);
            if (double.IsFinite(number)) (low, high) = (Math.Min(low, number), Math.Max(high, number));
        }
        foreach (var (layer, channel) in uses)
        {
            bool isBox = layer.Mark is "bar" or "rect" or "tick";
            var second = layer[channel.Name + "2"];
            if (channel.HasDatum) Add(channel.Datum);
            if (second is { HasDatum: true }) Add(second.Datum);
            if (channel.Bins is { Step: > 0 } bins && channel.EndField is not null) (low, high) = (Math.Min(low, bins.Start), Math.Max(high, bins.Stop));
            else foreach (var row in layer.Rows)
            {
                if (filter?.Invoke(row) == false) continue;
                if (channel.Field is not null) Add(Value.Get(row, channel.Field));
                if (channel.EndField is not null && (channel.Unit is null || isBox)) Add(Value.Get(row, channel.EndField));
                if (second?.Field is { } end) Add(Value.Get(row, end));
            }
        }
        return low > high ? (0, 1) : (low, high);
    }

    private static ScaleKind KindOf(IEnumerable<Channel> channels, out double exponent)
    {
        string? type = ScaleOf(channels, "type")?.ToString();
        exponent = type == "sqrt" ? 0.5 : type == "pow" ? Value.Number(Value.Of(ScaleOf(channels, "exponent"))) is var e && e > 0 ? e : 1 : 1;
        return type switch
        {
            "log" => ScaleKind.Log,
            "pow" or "sqrt" => ScaleKind.Power,
            "symlog" => ScaleKind.Symlog,
            "time" or "utc" => ScaleKind.Time,
            null or "linear" or "band" or "point" or "ordinal" or "quantize" or "quantile" or "threshold" or "bin-ordinal" => channels.Any(static c => c.Type == "temporal") ? ScaleKind.Time : ScaleKind.Linear,
            _ => throw new NotSupportedException($"The scale “{type}” is not supported."),
        };
    }

    // ---- Axes --------------------------------------------------------------------------------------------------

    private static bool IsIndependent(Unit unit, string name) => unit.Resolve.Child("scale").Text(name) == "independent";

    private void Prepare(Unit unit) => Prepare(unit, null);

    private void Prepare(Unit unit, Func<Row, bool>? filter)
    {
        unit.Places.Clear();
        foreach (string name in (string[])["x", "y"])
        {
            var uses = unit.Layers.Where(l => l[name] is { HasScale: true }).Select(l => (Layer: l, Channel: l[name]!)).ToList();
            bool isDivided = unit.Row is not null || unit.Column is not null;
            var groups = !isDivided && IsIndependent(unit, name) ? uses.ConvertAll(static u => new List<(Layer Layer, Channel Channel)> { u }) : uses.Count == 0 ? [] : [uses];
            double? size = null;
            foreach (var group in groups)
            {
                var place = PlaceOf(unit, name, group, size, isDivided && IsIndependent(unit, name) ? filter : null);
                size ??= place.Size;
                unit.Places.Add(place);
            }
            size ??= Given(unit, name) ?? (unit.Layers.Exists(static l => l.Mark == "arc" || l["theta"] is not null || l["radius"] is not null) ? ContinuousSize(name) : Step(name));
            if (name == "x") unit.Width = size.Value;
            else unit.Height = size.Value;
        }
    }

    private static string Side(string name) => name == "x" ? "width" : "height";

    private double? Given(Unit unit, string name)
    {
        var size = unit.Definition[Side(name)] ?? (ReferenceEquals(unit.Definition, root) ? null : root["spec"] is not null ? root[Side(name)] : null);
        return size is JsonValue v ? v.ToString() == "container" ? ContinuousSize(name) : Value.Number(Value.Of(v)) is var number && number is > 0 and <= 20_000 ? number : throw new FormatException($"The {Side(name)} of the chart is not a number between 1 and 20000.") : null;
    }

    private double ContinuousSize(string name) => Number(null, name == "x" ? "continuousWidth" : "continuousHeight", 300, "view");
    private double Step(string name) => config.Child("view").Child(name == "x" ? "discreteWidth" : "discreteHeight").Number("step") ?? Number(null, "step", 20, "view");

    private Place PlaceOf(Unit unit, string name, List<(Layer Layer, Channel Channel)> uses, double? size, Func<Row, bool>? filter)
    {
        var channels = uses.ConvertAll(static u => u.Channel);
        size ??= Given(unit, name);
        string? type = ScaleOf(channels, "type")?.ToString();
        bool isReversed = Value.IsTrue(Value.Of(ScaleOf(channels, "reverse")));
        var range = ScaleOf(channels, "range") as JsonArray;
        if (type is "band" or "point" || type is null && channels.Exists(static c => !c.IsContinuous))
        {
            var categories = Categories(uses);
            string offsetName = name + "Offset";
            var offsets = uses.Where(u => u.Layer[offsetName]?.Field is not null).Select(u => (u.Layer, Channel: u.Layer[offsetName]!)).ToList();
            bool isPoint = type == "point" || type is null && offsets.Count == 0 && !uses.Exists(static u => u.Layer.Mark is "bar" or "rect" or "rule" or "tick");
            double Setting(string key, double other) => Value.Of(ScaleOf(channels, key)) is double given ? given : Value.Of(ScaleOf(channels, "padding")) is double both ? both : other;
            double inner = isPoint ? 1 : Math.Clamp(Setting("paddingInner", offsets.Count > 0 ? 0.2 : uses.Max(u => u.Layer.Mark switch
            {
                "bar" => Number(null, "barBandPaddingInner", Number(null, "bandPaddingInner", 0.1, "scale"), "scale"),
                "tick" => Number(null, "tickBandPaddingInner", 0.25, "scale"),
                _ => Number(null, "rectBandPaddingInner", 0, "scale"),
            })), 0, 1);
            double outer = Math.Clamp(isPoint ? Setting("padding", Number(null, "pointPadding", 0.5, "scale")) : Setting("paddingOuter", offsets.Count > 0 ? 0.2 : inner / 2), 0, 50);
            var parts = offsets.Count == 0 ? null : Categories(offsets);
            double step = (unit.Definition[Side(name)] as JsonObject).Number("step") ?? Step(name);
            // The step belongs to one bar, not to its group, unless the document wants it otherwise.
            if (parts is not null && (unit.Definition[Side(name)] as JsonObject).Text("for") != "position") step = step * Math.Max(1, parts.Count) / Math.Max(0.01, 1 - inner);
            size ??= Math.Max(1, step * Math.Max(1, categories.Count - inner + 2 * outer));
            (double from, double to) = range is { Count: 2 } ? (NumberOf(range[0], false), NumberOf(range[1], false)) : isReversed ? (size.Value, 0) : (0, size.Value);
            var scale = new DiscreteScale(categories, from, to, inner, outer, isPoint);
            var offsetChannels = offsets.ConvertAll(static o => o.Channel);
            double room = isPoint ? scale.Step / 2 : scale.Band, gap = Value.Of(ScaleOf(offsetChannels, "paddingInner")) is double g ? g : 0;
            return new Place { Name = name, Uses = uses, Scale = scale, Size = size.Value, Offset = parts is null ? null : new DiscreteScale(parts, -room / 2, room / 2, gap, Value.Of(ScaleOf(offsetChannels, "paddingOuter")) is double o ? o : 0, false) };
        }

        size ??= ContinuousSize(name);
        var kind = KindOf(channels, out double exponent);
        bool isTime = kind == ScaleKind.Time;
        var (low, high) = Extent(uses, filter);
        var domain = ScaleOf(channels, "domain");
        if (uses.Exists(static u => u.Layer.StackOffset == "normalize" && u.Layer.Stacked == u.Channel.Name) && domain is null) (low, high) = (0, 1);
        List<double> limits = [low, high];
        var given2 = domain as JsonArray ?? (domain as JsonObject)?["unionWith"] as JsonArray;
        bool isGiven = domain is JsonArray { Count: >= 2 };
        if (given2 is not null)
        {
            limits = [.. given2.Select(d => NumberOf(d, isTime)).Where(double.IsFinite)];
            if (!isGiven) limits = [Math.Min(low, limits.DefaultIfEmpty(low).Min()), Math.Max(high, limits.DefaultIfEmpty(high).Max())];
            if (limits.Count < 2) throw new FormatException("A domain needs two limits.");
        }
        bool hasBins = channels.Exists(static c => c.Bins is not null);
        if (!isGiven)
        {
            bool? zero = Value.Of(ScaleOf(channels, "zero")) as bool?;
            bool hasLowest = ScaleOf(channels, "domainMin") is not null, hasHighest = ScaleOf(channels, "domainMax") is not null;
            if (kind is ScaleKind.Linear or ScaleKind.Power or ScaleKind.Symlog && (zero ?? uses.Exists(u => WantsZero(u.Layer, u.Channel)))) limits = [Math.Min(0, limits[0]), Math.Max(0, limits[1])];
            if (hasLowest) limits[0] = NumberOf(ScaleOf(channels, "domainMin"), isTime);
            if (hasHighest) limits[1] = NumberOf(ScaleOf(channels, "domainMax"), isTime);
            var nice = ScaleOf(channels, "nice");
            // A bar in the middle of its value needs room at both ends.
            if (!hasBins && uses.Exists(u => u.Layer.Mark == "bar" && u.Channel is { Unit: null } && u.Layer[name + "2"] is null && u.Layer.IsHorizontal == (name == "y")) && size > 20 && limits[0] < limits[1])
            {
                double more = (limits[1] - limits[0]) * 5 / (size.Value - 10);
                if (kind != ScaleKind.Log) limits = [limits[0] - more, limits[1] + more];
            }
            else if (nice is null ? !isTime && !hasBins : nice.ToString() != "false")
            {
                double count = Value.Of(nice) is double n ? n : 10;
                (double a, double b) = kind == ScaleKind.Log ? limits[0] > 0 ? ContinuousScale.NiceLog(limits[0], limits[1]) : (limits[0], limits[1]) : isTime ? ContinuousScale.NiceTime(limits[0], limits[1], count) : ContinuousScale.Nice(limits[0], limits[1], count);
                limits = [hasLowest ? limits[0] : a, hasHighest ? limits[1] : b];
            }
            if (Value.Of(ScaleOf(channels, "padding")) is double padding && size > 2 * padding)
            {
                double more = (limits[1] - limits[0]) * padding / (size.Value - 2 * padding);
                limits = [limits[0] - more, limits[1] + more];
            }
        }
        if (channels.Exists(static c => c.Definition["sort"] is JsonValue v && v.ToString() == "descending")) isReversed = !isReversed;
        (double start, double end) = (name == "x") != isReversed ? (0.0, size.Value) : (size.Value, 0.0);
        double[] places = range is { Count: >= 2 } && range.All(static r => Value.Of(r) is double) ? [.. range.Select(static r => NumberOf(r, false))] : [.. limits.Select((_, i) => start + (end - start) * i / (limits.Count - 1))];
        return new Place
        {
            Name = name, Uses = uses, Size = size.Value, Bins = channels.Select(static c => c.Bins).FirstOrDefault(static b => b is { Step: > 0 }),
            Scale = new ContinuousScale(kind, limits, places, exponent, Value.IsTrue(Value.Of(ScaleOf(channels, "clamp")))),
        };
    }

    /// <summary>Lengths must begin at zero to be compared. Positions along a line need not.</summary>
    private static bool WantsZero(Layer layer, Channel channel)
    {
        if (layer.IsOverlay || channel.Bins is not null || channel.Type != "quantitative") return false;
        if (layer.Mark is "bar" or "area" or "line" or "trail" && layer.IsHorizontal == (channel.Name == "y")) return false;
        return true;
    }

    private static Place? PlaceOf(Unit unit, Layer layer, string name) => unit.Places.Find(p => p.Name == name && p.Uses.Exists(u => u.Layer == layer));

    // ---- Looks -------------------------------------------------------------------------------------------------

    private void FindGuides()
    {
        foreach (string name in s_looks)
        {
            var uses = _units.SelectMany(u => u.Layers.Where(l => l[name] is { HasScale: true }).Select(l => (Unit: u, Layer: l, Channel: l[name]!))).ToList();
            foreach (var group in uses.GroupBy(u => (Unit: IsIndependent(u.Unit, name) || root["resolve"].Child("scale").Text(name) == "independent" ? u.Unit : null, Layer: IsIndependent(u.Unit, name) ? u.Layer : null, IsDiscrete: !u.Channel.IsContinuous)))
            {
                var guide = GuideOf(name, [.. group]);
                foreach (var (_, layer, _) in group) _guides[(layer, name)] = guide;
                _legends.Add(guide);
            }
        }
    }

    private static List<string> Texts(JsonNode? node) => node is JsonArray list ? [.. list.Select(static n => n is JsonArray dash ? string.Join(',', dash) : n?.ToString() ?? "")] : [];

    /// <summary>Colors that go by a name in the configuration, such as "category" or "heatmap".</summary>
    private (bool IsRamp, IReadOnlyList<string> Colors) RangeOf(string name)
    {
        var given = config.Child("range").Child(name);
        if (given is JsonArray list) return (name != "category", [.. Texts(list).Select(Paint)]);
        return ColorScale.Scheme(given.Text("scheme") ?? name switch { "category" => "tableau10", "heatmap" => "yellowgreenblue", "diverging" => "blueorange", _ => "blues" });
    }

    private Guide GuideOf(string name, List<(Unit Unit, Layer Layer, Channel Channel)> uses)
    {
        var pairs = uses.ConvertAll(static u => (u.Layer, u.Channel));
        var channels = uses.ConvertAll(static u => u.Channel);
        var main = channels[0];
        string? type = ScaleOf(channels, "type")?.ToString();
        bool isDiscrete = !main.IsContinuous || type is "ordinal";
        var categories = isDiscrete ? Categories(pairs) : null;
        bool isReversed = Value.IsTrue(Value.Of(ScaleOf(channels, "reverse")));
        var range = ScaleOf(channels, "range");
        if (name is "color" or "fill" or "stroke")
        {
            var scheme = ScaleOf(channels, "scheme");
            var middle = ScaleOf(channels, "domainMid");
            string usual = isDiscrete ? main.Type == "ordinal" ? "ordinal" : "category" : middle is not null ? "diverging" : uses[0].Layer.Mark == "rect" ? "heatmap" : "ramp";
            (bool isRamp, var colors) = range is JsonArray list ? (!isDiscrete, (IReadOnlyList<string>)[.. Texts(list).Select(Paint)]) : range is JsonValue known ? RangeOf(known.ToString())
                : scheme is not null ? scheme is JsonArray own ? (true, Texts(own).ConvertAll(Paint)) : ColorScale.Scheme((scheme as JsonObject).Text("name") ?? scheme.ToString())
                : RangeOf(usual);
            if (colors.Count == 0) throw new FormatException("A range of colors is empty.");
            if (isReversed) colors = [.. colors.Reverse()];
            bool isList = range is JsonArray || scheme is null && config.Child("range").Child(range is JsonValue ? range.ToString() : usual) is JsonArray;
            if (categories is not null) return new Guide { Name = name, Uses = uses, Colors = new ColorScale(categories, null, null, isRamp ? ColorScale.Steps(colors, Math.Max(1, categories.Count), isList) : colors) };
            var kind = KindOf(channels, out double exponent);
            var domain = Domain();
            if (type is "threshold")
            {
                var steps = (ScaleOf(channels, "domain") as JsonArray ?? []).Select(static d => NumberOf(d, false)).ToArray();
                return new Guide { Name = name, Uses = uses, Colors = new ColorScale(null, null, steps, ColorScale.Steps(colors, steps.Length + 1, isList)) };
            }
            if (type is "quantize" or "quantile" || main.Bins is { Step: > 0 })
            {
                int count = range is JsonArray ? colors.Count : (int)((scheme as JsonObject).Number("count") ?? 4);
                double[] steps;
                if (type is null && main.Bins is { } bins)
                {
                    count = (int)Math.Clamp(Math.Round((bins.Stop - bins.Start) / bins.Step), 1, 200);
                    steps = [.. Enumerable.Range(1, count - 1).Select(i => bins.Start + i * bins.Step)];
                }
                else if (type == "quantile")
                {
                    var sorted = pairs.SelectMany(p => p.Layer.Rows.Select(r => Value.Measure(p.Channel.Of(r)))).Where(double.IsFinite).Order().ToList();
                    steps = sorted.Count == 0 ? [] : [.. Enumerable.Range(1, count - 1).Select(i => (sorted.Count - 1) * (double)i / count is var at && (int)at + 1 < sorted.Count ? sorted[(int)at] + (at - (int)at) * (sorted[(int)at + 1] - sorted[(int)at]) : sorted[^1])];
                }
                else steps = [.. Enumerable.Range(1, count - 1).Select(i => domain[0] + (domain[^1] - domain[0]) * i / count)];
                return new Guide { Name = name, Uses = uses, Colors = new ColorScale(null, null, steps, ColorScale.Steps(colors, count, isList)) };
            }
            if (middle is not null && domain.Length == 2) domain = [domain[0], NumberOf(middle, kind == ScaleKind.Time), domain[^1]];
            return new Guide { Name = name, Uses = uses, Colors = new ColorScale(null, new ContinuousScale(kind, domain, [.. domain.Select((_, i) => (double)i / (domain.Length - 1))], exponent, true), null, colors) };
        }
        if (name is "shape" or "strokeDash")
        {
            categories ??= Categories(pairs);
            var looks = range is JsonArray ? Texts(range) : [.. name == "shape" ? s_shapes : s_dashes];
            if (looks.Count == 0) throw new FormatException("A range is empty.");
            return new Guide { Name = name, Uses = uses, Categories = categories, Looks = looks };
        }

        string mark = uses[0].Layer.Mark;
        bool hasZero = name == "size" && main.IsMeasure && ScaleOf(channels, "domain") is null && Value.Of(ScaleOf(channels, "zero")) is not false || Value.Of(ScaleOf(channels, "zero")) is true;
        (double least, double most) = name switch
        {
            "opacity" or "fillOpacity" or "strokeOpacity" => (Number(null, "minOpacity", 0.3, "scale"), Number(null, "maxOpacity", 0.8, "scale")),
            "strokeWidth" => (1, 4),
            "angle" => (0, 360),
            _ => mark switch
            {
                "bar" => (2, 19),
                "tick" => (5, 19),
                "text" => (8, 40),
                "line" or "trail" or "rule" => (1, 4),
                _ => (hasZero ? 0 : 9, Math.Pow(0.95 * uses.Min(u => Math.Min(StepOf(u.Unit, "width"), StepOf(u.Unit, "height"))), 2)),
            },
        };
        if (range is JsonArray { Count: >= 2 } sizes) (least, most) = (NumberOf(sizes[0], false), NumberOf(sizes[^1], false));
        least = Value.Of(ScaleOf(channels, "rangeMin")) is double smallest ? smallest : least;
        most = Value.Of(ScaleOf(channels, "rangeMax")) is double largest ? largest : most;
        if (isReversed) (least, most) = (most, least);
        if (categories is not null) return new Guide { Name = name, Uses = uses, Categories = categories, Sizes = new DiscreteScale(categories, least, most, 0, 0, true) };
        var form = KindOf(channels, out double power);
        var limits = Domain();
        if (hasZero && form is not (ScaleKind.Log or ScaleKind.Time)) limits = [Math.Min(0, limits[0]), Math.Max(0, limits[^1])];
        return new Guide { Name = name, Uses = uses, Sizes = new ContinuousScale(form, limits, [.. limits.Select((_, i) => least + (most - least) * i / (limits.Length - 1))], power) };

        double StepOf(Unit unit, string side) => (unit.Definition[side] as JsonObject).Number("step") ?? 20;

        double[] Domain()
        {
            bool isTime = KindOf(channels, out _) == ScaleKind.Time;
            if (ScaleOf(channels, "domain") is JsonArray { Count: >= 2 } given && given.Select(d => NumberOf(d, isTime)).ToArray() is var numbers && Array.TrueForAll(numbers, double.IsFinite)) return numbers;
            var (low, high) = Extent(pairs, null);
            if (ScaleOf(channels, "domainMin") is { } first) low = NumberOf(first, isTime);
            if (ScaleOf(channels, "domainMax") is { } last) high = NumberOf(last, isTime);
            if (Value.Of(ScaleOf(channels, "zero")) is true) (low, high) = (Math.Min(0, low), Math.Max(0, high));
            return [low, high];
        }
    }
}
