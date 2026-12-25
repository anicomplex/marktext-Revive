using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>One record of the data. Values are double, string, bool, DateTime, null, lists or records.</summary>
internal sealed class Row : Dictionary<string, object?>
{
    public Row() : base(StringComparer.Ordinal) { }
    public Row(Row other) : base(other, StringComparer.Ordinal) => Effort.Spend(other.Count + 1);
}

/// <summary>The rules of JavaScript for values, as far as charts depend on them.</summary>
internal static class Value
{
    public static object? Of(JsonNode? node) => node switch
    {
        null => null,
        JsonObject o => Fill(new Row(), o),
        JsonArray a => a.Select(Of).ToList(),
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.Number => Double(v),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => v.ToString(),
        },
        _ => null,
    };

    /// <summary>A number, whether it was read or made here.</summary>
    public static double Double(JsonValue value) => value.TryGetValue(out JsonElement read) ? read.GetDouble() : Convert.ToDouble(value.GetValue<object>(), CultureInfo.InvariantCulture);

    private static Row Fill(Row row, JsonObject source)
    {
        Effort.Spend(source.Count + 1);
        foreach (var (name, value) in source) row[name] = Of(value);
        return row;
    }

    public static double Number(object? value) => value switch
    {
        double d => d,
        bool b => b ? 1 : 0,
        null => 0,
        DateTime t => (t - DateTime.UnixEpoch).TotalMilliseconds,
        string s when string.IsNullOrWhiteSpace(s) => 0,
        string s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : double.NaN,
        _ => double.NaN,
    };

    /// <summary>Value for a scale, where nothing is not the same as zero.</summary>
    public static double Measure(object? value) => value is null or "" ? double.NaN : Number(value);

    public static bool IsTrue(object? value) => value switch
    {
        null => false,
        bool b => b,
        double d => d != 0 && !double.IsNaN(d),
        string s => s.Length > 0,
        _ => true,
    };

    public static string Text(object? value) => value switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        double d => Plain(d),
        DateTime t => t.ToString("ddd MMM dd yyyy HH:mm:ss", CultureInfo.InvariantCulture),
        List<object?> list => Join(",", list),
        string s => s,
        _ => "[object Object]",
    };

    /// <summary>How deep the list is that is being written. Every step of a chart can put one list into another.</summary>
    [ThreadStatic] private static int s_depth;

    public static string Join(string separator, List<object?> list)
    {
        const int MostDepth = 100;
        if (s_depth >= MostDepth) throw new NotSupportedException("A list is nested too deeply.");
        s_depth++;
        try
        {
            var text = new System.Text.StringBuilder();
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) text.Append(separator);
                text.Append(Text(list[i]));
                Effort.Spend(1 + separator.Length);
            }
            return Effort.Made(text.ToString());
        }
        finally { s_depth--; }
    }

    private static string Plain(double d) => double.IsNaN(d) ? "NaN" : double.IsInfinity(d) ? d > 0 ? "Infinity" : "-Infinity"
        : Math.Abs(d) is >= 1e21 or (< 1e-6 and > 0) ? d.ToString("0.################e+0", CultureInfo.InvariantCulture) : d.ToString("0.#################", CultureInfo.InvariantCulture);

    /// <summary>Follows a path such as "a.b[0]". A backslash makes the next character part of the name.</summary>
    public static object? Get(object? from, string path)
    {
        if (from is Row direct && direct.TryGetValue(path, out object? value)) return value;
        foreach (string part in Parts(path))
        {
            from = from switch
            {
                Row row => row.GetValueOrDefault(part),
                List<object?> list when int.TryParse(part, out int index) => index >= 0 && index < list.Count ? list[index] : null,
                List<object?> list when part == "length" => (double)list.Count,
                string s when part == "length" => (double)s.Length,
                _ => null,
            };
        }
        return from;
    }

    private static List<string> Parts(string path)
    {
        var parts = new List<string>();
        var part = new System.Text.StringBuilder();
        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];
            if (c == '\\' && i + 1 < path.Length) part.Append(path[++i]);
            else if (c is '.' or '[' or ']' or '\'' or '"')
            {
                if (part.Length > 0) parts.Add(part.ToString());
                part.Clear();
            }
            else part.Append(c);
        }
        if (part.Length > 0) parts.Add(part.ToString());
        return parts;
    }

    public static int Compare(object? a, object? b)
    {
        if (a is null || b is null) return (a is null ? 0 : 1) - (b is null ? 0 : 1);
        if (a is string x && b is string y) return string.CompareOrdinal(x, y);
        double m = Number(a), n = Number(b);
        return double.IsNaN(m) || double.IsNaN(n) ? string.CompareOrdinal(Text(a), Text(b)) : m.CompareTo(n);
    }

    /// <summary>Equal values have equal keys, also numbers in text and numbers.</summary>
    public static string Key(object? value) => value is DateTime t ? t.Ticks.ToString(CultureInfo.InvariantCulture) : Text(value);

    public static DateTime? Date(object? value) => value switch
    {
        DateTime t => t,
        double d when Math.Abs(d) < 6e13 => DateTime.UnixEpoch.AddMilliseconds(d),
        string s when DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) => t,
        string s when s.Length == 4 && int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int year) && year > 0 => new DateTime(year, 1, 1),
        string s when s.Length == 7 && DateTime.TryParseExact(s, ["yyyy-MM", "yyyy/MM"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) => t,
        _ => null,
    };
}

/// <summary>Parts of the calendar that values are grouped by, such as "yearmonth".</summary>
internal static class TimeUnit
{
    private static readonly string[] s_parts = ["year", "quarter", "month", "week", "dayofyear", "date", "day", "hours", "minutes", "seconds", "milliseconds"];

    public static HashSet<string> PartsOf(string unit)
    {
        string rest = unit.ToLowerInvariant();
        if (rest.StartsWith("utc", StringComparison.Ordinal)) rest = rest[3..];
        if (rest.StartsWith("binned", StringComparison.Ordinal)) rest = rest[6..];
        var parts = new HashSet<string>();
        while (rest.Length > 0)
        {
            string part = s_parts.Where(p => rest.StartsWith(p, StringComparison.Ordinal)).MaxBy(static p => p.Length) ?? throw new NotSupportedException($"Unknown time unit “{unit}”");
            parts.Add(part);
            rest = rest[part.Length..];
        }
        return parts.Count > 0 ? parts : throw new FormatException("A time unit is empty.");
    }

    /// <summary>Start of the group of a time. Parts that the unit leaves out have the values that Vega gives them.</summary>
    public static DateTime Floor(DateTime time, HashSet<string> parts, double step = 1)
    {
        int By(int value, int first = 0) => step > 1 ? first + (int)(Math.Floor((value - first) / step) * step) : value;
        int year = parts.Contains("year") ? time.Year : 2012, month = 1, day = 1;
        string last = s_parts.Last(parts.Contains);
        if (parts.Contains("quarter")) month = (time.Month - 1) / 3 * 3 + 1;
        if (parts.Contains("month")) month = last == "month" ? By(time.Month, 1) : time.Month;
        if (last == "year") year = By(time.Year);
        if (parts.Contains("date")) day = Math.Min(last == "date" ? By(time.Day, 1) : time.Day, DateTime.DaysInMonth(year, month));
        var start = new DateTime(year, month, day);
        if (parts.Contains("dayofyear")) start = new DateTime(year, 1, 1).AddDays(time.DayOfYear - 1);
        if (parts.Contains("week"))
        {
            var sunday = time.Date.AddDays(-(int)time.DayOfWeek);
            start = parts.Contains("year") ? sunday : new DateTime(2012, 1, 1).AddDays(Math.Floor((sunday - new DateTime(time.Year, 1, 1)).TotalDays / 7 + 1) * 7);
        }
        // 2012 began with a Sunday.
        if (parts.Contains("day")) start = parts.Contains("week") ? start.AddDays((int)time.DayOfWeek) : new DateTime(2012, 1, 1 + (int)time.DayOfWeek);
        if (parts.Contains("hours")) start = start.AddHours(last == "hours" ? By(time.Hour) : time.Hour);
        if (parts.Contains("minutes")) start = start.AddMinutes(last == "minutes" ? By(time.Minute) : time.Minute);
        if (parts.Contains("seconds")) start = start.AddSeconds(last == "seconds" ? By(time.Second) : time.Second);
        if (parts.Contains("milliseconds")) start = start.AddMilliseconds(time.Millisecond);
        return start;
    }

    public static DateTime Next(DateTime start, HashSet<string> parts, double step = 1) => s_parts.Last(parts.Contains) switch
    {
        "year" => start.AddYears((int)step),
        "quarter" => start.AddMonths(3 * (int)step),
        "month" => start.AddMonths((int)step),
        "week" => start.AddDays(7 * step),
        "date" or "day" or "dayofyear" => start.AddDays(step),
        "hours" => start.AddHours(step),
        "minutes" => start.AddMinutes(step),
        "seconds" => start.AddSeconds(step),
        _ => start.AddMilliseconds(step),
    };

    /// <summary>How axes and legends write times of a unit.</summary>
    public static string FormatOf(HashSet<string> parts)
    {
        bool hasYear = parts.Contains("year"), hasMonth = parts.Contains("month"), hasDate = parts.Contains("date");
        var format = new List<string>();
        if (parts.Contains("day")) format.Add("%a");
        if (parts.Contains("quarter")) format.Add(hasYear ? "%Y Q%q" : "Q%q");
        else if (hasMonth || hasDate) format.Add((hasMonth ? "%b " : "") + (hasDate ? hasYear ? "%d, " : "%d " : "") + (hasYear ? "%Y" : ""));
        else if (parts.Contains("week")) format.Add(hasYear ? "%Y W%U" : "W%U");
        else if (parts.Contains("dayofyear")) format.Add(hasYear ? "%Y %j" : "%j");
        else if (hasYear) format.Add("%Y");
        if (parts.Contains("hours")) format.Add(parts.Contains("seconds") ? "%H:%M:%S" : parts.Contains("minutes") ? "%H:%M" : "%H:00");
        else if (parts.Contains("minutes")) format.Add(parts.Contains("seconds") ? "%M:%S" : "00:%M");
        else if (parts.Contains("seconds")) format.Add(":%S");
        return string.Join(' ', format.Select(static f => f.Trim()));
    }
}
