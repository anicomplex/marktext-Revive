using System.Text.Json.Nodes;

namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>How one property of a mark follows from the data.</summary>
internal sealed class Channel
{
    public required string Name { get; init; }
    public required JsonNode Definition { get; init; }

    /// <summary>All that the document says about the channel, with its conditions. <see cref="Definition"/> can be one of these.</summary>
    public JsonNode Whole { get => field ?? Definition; init; }

    /// <summary>Exceptions for some of the records. Without a value of its own, an exception takes that of the field.</summary>
    public List<(Func<Row, bool> Test, JsonNode Node)> Conditions => field ??= [.. (Whole["condition"] switch { JsonArray all => all.OfType<JsonNode>(), JsonObject one => [one], _ => [] })
        .Select(static c => (c.Has("test") ? Transforms.Predicate(c["test"]) : _ => c.Flag("empty") != false, c))];

    /// <summary>Name of the computed column, or null for constants.</summary>
    public string? Field { get; set; }

    /// <summary>End of a range that starts at <see cref="Field"/>: of a bin, a time unit or a stack.</summary>
    public string? EndField { get; set; }

    /// <summary>"quantitative", "temporal", "nominal" or "ordinal".</summary>
    public string Type { get; set; } = "nominal";
    public string Title { get; set; } = "";
    public string? Aggregate { get; set; }
    public (double Start, double Stop, double Step)? Bins { get; set; }
    public HashSet<string>? Unit { get; set; }

    /// <summary>Value in the units of the data, which takes the place of a field.</summary>
    public object? Datum { get; set; }
    public bool HasDatum { get; set; }

    public bool HasScale => (Field is not null || HasDatum) && !(Definition.Has("scale") && Definition["scale"] is null);
    public bool IsContinuous => Type is "quantitative" or "temporal";
    public bool IsMeasure => Type == "quantitative" && Bins is null;
    public object? Of(Row row) => HasDatum ? Datum : Field is null ? null : Value.Get(row, Field);
}

/// <summary>One mark with its data, ready to be drawn once there are scales.</summary>
internal sealed class Layer
{
    private static readonly HashSet<string> s_channels =
    [
        "x", "y", "x2", "y2", "xOffset", "yOffset", "theta", "theta2", "radius", "radius2", "color", "fill", "stroke", "opacity", "fillOpacity", "strokeOpacity",
        "size", "shape", "strokeWidth", "strokeDash", "angle", "text", "detail", "order",
    ];

    public string Mark { get; private set; } = "";
    public JsonObject Definition { get; private set; } = [];
    public Dictionary<string, Channel> Channels { get; } = [];
    public List<Channel> Details { get; } = [];

    /// <summary>Records before they were summed up, which the order of categories can depend on.</summary>
    public List<Row> RawRows { get; private set; } = [];
    public List<Row> Rows { get; set; } = [];
    public bool IsHorizontal { get; private set; }
    public bool IsUpright { get; private set; }
    public bool IsAggregated { get; private set; }

    /// <summary>"x", "y" or "theta" when the marks stand on top of each other.</summary>
    public string? Stacked { get; private set; }
    public string StackOffset { get; private set; } = "zero";

    /// <summary>Belongs to the line or area below it and has no say about the scales.</summary>
    public bool IsOverlay { get; set; }

    /// <summary>Draws in the color of the marks it belongs to rather than of its own.</summary>
    public bool IsFilled => Definition.Flag("filled") ?? Mark is not ("point" or "line" or "trail" or "rule");

    public Channel? this[string name] => Channels.GetValueOrDefault(name);

    public static Layer Create(JsonNode spec, JsonObject encoding, List<Row> rows, List<string> facets, Func<string, JsonNode?> setting)
    {
        var layer = new Layer { Mark = (spec["mark"] is JsonObject o ? o.Text("type") : spec["mark"]?.ToString()) ?? "" };
        layer.Definition = spec["mark"] as JsonObject ?? [];
        if (layer.Mark is not ("bar" or "line" or "trail" or "area" or "point" or "circle" or "square" or "rect" or "rule" or "tick" or "text" or "arc")) throw new NotSupportedException($"The mark “{layer.Mark}” is not supported.");
        layer.RawRows = rows;
        foreach (var (name, definition) in encoding)
        {
            if (definition is null || !s_channels.Contains(name)) continue;
            if (definition is JsonArray list)
            {
                foreach (var item in list.OfType<JsonObject>()) layer.Details.Add(layer.Read(name, item));
                continue;
            }
            var channel = definition is JsonObject ? layer.Read(name, definition) : throw new FormatException($"“{name}” must be an object in braces.");
            if (name is "detail") layer.Details.Add(channel);
            else layer.Channels[name] = channel;
        }
        if (layer.Mark == "arc" && layer["theta"] is null && layer["radius"] is null && layer["x"] is not null) throw new NotSupportedException("Arcs need “theta”.");
        layer.Orient();
        layer.Summarize(facets);
        layer.Stack(facets, setting);
        return layer;
    }

    /// <summary>Points and lines on top of a stacked area stand at the ends of its parts.</summary>
    public void FollowEndOf(Layer area)
    {
        if (area.Stacked is not { } name || this[name] is not { } channel) return;
        (Rows, Stacked, StackOffset) = (area.Rows, name, area.StackOffset);
        (channel.Field, channel.EndField) = (area[name]!.Field, area[name]!.EndField);
    }

    private static string TypeOf(JsonNode definition) => definition.Text("type") switch
    {
        "Q" or "quantitative" => "quantitative",
        "T" or "temporal" => "temporal",
        "O" or "ordinal" => "ordinal",
        "N" or "nominal" => "nominal",
        null or "" => definition.Text("aggregate") is not null || definition.Has("bin") && definition["bin"] is not null && definition.Flag("bin") != false ? "quantitative"
            : definition.Has("timeUnit") ? "temporal" : definition["sort"] is JsonArray ? "ordinal"
            : definition.Child("scale").Text("type") is "linear" or "log" or "pow" or "sqrt" or "symlog" ? "quantitative" : definition.Child("scale").Text("type") is "time" or "utc" ? "temporal" : "nominal",
        var other => throw new NotSupportedException($"The type “{other}” is not supported."),
    };

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private Channel Read(string name, JsonNode definition)
    {
        // Without a field of its own, a condition can bring one. Its test decides later which rows it is for.
        var source = definition.Has("field") || definition.Has("aggregate") || definition.Has("datum") ? definition
            : definition["condition"] is JsonObject condition && (condition.Has("field") || condition.Has("aggregate")) ? condition : definition;
        var channel = new Channel { Name = name, Definition = source, Whole = definition };
        if (source.Has("datum"))
        {
            channel.HasDatum = true;
            channel.Datum = source["datum"] is JsonObject date ? Transforms.DateOf(date) : Value.Of(source["datum"]);
            channel.Type = source.Text("type") is not null || source.Has("scale") ? TypeOf(source) : channel.Datum is double ? "quantitative" : channel.Datum is DateTime ? "temporal" : "nominal";
            if (channel.Type == "temporal") channel.Datum = Value.Date(channel.Datum);
            channel.Title = source.Text("title") ?? "";
            return channel;
        }
        string? field = source["field"] is JsonValue f ? f.ToString() : null, aggregate = source.Text("aggregate");
        if (source["aggregate"] is JsonObject) throw new NotSupportedException("“argmin” and “argmax” are not supported.");
        if (field is null && aggregate is null) return channel;
        channel.Type = TypeOf(source);
        channel.Title = field?.Replace("\\", "", StringComparison.Ordinal) ?? "";
        if (aggregate is not null)
        {
            channel.Aggregate = aggregate;
            channel.Field = $"{aggregate}_{field ?? "*"}";
            channel.Title = aggregate == "count" ? "Count of Records" : aggregate == "distinct" ? $"Distinct {channel.Title}" : $"{Capital(aggregate)} of {channel.Title}";
        }
        else if (source["bin"] is { } bin && source.Flag("bin") != false)
        {
            if (bin.ToString() == "binned" || bin.Flag("binned") == true)
            {
                channel.Field = field;
                channel.Bins = (0, 0, bin.Number("step") ?? 0);
            }
            else
            {
                (channel.Field, channel.EndField) = ($"bin_{field}", $"bin_{field}_end");
                RawRows = RawRows.ConvertAll(static r => new Row(r));
                channel.Bins = Transforms.AddBins(RawRows, field!, bin, name is "x" or "y" ? 10 : 6, channel.Field, channel.EndField);
                if (!channel.IsContinuous)
                {
                    string range = channel.Field + "_range";
                    foreach (var row in RawRows) row[range] = row[channel.Field] is null ? null : $"{Formats.Number(Value.Number(row[channel.Field]), "")} – {Formats.Number(Value.Number(row[channel.EndField]), "")}";
                    (channel.Field, channel.EndField, channel.Bins) = (range, null, null);
                }
                channel.Title += " (binned)";
            }
        }
        else if (source["timeUnit"] is { } unit)
        {
            string text = (unit as JsonObject).Text("unit") ?? unit.ToString();
            channel.Unit = TimeUnit.PartsOf(text);
            (channel.Field, channel.EndField) = ($"{text}_{field}", $"{text}_{field}_end");
            RawRows = Transforms.AddTimeUnit(RawRows, field!, text, unit.Number("step") ?? 1, channel.Field);
            string parts = text.StartsWith("utc", StringComparison.Ordinal) ? text[3..] : text;
            channel.Title += $" ({string.Join('-', new[] { "year", "quarter", "month", "week", "dayofyear", "date", "day", "hours", "minutes", "seconds", "milliseconds" }.Where(channel.Unit.Contains))})";
            if (parts.Length == 0) channel.Title = field!;
        }
        else
        {
            channel.Field = field;
            if (channel.Type == "temporal")
            {
                // Dates are compared, grouped and drawn as such from here on.
                string date = "date_" + field;
                RawRows = RawRows.ConvertAll(r => new Row(r) { [date] = Value.Date(Value.Get(r, field!)) });
                channel.Field = date;
            }
        }
        if (source.Has("title")) channel.Title = source["title"] is JsonArray lines ? string.Join('\n', lines) : source["title"]?.ToString() ?? "";
        return channel;
    }

    private void Orient()
    {
        var (x, y) = (this["x"], this["y"]);
        string? given = Definition.Text("orient");
        bool hasX2 = this["x2"] is not null, hasY2 = this["y2"] is not null, measuresX = x is { IsMeasure: true }, measuresY = y is { IsMeasure: true };
        if (given is not null) IsHorizontal = given == "horizontal";
        else if (Mark == "rule") IsHorizontal = hasX2 || x is null && y is not null;
        else if (Mark is "bar" or "text" && x?.Field is not null && y is { Aggregate: not null } && x.Aggregate is null) IsHorizontal = false;
        else if (Mark is "bar" or "text" && y?.Field is not null && x is { Aggregate: not null } && y.Aggregate is null) IsHorizontal = true;
        else if (hasX2 && !hasY2 && x?.Bins is null) IsHorizontal = true;
        else if (hasY2 && y?.Bins is null) IsHorizontal = false;
        else if (measuresX != measuresY) IsHorizontal = measuresX;
        else IsHorizontal = !measuresX && y is { Type: "temporal" } && x is not { Type: "temporal" };
        if (Mark == "tick" && given is null) IsUpright = IsHorizontal;
        else if (Mark == "tick") IsUpright = given == "vertical";
    }

    private void Summarize(List<string> facets)
    {
        Rows = RawRows;
        var all = Channels.Values.Concat(Details).ToList();
        IsAggregated = all.Exists(static c => c.Aggregate is not null);
        if (!IsAggregated) return;
        var by = all.Where(static c => c.Aggregate is null && c.Field is not null).SelectMany(static c => new[] { c.Field!, c.EndField }).OfType<string>().Concat(facets).Distinct().ToList();
        // Tests of conditions can need more than the channels show.
        Rows = Transforms.Groups(RawRows, by).ConvertAll(group =>
        {
            var row = new Row();
            foreach (string name in group[0].Keys) if (by.Count > 0 && group.TrueForAll(r => Value.Key(r.GetValueOrDefault(name)) == Value.Key(group[0][name]))) row[name] = group[0][name];
            foreach (string field in by) row[field] = Value.Get(group[0], field);
            foreach (var channel in all) if (channel.Aggregate is { } op) row[channel.Field!] = Transforms.Summary(op, channel.Definition.Text("field"), group);
            return row;
        });
    }

    private void Stack(List<string> facets, Func<string, JsonNode?> setting)
    {
        if (Mark is "rect" or "rule" && !Channels.Values.Any(static c => c.Definition.Text("stack") is not null)) return;
        string name = Mark == "arc" || this["theta"] is not null ? "theta" : this["x"] is { IsMeasure: true } && this["y"] is { IsMeasure: true } ? IsHorizontal ? "x" : "y" : this["x"] is { IsMeasure: true } ? "x" : "y";
        if (this[name] is not { IsMeasure: true, Field: { } field } channel || this[name + "2"] is not null) return;
        string? offset = channel.Definition.Has("stack") ? channel.Definition.Flag("stack") is { } flag ? flag ? "zero" : null : channel.Definition.Text("stack")
            : Mark is "bar" or "area" or "arc" ? (setting("stack") is JsonValue v ? v.ToString() : "zero") : null;
        if (offset is null or "none" || channel.Aggregate is not (null or "count" or "sum" or "distinct" or "valid" or "missing") || channel.Definition.Child("scale").Text("type") is { } type and not "linear") return;
        var dimensions = new[] { name == "theta" ? this["radius"] : this[name == "x" ? "y" : "x"], this[name == "x" ? "yOffset" : "xOffset"] }.OfType<Channel>().Where(static c => c.Field is not null && !c.IsMeasure).Select(static c => c.Field!).Concat(facets).ToList();
        var by = Channels.Values.Where(static c => c.Name is "color" or "fill" or "stroke" or "opacity" or "size" or "strokeWidth" or "shape").Concat(Details).Where(c => c.Field is not null && c.Aggregate is null && !dimensions.Contains(c.Field)).ToList();
        if (by.Count == 0 && Mark != "arc") return;
        Comparison<Row> order;
        var orders = Details.Where(static d => d.Name == "order").ToList();
        if (this["order"] is { } one) orders.Add(one);
        if (orders.Exists(static o => o.Field is not null)) order = (a, b) => Transforms.CompareBy(a, b, [.. orders.Where(static o => o.Field is not null).Select(static o => (o.Field!, o.Definition.Text("sort") == "descending"))]);
        else
        {
            // Legends and stacks must be read in the same direction.
            var places = by.ConvertAll(c => (c.Field, Index: c.Definition.Child("scale").Child("domain") as JsonArray ?? c.Definition["sort"] as JsonArray)).ConvertAll(static p => (p.Field, Index: p.Index?.Select((d, i) => (Key: Value.Key(Value.Of(d)), i)).DistinctBy(static d => d.Key).ToDictionary(static d => d.Key, static d => d.i)));
            bool isDown = name == "y";
            order = (a, b) =>
            {
                foreach (var (column, index) in places)
                {
                    object? x = Value.Get(a, column!), y = Value.Get(b, column!);
                    int result = index is null ? Value.Compare(x, y) : index.GetValueOrDefault(Value.Key(x), int.MaxValue).CompareTo(index.GetValueOrDefault(Value.Key(y), int.MaxValue));
                    if (result != 0) return isDown ? -result : result;
                }
                return 0;
            };
        }
        if (Mark is "area" or "line" && dimensions.Count == 1 + facets.Count) FillGaps(field, dimensions, [.. by.Select(static c => c.Field!)]);
        string from = $"stack_{field}", to = $"stack_{field}_end";
        Rows = Transforms.Stack(Rows, field, dimensions, offset, order, from, to);
        (channel.Field, channel.EndField, Stacked, StackOffset) = (from, to, name, offset);
    }

    /// <summary>An area lies on the ones below it all the way, so records that are missing count as zero.</summary>
    private void FillGaps(string field, List<string> dimensions, List<string> by)
    {
        var added = new List<Row>();
        foreach (var part in Transforms.Groups(Rows, dimensions[1..]))
        {
            var places = part.DistinctBy(r => Value.Key(Value.Get(r, dimensions[0]))).ToList();
            var series = Transforms.Groups(part, by);
            if ((long)places.Count * series.Count > 100_000) return;
            foreach (var one in series)
            {
                var known = one.Select(r => Value.Key(Value.Get(r, dimensions[0]))).ToHashSet();
                foreach (var place in places)
                {
                    if (known.Contains(Value.Key(Value.Get(place, dimensions[0])))) continue;
                    var row = new Row(place) { [field] = 0.0 };
                    foreach (string name in by) row[name] = Value.Get(one[0], name);
                    added.Add(row);
                }
            }
        }
        if (added.Count > 0) Rows = [.. Rows, .. added];
    }
}
