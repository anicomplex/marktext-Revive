using System.Collections.Frozen;
using System.Drawing;
using System.Globalization;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>Places values along an axis, or gives them sizes and opacities.</summary>
internal abstract class Scale
{
    public abstract bool IsDiscrete { get; }

    /// <summary>Room of one value of a band scale. Zero for all others.</summary>
    public double Band { get; protected set; }

    /// <summary>Middle of the place of a value, or NaN when it has none.</summary>
    public abstract double Map(object? value);
}

internal sealed class DiscreteScale : Scale
{
    private readonly Dictionary<string, int> _index = [];
    private readonly double _start, _step;

    public DiscreteScale(IReadOnlyList<object?> domain, double from, double to, double inner, double outer, bool isPoint)
    {
        Domain = domain;
        for (int i = 0; i < domain.Count; i++) _index.TryAdd(Value.Key(domain[i]), i);
        double length = to - from, places = Math.Max(1, isPoint ? domain.Count - 1 + 2 * outer : domain.Count - inner + 2 * outer);
        _step = length / places;
        Band = isPoint ? 0 : Math.Abs(_step) * (1 - inner);
        _start = from + (isPoint ? _step * outer : _step * outer + _step * (1 - inner) / 2);
    }

    public IReadOnlyList<object?> Domain { get; }
    public double Step => Math.Abs(_step);
    public override bool IsDiscrete => true;
    public override double Map(object? value) => _index.TryGetValue(Value.Key(value), out int index) ? _start + index * _step : double.NaN;
}

internal enum ScaleKind : byte { Linear, Log, Power, Symlog, Time }

internal sealed class ContinuousScale : Scale
{
    private readonly double _exponent;
    private readonly double[] _range;

    public ContinuousScale(ScaleKind kind, IReadOnlyList<double> domain, IReadOnlyList<double> range, double exponent = 1, bool isClamped = false)
    {
        (Kind, _exponent, IsClamped) = (kind, exponent, isClamped);
        Domain = [.. domain];
        _range = [.. range];
        if (kind == ScaleKind.Log && (Domain[0] <= 0 || Domain[^1] <= 0)) throw new NotSupportedException("A logarithmic scale needs numbers above zero.");
    }

    public ScaleKind Kind { get; }
    public double[] Domain { get; }
    public bool IsClamped { get; }
    public override bool IsDiscrete => false;

    private double Bend(double value) => Kind switch
    {
        ScaleKind.Log => Math.Log10(value),
        ScaleKind.Power => Math.CopySign(Math.Pow(Math.Abs(value), _exponent), value),
        ScaleKind.Symlog => Math.CopySign(Math.Log(1 + Math.Abs(value)), value),
        _ => value,
    };

    public override double Map(object? value) => Kind == ScaleKind.Time ? Value.Date(value) is { } t ? Map(Value.Number(t)) : double.NaN : Map(Value.Measure(value));

    public double Map(double value)
    {
        if (!double.IsFinite(value) || Kind == ScaleKind.Log && value <= 0) return double.NaN;
        int piece = 0, last = Math.Min(Domain.Length, _range.Length) - 2;
        bool isUp = Domain[^1] >= Domain[0];
        while (piece < last && (isUp ? value > Domain[piece + 1] : value < Domain[piece + 1])) piece++;
        double a = Bend(Domain[piece]), b = Bend(Domain[piece + 1]), t = a == b ? 0.5 : (Bend(value) - a) / (b - a);
        if (IsClamped) t = Math.Clamp(t, 0, 1);
        return _range[piece] + t * (_range[piece + 1] - _range[piece]);
    }

    // ---- Ticks, as d3-array and d3-time find them --------------------------------------------------------------

    /// <summary>Distance of round numbers: a positive number, or the negative of how many there are in one.</summary>
    private static double Increment(double start, double stop, double count)
    {
        double step = (stop - start) / Math.Max(0.1, count), power = Math.Floor(Math.Log10(step)), error = step / Math.Pow(10, power);
        double factor = error >= Math.Sqrt(50) ? 10 : error >= Math.Sqrt(10) ? 5 : error >= Math.Sqrt(2) ? 2 : 1;
        return power < 0 ? -Math.Pow(10, -power) / factor : Math.Pow(10, power) * factor;
    }

    public static List<double> Round(double start, double stop, double count)
    {
        if (start == stop || !double.IsFinite(stop - start)) return [start];
        if (start > stop)
        {
            var down = Round(stop, start, count);
            down.Reverse();
            return down;
        }
        double step = Increment(start, stop, count);
        double Of(double i) => step < 0 ? i / -step : i * step;
        double first = Math.Round(step < 0 ? start * -step : start / step), last = Math.Round(step < 0 ? stop * -step : stop / step);
        if (Of(first) < start) first++;
        if (Of(last) > stop) last--;
        var ticks = new List<double>();
        for (double i = first; i <= last && ticks.Count < 1000; i++) ticks.Add(Of(i));
        return ticks;
    }

    public static (double, double) Nice(double start, double stop, double count = 10)
    {
        if (start == stop || !double.IsFinite(stop - start)) return (start, stop);
        double before = 0;
        for (int i = 0; i < 10; i++)
        {
            double step = Increment(Math.Min(start, stop), Math.Max(start, stop), count);
            if (step == before) break;
            before = step;
            (double low, double high) = (Math.Min(start, stop), Math.Max(start, stop));
            (low, high) = step > 0 ? (Math.Floor(low / step) * step, Math.Ceiling(high / step) * step) : (Math.Floor(low * -step) / -step, Math.Ceiling(high * -step) / -step);
            (start, stop) = start < stop ? (low, high) : (high, low);
        }
        return (start, stop);
    }

    public static (double, double) NiceLog(double start, double stop) => (Math.Pow(10, Math.Floor(Math.Log10(start))), Math.Pow(10, Math.Ceiling(Math.Log10(stop))));

    private static readonly (double Length, int Every, char Unit)[] s_intervals =
    [
        (1e3, 1, 's'), (5e3, 5, 's'), (15e3, 15, 's'), (30e3, 30, 's'), (6e4, 1, 'm'), (3e5, 5, 'm'), (9e5, 15, 'm'), (18e5, 30, 'm'),
        (36e5, 1, 'h'), (108e5, 3, 'h'), (216e5, 6, 'h'), (432e5, 12, 'h'), (864e5, 1, 'd'), (1728e5, 2, 'd'), (6048e5, 1, 'w'),
        (2592e6, 1, 'M'), (7776e6, 3, 'M'), (31536e6, 1, 'Y'),
    ];

    private static (int Every, char Unit) IntervalOf(double start, double stop, double count)
    {
        double target = Math.Abs(stop - start) / Math.Max(1, count);
        int i = Array.FindIndex(s_intervals, t => t.Length > target);
        if (i < 0) return (Math.Max(1, (int)Math.Abs(Increment(start / 31536e6, stop / 31536e6, count))), 'Y');
        if (i == 0) return (1, 's');
        if (target / s_intervals[i - 1].Length < s_intervals[i].Length / target) i--;
        return (s_intervals[i].Every, s_intervals[i].Unit);
    }

    private static DateTime Floor(DateTime t, int every, char unit) => unit switch
    {
        's' => new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, t.Second / every * every),
        'm' => new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute / every * every, 0),
        'h' => new DateTime(t.Year, t.Month, t.Day, t.Hour / every * every, 0, 0),
        'd' => new DateTime(t.Year, t.Month, (t.Day - 1) / every * every + 1),
        'w' => t.Date.AddDays(-(int)t.DayOfWeek),
        'M' => new DateTime(t.Year, (t.Month - 1) / every * every + 1, 1),
        _ => new DateTime(Math.Max(1, t.Year / every * every), 1, 1),
    };

    private static DateTime Next(DateTime t, int every, char unit) => unit switch
    {
        's' => t.AddSeconds(every),
        'm' => t.AddMinutes(every),
        'h' => t.AddHours(every),
        // Every second day starts again with each month.
        'd' => t.AddDays(every) is var next && next.Month != t.Month ? new DateTime(next.Year, next.Month, 1) : next,
        'w' => t.AddDays(7),
        'M' => t.AddMonths(every),
        _ => t.AddYears(every),
    };

    public static (double, double) NiceTime(double start, double stop, double count)
    {
        if (Value.Date(start) is not { } from || Value.Date(stop) is not { } to || start >= stop) return (start, stop);
        var (every, unit) = IntervalOf(start, stop, count);
        var last = Floor(to, every, unit);
        return (Value.Number(Floor(from, every, unit)), Value.Number(last < to ? Next(last, every, unit) : last));
    }

    public List<object?> Ticks(double count)
    {
        double low = Domain[0], high = Domain[^1];
        if (Kind == ScaleKind.Log)
        {
            var ticks = new List<object?>();
            for (double power = Math.Floor(Math.Log10(Math.Min(low, high))); power <= Math.Ceiling(Math.Log10(Math.Max(low, high))) && ticks.Count < 500; power++)
                for (int digit = 1; digit < 10; digit++)
                    if (digit * Math.Pow(10, power) is var tick && tick >= Math.Min(low, high) * (1 - 1e-9) && tick <= Math.Max(low, high) * (1 + 1e-9)) ticks.Add(tick);
            return ticks;
        }
        if (Kind != ScaleKind.Time) return Round(low, high, count).ConvertAll(static t => (object?)t);
        var times = new List<object?>();
        if (Value.Date(Math.Min(low, high)) is not { } from || Value.Date(Math.Max(low, high)) is not { } to) return times;
        var (every, unit) = IntervalOf(low, high, count);
        for (var t = Floor(from, every, unit); t <= to && times.Count < 1000; t = Next(t, every, unit)) if (t >= from) times.Add(t);
        return times;
    }

    /// <summary>Writes ticks with as many digits as their distance needs.</summary>
    public string Format(object? tick, string? format, double count)
    {
        if (Kind == ScaleKind.Time) return Value.Date(tick) is { } t ? format is null ? Formats.Time(t) : Formats.Time(t, format) : "";
        double value = Value.Number(tick);
        if (!string.IsNullOrEmpty(format) || Kind == ScaleKind.Log) return Formats.Number(value, format is null or "" ? "," : format);
        double step = Increment(Math.Min(Domain[0], Domain[^1]), Math.Max(Domain[0], Domain[^1]), count);
        if (step < 0) step = 1 / -step;
        int digits = double.IsFinite(step) && step > 0 ? Math.Clamp((int)-Math.Floor(Math.Log10(step) + 1e-9), 0, 15) : 0;
        return Formats.Number(value, $",.{digits}f");
    }
}

/// <summary>Colors for categories, or along a ramp.</summary>
internal sealed class ColorScale(IReadOnlyList<object?>? categories, ContinuousScale? ramp, double[]? limits, IReadOnlyList<string> colors)
{
    private static readonly Lazy<FrozenDictionary<string, (bool IsRamp, string[] Colors)>> s_schemes = new(static () =>
    {
        var schemes = new Dictionary<string, (bool, string[])>();
        using var reader = new StreamReader(InlineText.Resource("vega-schemes.txt"));
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split(' ');
            if (parts[0] is "c" or "d") schemes[parts[1]] = (parts[0] == "c", [.. parts.Skip(2).Select(static c => "#" + c)]);
        }
        return schemes.ToFrozenDictionary();
    });

    private readonly Dictionary<string, int> _index = categories is null ? [] : categories.Select(static (c, i) => (Key: Value.Key(c), i)).DistinctBy(static p => p.Key).ToDictionary(static p => p.Key, static p => p.i);

    public IReadOnlyList<object?>? Categories => categories;
    public ContinuousScale? Ramp => ramp;
    public double[]? Limits => limits;
    public IReadOnlyList<string> Colors => colors;

    public static (bool IsRamp, string[] Colors) Scheme(string name) =>
        s_schemes.Value.TryGetValue(name.ToLowerInvariant(), out var scheme) ? scheme : throw new NotSupportedException($"The color scheme “{name}” is unknown.");

    public string? Of(object? value)
    {
        if (categories is not null) return _index.TryGetValue(Value.Key(value), out int index) ? colors[index % colors.Count] : null;
        double number = ramp?.Kind == ScaleKind.Time ? Value.Date(value) is { } t ? Value.Number(t) : double.NaN : Value.Measure(value);
        if (!double.IsFinite(number)) return null;
        if (limits is not null) return colors[Math.Min(limits.Count(l => number >= l), colors.Count - 1)];
        return At(ramp!.Map(number));
    }

    /// <summary>Color at a part of the ramp between 0 and 1.</summary>
    public string? At(double part) => double.IsNaN(part) ? null : Mix(colors, Math.Clamp(part, 0, 1));

    public static string Mix(IReadOnlyList<string> colors, double part)
    {
        double at = part * (colors.Count - 1);
        int first = Math.Min((int)at, Math.Max(0, colors.Count - 2));
        if (colors.Count == 1 || Parse(colors[first]) is not { } a || Parse(colors[first + 1]) is not { } b) return colors[first];
        double t = at - first;
        int Between(byte x, byte y) => (int)Math.Round(x * (1 - t) + y * t);
        return string.Create(CultureInfo.InvariantCulture, $"#{Between(a.R, b.R):x2}{Between(a.G, b.G):x2}{Between(a.B, b.B):x2}");
    }

    private static Color? Parse(string text)
    {
        if (text.StartsWith('#'))
        {
            string digits = text.Length == 4 ? string.Concat(text.Skip(1).SelectMany(static c => new[] { c, c })) : text[1..];
            return digits.Length >= 6 && int.TryParse(digits.AsSpan(0, 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb) ? Color.FromArgb(255, Color.FromArgb(rgb)) : null;
        }
        if (text.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
        {
            var parts = text[(text.IndexOf('(') + 1)..].TrimEnd(')').Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 3 && parts.Take(3).All(static p => byte.TryParse(p, out _)) ? Color.FromArgb(byte.Parse(parts[0], CultureInfo.InvariantCulture), byte.Parse(parts[1], CultureInfo.InvariantCulture), byte.Parse(parts[2], CultureInfo.InvariantCulture)) : null;
        }
        return Color.FromName(text) is { IsKnownColor: true } named ? named : null;
    }

    /// <summary>As many colors as there are steps. A list holds the colors themselves and is only stretched if it is too short, a scheme is a ramp of which the palest and darkest ends stay unused.</summary>
    public static IReadOnlyList<string> Steps(IReadOnlyList<string> colors, int count, bool isList) =>
        !isList ? [.. Enumerable.Range(1, count).Select(i => Mix(colors, (double)i / (count + 1)))]
        : count <= colors.Count ? colors
        : [.. Enumerable.Range(0, count).Select(i => Mix(colors, (double)i / (count - 1)))];
}
