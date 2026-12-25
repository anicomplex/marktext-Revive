using System.Globalization;
using System.Text.Json.Nodes;

namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>Reads the records of a chart and works through its list of transformations.</summary>
internal static class Transforms
{
    private const int MostRows = 200_000;

    // ---- Helpers for JSON --------------------------------------------------------------------------------------

    public static string? Text(this JsonNode? node, string name) => node is JsonObject o && o[name] is JsonValue v ? v.ToString() : null;
    public static double? Number(this JsonNode? node, string name) => node is JsonObject o && o[name] is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number ? Value.Double(v) : null;
    public static bool? Flag(this JsonNode? node, string name) => node is JsonObject o && o[name] is JsonValue v && v.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False ? o[name]!.GetValue<bool>() : null;
    public static JsonNode? Child(this JsonNode? node, string name) => node is JsonObject o ? o[name] : null;
    public static bool Has(this JsonNode? node, string name) => node is JsonObject o && o.ContainsKey(name);

    public static List<string> Names(JsonNode? node) => node switch
    {
        JsonArray a => a.Select(static n => n is JsonObject o ? o.Text("field") ?? "" : n?.ToString() ?? "").ToList(),
        JsonValue v => [v.ToString()],
        _ => [],
    };

    // ---- Data --------------------------------------------------------------------------------------------------

    public static List<Row> Load(JsonNode? data, JsonNode? datasets)
    {
        if (data is not JsonObject source) return [];
        if (source.Text("url") is { } url) throw new NotSupportedException($"The data is not part of the document: {url}\nCharts show only data that stands in “values”.");
        var rows = new List<Row>();
        if (source["sequence"] is JsonObject sequence)
        {
            double start = sequence.Number("start") ?? 0, stop = sequence.Number("stop") ?? 0, step = sequence.Number("step") ?? 1;
            int count = (int)Math.Clamp(Math.Ceiling((stop - start) / step), 0, MostRows);
            string name = sequence.Text("as") ?? "data";
            Effort.Spend(8 * count);
            for (int i = 0; i < count; i++) rows.Add(new Row { [name] = start + i * step });
            return rows;
        }
        var values = source["values"] ?? (source.Text("name") is { } known ? datasets.Child(known) : null);
        var format = source["format"];
        if (values is JsonValue text)
        {
            string type = format.Text("type") ?? "json";
            if (type is "csv" or "tsv" or "dsv") return Convert(Table(text.ToString(), type == "csv" ? ',' : type == "tsv" ? '\t' : (format.Text("delimiter") ?? ",")[0]), format, true);
            try { values = JsonNode.Parse(text.ToString()); }
            catch (System.Text.Json.JsonException e) { throw new FormatException($"“values” holds no data: {e.Message}", e); }
        }
        if (format.Text("property") is { } property) foreach (string part in property.Split('.')) values = values.Child(part);
        foreach (var item in values as JsonArray ?? (values is null ? [] : [values.DeepClone()]))
        {
            if (rows.Count >= MostRows) throw new NotSupportedException($"More than {MostRows:N0} records");
            rows.Add(Value.Of(item) as Row ?? new Row { ["data"] = Value.Of(item) });
        }
        return Convert(rows, format, false);
    }

    private static List<Row> Convert(List<Row> rows, JsonNode? format, bool isText)
    {
        var kinds = format.Child("parse") as JsonObject;
        foreach (var row in rows)
        {
            foreach (string name in row.Keys.ToList())
            {
                if (kinds?[name]?.ToString() is { } kind)
                    row[name] = kind == "number" ? row[name] is null ? null : Value.Number(row[name]) : kind == "boolean" ? row[name] is string s ? s == "true" : Value.IsTrue(row[name]) : kind.StartsWith("date", StringComparison.Ordinal) || kind.StartsWith("utc", StringComparison.Ordinal) ? Value.Date(row[name]) : row[name] is null ? null : Value.Text(row[name]);
                else if (isText && row[name] is string text)
                    row[name] = text.Length == 0 ? null : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : text;
            }
        }
        return rows;
    }

    private static List<Row> Table(string text, char delimiter)
    {
        var lines = new List<List<string>>();
        var line = new List<string>();
        var cell = new System.Text.StringBuilder();
        bool isQuoted = false;
        for (int i = 0; i <= text.Length; i++)
        {
            char c = i < text.Length ? text[i] : '\n';
            if (isQuoted && i < text.Length)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') cell.Append(text[i++]);
                else isQuoted = false;
            }
            else if (c == '"' && cell.Length == 0) isQuoted = true;
            else if (c == delimiter || c == '\n')
            {
                line.Add(cell.ToString());
                cell.Clear();
                if (c != '\n') continue;
                if (line.Count > 1 || line[0].Length > 0) lines.Add(line);
                line = [];
            }
            else if (c != '\r') cell.Append(c);
        }
        var rows = new List<Row>();
        foreach (var values in lines.Skip(1))
        {
            var row = new Row();
            for (int i = 0; i < lines[0].Count; i++) row[lines[0][i]] = i < values.Count ? values[i] : null;
            rows.Add(row);
        }
        return rows;
    }

    // ---- Transformations ---------------------------------------------------------------------------------------

    public static List<Row> Apply(List<Row> rows, JsonNode? transforms, JsonNode? datasets)
    {
        if (transforms is not JsonArray list) return rows;
        foreach (var step in list)
        {
            if (step.Has("calculate"))
            {
                var expression = Expression.Parse(step.Text("calculate") ?? "");
                string name = step.Text("as") ?? "";
                rows = [.. rows.Select(r => new Row(r) { [name] = expression(r) })];
            }
            else if (step.Has("filter"))
            {
                var test = Predicate(step!["filter"]);
                rows = [.. rows.Where(test)];
            }
            else if (step.Has("aggregate") || step.Has("joinaggregate")) rows = Aggregate(rows, step);
            else if (step.Has("bin")) rows = Bin(rows, step);
            else if (step.Has("timeUnit"))
            {
                string unit = step.Text("timeUnit") ?? step.Child("timeUnit").Text("unit") ?? "year", field = step.Text("field") ?? "", name = step.Text("as") ?? field;
                rows = AddTimeUnit(rows, field, unit, step.Child("timeUnit").Number("step") ?? 1, name);
            }
            else if (step.Has("fold"))
            {
                var fields = Names(step!["fold"]);
                var names = Names(step["as"]);
                (string key, string value) = names.Count == 2 ? (names[0], names[1]) : ("key", "value");
                rows = [.. rows.SelectMany(r => fields.Select(f => new Row(r) { [key] = f, [value] = Value.Get(r, f) }))];
            }
            else if (step.Has("flatten"))
            {
                var fields = Names(step!["flatten"]);
                var names = step["as"] is null ? fields : Names(step["as"]);
                rows = [.. rows.SelectMany(r =>
                {
                    var lists = fields.Select(f => Value.Get(r, f) as List<object?> ?? []).ToList();
                    return Enumerable.Range(0, lists.Count == 0 ? 0 : lists.Max(static l => l.Count)).Select(i =>
                    {
                        var row = new Row(r);
                        for (int f = 0; f < fields.Count; f++) row[names[f]] = i < lists[f].Count ? lists[f][i] : null;
                        return row;
                    });
                })];
            }
            else if (step.Has("stack"))
            {
                var names = Names(step!["as"]);
                string from = names.Count > 0 ? names[0] : "stack_start", to = names.Count > 1 ? names[1] : from + "_end";
                var sort = SortFields(step["sort"]);
                rows = Stack(rows, step.Text("stack") ?? "", Names(step["groupby"]), step.Text("offset") ?? "zero", (a, b) => CompareBy(a, b, sort), from, to);
            }
            else if (step.Has("window")) rows = Window(rows, step);
            else if (step.Has("lookup"))
            {
                var from = step!["from"];
                string key = from.Text("key") ?? "";
                var other = new Dictionary<string, Row>();
                foreach (var row in Load(from.Child("data"), datasets)) other.TryAdd(Value.Key(Value.Get(row, key)), row);
                var fields = Names(from.Child("fields"));
                var names = step["as"] is null ? fields : Names(step["as"]);
                object? missing = Value.Of(step["default"]);
                string field = step.Text("lookup") ?? "";
                rows = [.. rows.Select(r =>
                {
                    var row = new Row(r);
                    var found = other.GetValueOrDefault(Value.Key(Value.Get(r, field)));
                    if (fields.Count == 0 && names.Count == 1) row[names[0]] = found;
                    for (int i = 0; i < Math.Min(fields.Count, names.Count); i++) row[names[i]] = found is null ? missing : Value.Get(found, fields[i]);
                    return row;
                })];
            }
            else throw new NotSupportedException($"The transformation “{(step as JsonObject)?.FirstOrDefault().Key}” is not supported.");
            if (rows.Count > MostRows) throw new NotSupportedException($"More than {MostRows:N0} records");
        }
        return rows;
    }

    public static Func<Row, bool> Predicate(JsonNode? node)
    {
        if (node is JsonValue text)
        {
            var expression = Expression.Parse(text.ToString());
            return r => Value.IsTrue(expression(r));
        }
        if (node is not JsonObject test) return static _ => true;
        if (test["and"] is JsonArray all)
        {
            var parts = all.Select(Predicate).ToList();
            return r => parts.TrueForAll(p => p(r));
        }
        if (test["or"] is JsonArray any)
        {
            var parts = any.Select(Predicate).ToList();
            return r => parts.Exists(p => p(r));
        }
        if (test.ContainsKey("not"))
        {
            var inner = Predicate(test["not"]);
            return r => !inner(r);
        }
        // Nothing is ever selected in a document, and an empty selection means everything.
        if (test.Text("field") is not { } field) return static _ => true;
        var unit = test.Text("timeUnit") is { } name ? TimeUnit.PartsOf(name) : null;
        object? Get(Row r) => unit is null ? Value.Get(r, field) : Value.Date(Value.Get(r, field)) is { } t ? TimeUnit.Floor(t, unit) : null;
        object? Limit(JsonNode? value) => value is JsonObject parts ? DateOf(parts) : Value.Of(value) is var v && unit is not null && v is double number ? DateOf(new JsonObject { [unit.First()] = number }) : v;
        if (test["oneOf"] is JsonArray choices)
        {
            var keys = choices.Select(c => Value.Key(Limit(c))).ToHashSet();
            return r => keys.Contains(Value.Key(Get(r)));
        }
        if (test["range"] is JsonArray { Count: 2 } range)
        {
            object? low = Limit(range[0]), high = Limit(range[1]);
            return r => Get(r) is { } v && (low is null || Compare(v, low) >= 0) && (high is null || Compare(v, high) <= 0);
        }
        foreach (var (key, compare) in new (string, Func<int, bool>)[] { ("lt", static c => c < 0), ("lte", static c => c <= 0), ("gt", static c => c > 0), ("gte", static c => c >= 0) })
        {
            if (!test.ContainsKey(key)) continue;
            object? limit = Limit(test[key]);
            return r => Get(r) is { } v && compare(Compare(v, limit));
        }
        if (test.ContainsKey("equal"))
        {
            object? limit = Limit(test["equal"]);
            return r => Value.Key(Get(r)) == Value.Key(limit);
        }
        if (test.ContainsKey("valid")) return r => (Get(r) is { } v && v is not double.NaN) == (test.Flag("valid") ?? true);
        throw new NotSupportedException($"The filter {test.ToJsonString()} is not supported.");

        static int Compare(object? a, object? b) => b is DateTime && Value.Date(a) is { } t ? Value.Compare(t, b) : Value.Compare(a, b);
    }

    public static DateTime DateOf(JsonObject parts)
    {
        var months = CultureInfo.InvariantCulture.DateTimeFormat;
        double month = parts.Number("month") ?? 1;
        if (parts.Text("month") is { Length: >= 3 } name) month = Array.FindIndex(months.AbbreviatedMonthNames, m => m.Length > 0 && name.StartsWith(m, StringComparison.OrdinalIgnoreCase)) + 1;
        if (parts.Number("quarter") is { } quarter) month = quarter * 3 - 2;
        var date = new DateTime((int)(parts.Number("year") ?? 2012), (int)Math.Clamp(month, 1, 12), 1).AddDays((parts.Number("date") ?? 1) - 1);
        if (parts.Number("day") is { } day) date = new DateTime(2012, 1, 1 + (int)day % 7);
        return date.AddHours(parts.Number("hours") ?? 0).AddMinutes(parts.Number("minutes") ?? 0).AddSeconds(parts.Number("seconds") ?? 0).AddMilliseconds(parts.Number("milliseconds") ?? 0);
    }

    // ---- Groups ------------------------------------------------------------------------------------------------

    public static List<List<Row>> Groups(IEnumerable<Row> rows, IReadOnlyList<string> by)
    {
        var groups = new Dictionary<string, List<Row>>();
        var order = new List<List<Row>>();
        Effort.Spend((rows.TryGetNonEnumeratedCount(out int count) ? count : 0) * (long)(by.Count + 1));
        foreach (var row in rows)
        {
            string key = by.Count == 1 ? Value.Key(Value.Get(row, by[0])) : string.Join('\u0001', by.Select(f => Value.Key(Value.Get(row, f))));
            if (!groups.TryGetValue(key, out var group)) order.Add(groups[key] = group = []);
            group.Add(row);
        }
        return order;
    }

    public static object? Summary(string op, string? field, List<Row> rows)
    {
        if (op == "count") return (double)rows.Count;
        Effort.Spend(rows.Count);
        var all = rows.ConvertAll(r => field is null or "*" ? null : Value.Get(r, field));
        var valid = all.Where(static v => v is not null and not double.NaN and not "").ToList();
        switch (op)
        {
            case "valid": return (double)valid.Count;
            case "missing": return (double)all.Count(static v => v is null or "");
            case "distinct": return (double)all.Select(Value.Key).Distinct().Count();
            case "values": return rows.Cast<object?>().ToList();
        }
        if (valid.Count == 0) return op == "sum" ? 0.0 : null;
        if (op is "min" or "max") return op == "min" ? valid.Aggregate(static (a, b) => Value.Compare(a, b) <= 0 ? a : b) : valid.Aggregate(static (a, b) => Value.Compare(a, b) >= 0 ? a : b);
        var numbers = valid.ConvertAll(Value.Number);
        double mean = numbers.Average();
        double Variance(int less) => numbers.Count > less ? numbers.Sum(n => (n - mean) * (n - mean)) / (numbers.Count - less) : 0;
        switch (op)
        {
            case "sum": return numbers.Sum();
            case "product": return numbers.Aggregate(1.0, static (a, b) => a * b);
            case "mean" or "average": return mean;
            case "variance": return Variance(1);
            case "variancep": return Variance(0);
            case "stdev": return Math.Sqrt(Variance(1));
            case "stdevp": return Math.Sqrt(Variance(0));
            case "stderr": return Math.Sqrt(Variance(1) / numbers.Count);
            case "ci0": return mean - 1.96 * Math.Sqrt(Variance(1) / numbers.Count);
            case "ci1": return mean + 1.96 * Math.Sqrt(Variance(1) / numbers.Count);
            case "median" or "q1" or "q3":
                numbers.Sort();
                double at = (numbers.Count - 1) * (op == "median" ? 0.5 : op == "q1" ? 0.25 : 0.75);
                int below = (int)at;
                return numbers[below] + (below + 1 < numbers.Count ? (at - below) * (numbers[below + 1] - numbers[below]) : 0);
            default: throw new NotSupportedException($"The aggregation “{op}” is not supported.");
        }
    }

    private static List<Row> Aggregate(List<Row> rows, JsonNode? step)
    {
        bool joins = step.Has("joinaggregate");
        var by = Names(step!["groupby"]);
        var operations = (step[joins ? "joinaggregate" : "aggregate"] as JsonArray ?? []).Select(static o => (Op: o.Text("op") ?? "count", Field: o.Text("field"), As: o.Text("as"))).ToList();
        var result = new List<Row>();
        foreach (var group in Groups(rows, by))
        {
            var summary = new Row();
            foreach (var (op, field, name) in operations) summary[name ?? (field is null ? op : $"{op}_{field}")] = Summary(op, field, group);
            if (!joins)
            {
                foreach (string field in by) summary[field] = Value.Get(group[0], field);
                result.Add(summary);
                continue;
            }
            foreach (var row in group)
            {
                var joined = new Row(row);
                foreach (var (name, value) in summary) joined[name] = value;
                result.Add(joined);
            }
        }
        return result;
    }

    // ---- Bins --------------------------------------------------------------------------------------------------

    /// <summary>Limits and width of bins with round numbers, as vega-statistics finds them.</summary>
    public static (double Start, double Stop, double Step) BinsOf(double min, double max, JsonNode? options, int most)
    {
        if (options.Child("extent") is JsonArray { Count: 2 } extent) (min, max) = (Value.Number(Value.Of(extent[0])), Value.Number(Value.Of(extent[1])));
        double limit = Math.Max(1, options.Number("maxbins") ?? most), least = options.Number("minstep") ?? 0;
        double span = max - min is var s && s > 0 ? s : Math.Abs(min) is var m && m > 0 ? m : 1, step;
        if (options.Number("step") is > 0 and var given) step = given;
        else
        {
            int level = (int)Math.Ceiling(Math.Log10(limit));
            step = Math.Max(least, Math.Pow(10, Math.Round(Math.Log10(span)) - level));
            step = Math.Max(step, 1e-300);
            while (Math.Ceiling(span / step) > limit) step *= 10;
            foreach (double part in (double[])[5, 2])
            {
                double smaller = step / part;
                if (smaller >= least && span / smaller <= limit) step = smaller;
            }
        }
        if (options.Flag("nice") == false) return (min, max, step);
        double power = Math.Log10(step), epsilon = Math.Pow(10, -(power >= 0 ? 0 : Math.Truncate(-power) + 1) - 1), start = Math.Floor(min / step + epsilon) * step;
        if (min < start) start -= step;
        double stop = Math.Ceiling(max / step) * step;
        return (start, stop == start ? start + step : stop, step);
    }

    public static (double Start, double Stop, double Step) AddBins(List<Row> rows, string field, JsonNode? options, int most, string from, string to)
    {
        var numbers = rows.Select(r => Value.Measure(Value.Get(r, field))).Where(double.IsFinite).ToList();
        var bins = numbers.Count == 0 ? (0, 1, 1) : BinsOf(numbers.Min(), numbers.Max(), options as JsonObject, most);
        foreach (var row in rows)
        {
            double value = Value.Measure(Value.Get(row, field));
            if (!double.IsFinite(value))
            {
                (row[from], row[to]) = (null, null);
                continue;
            }
            // A value at the very end belongs to the last bin.
            double index = Math.Floor((Math.Clamp(value, bins.Start, bins.Stop - bins.Step / 2) - bins.Start) / bins.Step + 1e-10);
            (row[from], row[to]) = (Clean(bins.Start + index * bins.Step), Clean(bins.Start + (index + 1) * bins.Step));
        }
        return bins;
    }

    private static double Clean(double value) => Math.Round(value, 12);

    private static List<Row> Bin(List<Row> rows, JsonNode? step)
    {
        var names = Names(step!["as"]);
        string field = step.Text("field") ?? "", from = names.Count > 0 ? names[0] : "bin_" + field;
        rows = [.. rows.Select(static r => new Row(r))];
        AddBins(rows, field, step["bin"], 10, from, names.Count > 1 ? names[1] : from + "_end");
        return rows;
    }

    public static List<Row> AddTimeUnit(List<Row> rows, string field, string unit, double step, string name)
    {
        var parts = TimeUnit.PartsOf(unit);
        return [.. rows.Select(r =>
        {
            var row = new Row(r);
            var start = Value.Date(Value.Get(r, field)) is { } t ? TimeUnit.Floor(t, parts, step) : (DateTime?)null;
            row[name] = start;
            row[name + "_end"] = start is { } s ? TimeUnit.Next(s, parts, step) : null;
            return row;
        })];
    }

    // ---- Order, stacks and windows -----------------------------------------------------------------------------

    public static List<(string Field, bool IsDescending)> SortFields(JsonNode? sort) => sort switch
    {
        JsonArray list => list.Select(static s => (s.Text("field") ?? "", s.Text("order") == "descending")).ToList(),
        JsonObject one => [(one.Text("field") ?? "", one.Text("order") == "descending")],
        _ => [],
    };

    public static int CompareBy(Row a, Row b, List<(string Field, bool IsDescending)> fields)
    {
        foreach (var (field, isDescending) in fields)
        {
            int order = Value.Compare(Value.Get(a, field), Value.Get(b, field));
            if (order != 0) return isDescending ? -order : order;
        }
        return 0;
    }

    public static List<Row> Stack(List<Row> rows, string field, List<string> by, string offset, Comparison<Row> order, string from, string to)
    {
        var copies = rows.ConvertAll(static r => new Row(r));
        var groups = Groups(copies, by);
        double most = offset == "center" ? groups.Count == 0 ? 0 : groups.Max(g => g.Sum(r => Math.Abs(Value.Measure(Value.Get(r, field)) is var v && double.IsFinite(v) ? v : 0))) : 0;
        foreach (var group in groups)
        {
            double Of(Row r) => Value.Measure(Value.Get(r, field)) is var v && double.IsFinite(v) ? v : 0;
            var sorted = group.Order(Comparer<Row>.Create(order)).ToList();
            double total = sorted.Sum(r => Math.Abs(Of(r))), up = offset == "center" ? (most - total) / 2 : 0, down = 0;
            foreach (var row in sorted)
            {
                double value = Of(row);
                if (offset == "normalize") value = total == 0 ? 0 : value / total;
                if (offset is "normalize" or "center") value = Math.Abs(value);
                if (value < 0)
                {
                    (row[from], row[to]) = (down, down + value);
                    down += value;
                }
                else
                {
                    (row[from], row[to]) = (up, up + value);
                    up += value;
                }
            }
        }
        return copies;
    }

    private static List<Row> Window(List<Row> rows, JsonNode? step)
    {
        var sort = SortFields(step!["sort"]);
        var frame = step["frame"] as JsonArray;
        int? before = step["frame"] is null || frame?[0] is null ? null : (int)Value.Number(Value.Of(frame[0])), after = step["frame"] is null ? 0 : frame?[1] is null ? null : (int)Value.Number(Value.Of(frame[1]));
        var operations = (step["window"] as JsonArray ?? []).Select(static o => (Op: o.Text("op") ?? "", Field: o.Text("field"), Param: o.Number("param") ?? 1, As: o.Text("as") ?? "")).ToList();
        var copies = rows.ConvertAll(static r => new Row(r));
        foreach (var group in Groups(copies, Names(step["groupby"])))
        {
            var sorted = sort.Count == 0 ? group : [.. group.Order(Comparer<Row>.Create((a, b) => CompareBy(a, b, sort)))];
            foreach (var (op, field, param, name) in operations)
            {
                double rank = 0, dense = 0, sum = 0;
                for (int i = 0; i < sorted.Count; i++)
                {
                    bool isNew = i == 0 || CompareBy(sorted[i - 1], sorted[i], sort) != 0;
                    if (isNew) (rank, dense) = (i + 1, dense + 1);
                    object? At(int index) => index >= 0 && index < sorted.Count && field is not null ? Value.Get(sorted[index], field) : null;
                    int from = before is { } b ? Math.Clamp(i + b, 0, sorted.Count) : 0, to = after is { } a ? Math.Clamp(i + a + 1, from, sorted.Count) : sorted.Count;
                    if (op == "sum" && before is null && after == 0) sum += Value.Measure(At(i)) is var v && double.IsFinite(v) ? v : 0;
                    sorted[i][name] = op switch
                    {
                        "row_number" => (double)(i + 1),
                        "rank" => rank,
                        "dense_rank" => dense,
                        "percent_rank" => sorted.Count > 1 ? (rank - 1) / (sorted.Count - 1) : 0.0,
                        "lag" => At(i - (int)param),
                        "lead" => At(i + (int)param),
                        "first_value" => At(from),
                        "last_value" => At(to - 1),
                        "sum" when before is null && after == 0 => sum,
                        _ => Summary(op, field, sorted.GetRange(from, to - from)),
                    };
                }
            }
        }
        return copies;
    }
}
