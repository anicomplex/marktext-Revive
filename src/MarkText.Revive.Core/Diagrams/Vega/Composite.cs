using System.Text.Json.Nodes;

namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>Marks that stand for several others: box plots, error bars and error bands.</summary>
internal static class Composite
{
    public static IEnumerable<(JsonObject Mark, List<Row> Rows, JsonObject Encoding)> Expand(string kind, JsonObject mark, JsonObject encoding, List<Row> rows, List<string> facets)
    {
        static bool Measures(JsonNode? c) => c is JsonObject && (c.Text("type") is "quantitative" or "Q" || c.Text("aggregate") is not null) && c.Child("bin") is null;
        bool isHorizontal = mark.Text("orient") is { } orient ? orient == "horizontal" : Measures(encoding["x"]) && !Measures(encoding["y"]) || Measures(encoding["x"]) && encoding["y"].Text("type") is "ordinal" or "nominal";
        string axis = isHorizontal ? "x" : "y";
        if (encoding[axis] is not JsonObject measure || measure.Text("field") is not { } field) throw new FormatException($"“{kind}” needs a number on one of its axes.");
        var by = encoding.Where(e => e.Key != axis && e.Value is JsonObject c && c.Text("field") is not null && c.Text("aggregate") is null).Select(static e => e.Value.Text("field")!).Concat(facets).Distinct().ToList();
        var groups = Transforms.Groups(rows, by);
        var color = mark["color"];

        (JsonObject, List<Row>, JsonObject) Part(string type, List<Row> data, string from, string? to, Action<JsonObject>? style = null, bool isPlain = false)
        {
            var part = new JsonObject { ["type"] = type };
            if (color is not null) part["color"] = color.DeepClone();
            style?.Invoke(part);
            var channels = (JsonObject)encoding.DeepClone();
            foreach (string name in (string[])["size", "x2", "y2"]) channels.Remove(name);
            if (isPlain && color is null) foreach (string name in (string[])["color", "fill"]) if (channels[name] is JsonObject own && own.Text("field") is null) channels.Remove(name);
            var place = (JsonObject)measure.DeepClone();
            place.Remove("aggregate");
            (place["field"], place["type"]) = (from, "quantitative");
            place["title"] ??= field;
            channels[axis] = place;
            if (to is not null) channels[axis + "2"] = new JsonObject { ["field"] = to, ["title"] = place["title"]!.ToString() };
            part["orient"] = isHorizontal == (type is not "tick") ? "horizontal" : "vertical";
            return (part, data, channels);
        }

        Row Base(List<Row> group)
        {
            var row = new Row();
            foreach (string name in by) row[name] = Value.Get(group[0], name);
            return row;
        }

        if (kind != "boxplot")
        {
            string extent = mark.Text("extent") ?? "stderr", center = mark.Text("center") ?? (extent == "iqr" ? "median" : "mean");
            string? second = encoding[axis + "2"].Text("field");
            var bounds = groups.ConvertAll(group =>
            {
                var row = Base(group);
                double middle = Value.Number(Transforms.Summary(center, field, group));
                (row["lower"], row["upper"]) = second is not null ? (Value.Get(group[0], field), Value.Get(group[0], second)) : extent switch
                {
                    "iqr" => (Transforms.Summary("q1", field, group), Transforms.Summary("q3", field, group)),
                    "ci" => (Transforms.Summary("ci0", field, group), Transforms.Summary("ci1", field, group)),
                    "stderr" or "stdev" => Value.Number(Transforms.Summary(extent, field, group)) is var d ? (middle - d, middle + d) : default((object?, object?)),
                    _ => throw new NotSupportedException($"The extent “{extent}” is not supported."),
                };
                return row;
            });
            if (kind == "errorband")
            {
                yield return Part("area", bounds, "lower", "upper", static p => p["opacity"] = 0.3);
                yield break;
            }
            yield return Part("rule", bounds, "lower", "upper");
            if (!IsOn(mark["ticks"])) yield break;
            yield return Part("tick", bounds, "lower", null);
            yield return Part("tick", bounds, "upper", null);
            yield break;
        }

        bool isWhole = mark.Text("extent") == "min-max";
        double reach = mark.Number("extent") ?? 1.5;
        var outside = new List<Row>();
        var boxes = groups.ConvertAll(group =>
        {
            var row = Base(group);
            var valid = group.FindAll(r => double.IsFinite(Value.Measure(Value.Get(r, field))));
            if (valid.Count == 0) return row;
            double q1 = Value.Number(Transforms.Summary("q1", field, valid)), q3 = Value.Number(Transforms.Summary("q3", field, valid)), room = isWhole ? double.PositiveInfinity : reach * (q3 - q1);
            var inside = valid.FindAll(r => Value.Measure(Value.Get(r, field)) is var v && v >= q1 - room && v <= q3 + room);
            outside.AddRange(valid.Except(inside));
            (row["q1"], row["q3"], row["median"]) = (q1, q3, Transforms.Summary("median", field, valid));
            (row["low"], row["high"]) = inside.Count == 0 ? (q1, q3) : (inside.Min(r => Value.Measure(Value.Get(r, field))), inside.Max(r => Value.Measure(Value.Get(r, field))));
            return row;
        });
        double size = mark.Number("size") ?? 14;
        yield return Part("rule", boxes, "low", "q1", null, true);
        yield return Part("rule", boxes, "q3", "high", null, true);
        yield return Part("bar", boxes, "q1", "q3", p => p["size"] = size);
        yield return Part("tick", boxes, "median", null, p => (p["size"], p["color"], p["opacity"]) = (size, "white", 1));
        if (outside.Count > 0) yield return Part("point", outside, field, null);
    }

    private static bool IsOn(JsonNode? option) => option is JsonObject || option is JsonValue v && v.ToString() == "true";
}
