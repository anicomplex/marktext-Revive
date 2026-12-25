using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>Number and time formats in the language of d3-format and d3-time-format.</summary>
internal static partial class Formats
{
    [GeneratedRegex(@"^(?:(.)?([<>=^]))?([+\-( ])?([$#])?(0)?(\d{1,3})?(,)?(\.\d{1,3})?(~)?([a-zA-Z%])?$")]
    private static partial Regex Specifier();

    private static readonly string[] s_prefixes = ["y", "z", "a", "f", "p", "n", "µ", "m", "", "k", "M", "G", "T", "P", "E", "Z", "Y"];

    public static string Number(double value, string format)
    {
        if (double.IsNaN(value)) return "NaN";
        if (double.IsInfinity(value)) return value > 0 ? "∞" : "−∞";
        var m = Specifier().Match(format.Trim());
        if (!m.Success) throw new FormatException($"Invalid number format “{format}”");
        char type = m.Groups[10].Success ? m.Groups[10].Value[0] : '\0';
        int? precision = m.Groups[8].Success ? int.Parse(m.Groups[8].ValueSpan[1..], CultureInfo.InvariantCulture) : null;
        bool trims = m.Groups[9].Success, isNegative = value < 0;
        double a = Math.Abs(value);
        string suffix = "", body;
        int digits = Math.Clamp(precision ?? 6, type is 'g' or 'r' or 's' or 'p' ? 1 : 0, 20);
        switch (type)
        {
            case 'f': body = Fixed(a, digits); break;
            case 'e': body = a.ToString("0." + new string('0', digits) + "e+0", CultureInfo.InvariantCulture); break;
            case '%': body = Fixed(a * 100, digits); suffix = "%"; break;
            case 'p': body = Significant(a * 100, digits); suffix = "%"; break;
            case 'r': body = Significant(a, digits); break;
            case 'd': body = Math.Round(a, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture); break;
            case 'x' or 'X' or 'o' or 'b':
                long whole = (long)Math.Round(a);
                body = type switch { 'x' => whole.ToString("x", CultureInfo.InvariantCulture), 'X' => whole.ToString("X", CultureInfo.InvariantCulture), 'o' => Convert.ToString(whole, 8), _ => Convert.ToString(whole, 2) };
                break;
            case 's':
                int exponent = a == 0 ? 0 : Math.Clamp((int)Math.Floor(Math.Floor(Math.Log10(Round(a, digits))) / 3), -8, 8);
                body = Significant(a / Math.Pow(10, 3 * exponent), digits);
                suffix = s_prefixes[8 + exponent];
                break;
            case 'g':
                int power = a == 0 ? 0 : (int)Math.Floor(Math.Log10(Round(a, digits)));
                body = power < -6 || power >= digits ? a.ToString("0." + new string('0', digits - 1) + "e+0", CultureInfo.InvariantCulture) : Significant(a, digits);
                break;
            default:
                body = Significant(a, precision ?? 12);
                trims = true;
                break;
        }
        if (trims) body = Trim(body);
        if (m.Groups[7].Success || type == 'n') body = Group(body);
        if (isNegative && body.AsSpan().IndexOfAnyInRange('1', '9') < 0) isNegative = false;
        string sign = m.Groups[3].Value;
        string before = (isNegative ? sign == "(" ? "(" : "−" : sign is "+" or " " ? sign : "") + (m.Groups[4].Value == "$" ? "$" : "");
        if (isNegative && sign == "(") suffix += ")";
        if (!m.Groups[6].Success) return before + body + suffix;
        int width = int.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture), missing = Math.Clamp(width - before.Length - body.Length - suffix.Length, 0, 200);
        if (m.Groups[5].Success) return before + new string('0', missing) + body + suffix;
        char fill = m.Groups[1].Success && m.Groups[1].Length > 0 ? m.Groups[1].Value[0] : ' ';
        return m.Groups[2].Value switch
        {
            "<" => before + body + suffix + new string(fill, missing),
            "^" => new string(fill, missing / 2) + before + body + suffix + new string(fill, missing - missing / 2),
            "=" => before + new string(fill, missing) + body + suffix,
            _ => new string(fill, missing) + before + body + suffix,
        };
    }

    private static string Fixed(double a, int digits) => a < 1e15 ? ((decimal)a).ToString("F" + digits, CultureInfo.InvariantCulture) : a.ToString("F" + digits, CultureInfo.InvariantCulture);

    private static double Round(double a, int digits)
    {
        if (a == 0) return 0;
        double unit = Math.Pow(10, Math.Floor(Math.Log10(a)) - digits + 1);
        return Math.Round(a / unit, MidpointRounding.AwayFromZero) * unit;
    }

    private static string Significant(double a, int digits) =>
        a == 0 ? Fixed(0, digits - 1) : Fixed(Round(a, digits), Math.Clamp(digits - 1 - (int)Math.Floor(Math.Log10(Round(a, digits)) + 1e-9), 0, 20));

    private static string Trim(string text)
    {
        int end = text.IndexOf('e', StringComparison.Ordinal);
        string tail = end < 0 ? "" : text[end..], head = end < 0 ? text : text[..end];
        return (head.Contains('.', StringComparison.Ordinal) ? head.TrimEnd('0').TrimEnd('.') : head) + tail;
    }

    private static string Group(string text)
    {
        int end = text.AsSpan().IndexOfAnyExceptInRange('0', '9');
        if (end < 0) end = text.Length;
        var result = new StringBuilder(text);
        for (int at = end - 3; at > 0; at -= 3) result.Insert(at, ',');
        return result.ToString();
    }

    public static string Time(DateTime t, string format)
    {
        var text = new StringBuilder();
        for (int i = 0; i < format.Length; i++)
        {
            if (format[i] != '%' || i + 1 == format.Length)
            {
                text.Append(format[i]);
                continue;
            }
            char c = format[++i];
            char pad = '\0';
            if (c is '-' or '_' or '0' && i + 1 < format.Length) (pad, c) = (c, format[++i]);
            string part = c switch
            {
                'Y' => t.ToString("yyyy", CultureInfo.InvariantCulture),
                'y' => t.ToString("yy", CultureInfo.InvariantCulture),
                'm' => t.ToString("MM", CultureInfo.InvariantCulture),
                'b' or 'h' => t.ToString("MMM", CultureInfo.InvariantCulture),
                'B' => t.ToString("MMMM", CultureInfo.InvariantCulture),
                'd' => t.ToString("dd", CultureInfo.InvariantCulture),
                'e' => t.Day.ToString(CultureInfo.InvariantCulture).PadLeft(2),
                'a' => t.ToString("ddd", CultureInfo.InvariantCulture),
                'A' => t.ToString("dddd", CultureInfo.InvariantCulture),
                'H' => t.ToString("HH", CultureInfo.InvariantCulture),
                'I' => t.ToString("hh", CultureInfo.InvariantCulture),
                'M' => t.ToString("mm", CultureInfo.InvariantCulture),
                'S' => t.ToString("ss", CultureInfo.InvariantCulture),
                'L' => t.ToString("fff", CultureInfo.InvariantCulture),
                'p' => t.Hour < 12 ? "AM" : "PM",
                'j' => t.DayOfYear.ToString("000", CultureInfo.InvariantCulture),
                'q' => ((t.Month + 2) / 3).ToString(CultureInfo.InvariantCulture),
                'w' => ((int)t.DayOfWeek).ToString(CultureInfo.InvariantCulture),
                'u' => (t.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)t.DayOfWeek).ToString(CultureInfo.InvariantCulture),
                'U' => ((t.DayOfYear + 6 - (int)t.DayOfWeek) / 7).ToString("00", CultureInfo.InvariantCulture),
                'W' => ((t.DayOfYear + 6 - ((int)t.DayOfWeek + 6) % 7) / 7).ToString("00", CultureInfo.InvariantCulture),
                'x' => t.ToString("M/d/yyyy", CultureInfo.InvariantCulture),
                'X' => t.ToString("h:mm:ss tt", CultureInfo.InvariantCulture),
                'c' => t.ToString("M/d/yyyy, h:mm:ss tt", CultureInfo.InvariantCulture),
                's' => (new DateTimeOffset(t, TimeSpan.Zero).ToUnixTimeSeconds()).ToString(CultureInfo.InvariantCulture),
                '%' => "%",
                _ => "%" + c,
            };
            text.Append(pad == '-' ? part.Length > 1 ? part.TrimStart('0', ' ') is { Length: > 0 } rest ? rest : "0" : part : part);
        }
        return text.ToString();
    }

    /// <summary>The coarsest format that still shows the time, as axes do when no format is given.</summary>
    public static string Time(DateTime t) => Time(t,
        t.Millisecond != 0 ? ".%L" : t.Second != 0 ? ":%S" : t.Minute != 0 ? "%I:%M" : t.Hour != 0 ? "%I %p"
        : t.Day != 1 ? t.DayOfWeek != DayOfWeek.Sunday ? "%a %d" : "%b %d" : t.Month != 1 ? "%B" : "%Y");
}
