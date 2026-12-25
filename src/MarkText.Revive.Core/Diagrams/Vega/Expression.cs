using System.Globalization;

namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>
/// The expression language of Vega. It has no statements, no loops and no access to anything but the record, so an
/// expression of a document can do nothing else than compute a value.
/// </summary>
internal sealed class Expression
{
    private const int MostDepth = 100, MostOperations = 1000;

    private delegate object? Node(Row row);

    private readonly string _text;
    private int _at, _depth, _operations;
    private Node _root;

    private Expression(string text)
    {
        _text = text;
        _root = Ternary();
        Skip();
        if (_at < _text.Length) throw Unexpected();
    }

    public static Func<Row, object?> Parse(string text)
    {
        var expression = new Expression(text);
        return row =>
        {
            Effort.Spend(expression._operations + 1);
            return expression._root(row);
        };
    }

    private FormatException Unexpected() => new(_at < _text.Length ? $"Unexpected “{_text[_at]}” in the expression “{_text}”" : $"The expression “{_text}” ends too early");

    private void Skip()
    {
        while (_at < _text.Length && char.IsWhiteSpace(_text[_at])) _at++;
    }

    /// <summary>Every operation calls the ones before it, so a chain of them must have an end.</summary>
    private void Count()
    {
        if (++_operations > MostOperations) throw new FormatException("The expression is too long.");
    }

    private bool Take(string token)
    {
        Skip();
        if (string.CompareOrdinal(_text, _at, token, 0, token.Length) != 0) return false;
        _at += token.Length;
        return true;
    }

    private void Expect(string token)
    {
        if (!Take(token)) throw Unexpected();
    }

    private Node Ternary()
    {
        if (++_depth > MostDepth) throw new FormatException("The expression is nested too deeply.");
        var condition = Binary(0);
        if (Take("?"))
        {
            var yes = Ternary();
            Expect(":");
            var no = Ternary();
            var test = condition;
            condition = row => Value.IsTrue(test(row)) ? yes(row) : no(row);
        }
        _depth--;
        return condition;
    }

    private static readonly string[][] s_operators =
    [
        ["||"], ["&&"], ["|"], ["^"], ["&"], ["===", "!==", "==", "!="], ["<=", ">=", "<", ">"], ["<<", ">>>", ">>"], ["+", "-"], ["*", "/", "%"],
    ];

    private Node Binary(int level)
    {
        if (level == s_operators.Length) return Unary();
        var left = Binary(level + 1);
        while (Operator(level) is { } name)
        {
            Count();
            var (a, b) = (left, Binary(level + 1));
            left = name switch
            {
                "||" => row => a(row) is var x && Value.IsTrue(x) ? x : b(row),
                "&&" => row => a(row) is var x && !Value.IsTrue(x) ? x : b(row),
                "==" or "===" => row => Same(a(row), b(row), name.Length == 3),
                "!=" or "!==" => row => !Same(a(row), b(row), name.Length == 3),
                "<" => row => Less(a(row), b(row), static c => c < 0),
                ">" => row => Less(a(row), b(row), static c => c > 0),
                "<=" => row => Less(a(row), b(row), static c => c <= 0),
                ">=" => row => Less(a(row), b(row), static c => c >= 0),
                "+" => row => Add(a(row), b(row)),
                "-" => row => Value.Number(a(row)) - Value.Number(b(row)),
                "*" => row => Value.Number(a(row)) * Value.Number(b(row)),
                "/" => row => Value.Number(a(row)) / Value.Number(b(row)),
                "%" => row => Value.Number(a(row)) % Value.Number(b(row)),
                "|" => row => (double)(Whole(a(row)) | Whole(b(row))),
                "&" => row => (double)(Whole(a(row)) & Whole(b(row))),
                "^" => row => (double)(Whole(a(row)) ^ Whole(b(row))),
                "<<" => row => (double)(Whole(a(row)) << Whole(b(row))),
                ">>" => row => (double)(Whole(a(row)) >> Whole(b(row))),
                _ => row => (double)((uint)Whole(a(row)) >>> Whole(b(row))),
            };
        }
        return left;
    }

    private string? Operator(int level)
    {
        Skip();
        foreach (string name in s_operators[level])
        {
            if (string.CompareOrdinal(_text, _at, name, 0, name.Length) != 0) continue;
            char next = _at + name.Length < _text.Length ? _text[_at + name.Length] : '\0';
            if (name is "|" or "&" && next == name[0] || name is "<" or ">" && next == name[0]) continue;
            _at += name.Length;
            return name;
        }
        return null;
    }

    private static int Whole(object? value) => Value.Number(value) is var d && double.IsFinite(d) ? unchecked((int)(long)d) : 0;

    private static object Add(object? a, object? b) => a is string or List<object?> or Row || b is string or List<object?> or Row ? Effort.Made(Value.Text(a) + Value.Text(b)) : Value.Number(a) + Value.Number(b);

    private static bool Same(object? a, object? b, bool isStrict)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a.GetType() == b.GetType()) return a is double x && b is double y ? x == y : a is string or bool or DateTime ? a.Equals(b) : ReferenceEquals(a, b);
        return !isStrict && Value.Number(a) == Value.Number(b);
    }

    private static bool Less(object? a, object? b, Func<int, bool> test)
    {
        if (a is string x && b is string y) return test(string.CompareOrdinal(x, y));
        double m = Value.Number(a), n = Value.Number(b);
        return !double.IsNaN(m) && !double.IsNaN(n) && test(m.CompareTo(n));
    }

    private Node Unary()
    {
        if (++_depth > MostDepth) throw new FormatException("The expression is nested too deeply.");
        Node result;
        if (Take("!"))
        {
            var inner = Unary();
            result = row => !Value.IsTrue(inner(row));
        }
        else if (Take("-"))
        {
            var inner = Unary();
            result = row => -Value.Number(inner(row));
        }
        else if (Take("+"))
        {
            var inner = Unary();
            result = row => Value.Number(inner(row));
        }
        else result = Postfix();
        _depth--;
        return result;
    }

    private Node Postfix()
    {
        var node = Primary();
        while (true)
        {
            Count();
            var target = node;
            if (Take("["))
            {
                var index = Ternary();
                Expect("]");
                node = row => Member(target(row), Value.Text(index(row)));
            }
            else if (_at < _text.Length && Take("."))
            {
                Skip();
                string name = Name();
                if (name.Length == 0) throw Unexpected();
                node = row => Member(target(row), name);
            }
            else return node;
        }
    }

    private static object? Member(object? from, string name) => from switch
    {
        Row row => row.GetValueOrDefault(name),
        List<object?> list when name == "length" => (double)list.Count,
        string s when name == "length" => (double)s.Length,
        List<object?> list when int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int i) && i < list.Count => list[i],
        string s when int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int i) && i < s.Length => s[i].ToString(),
        _ => null,
    };

    private string Name()
    {
        int start = _at;
        while (_at < _text.Length && (char.IsLetterOrDigit(_text[_at]) || _text[_at] is '_' or '$')) _at++;
        return _text[start.._at];
    }

    private Node Primary()
    {
        Skip();
        if (_at >= _text.Length) throw Unexpected();
        char c = _text[_at];
        if (Take("("))
        {
            var inner = Ternary();
            Expect(")");
            return inner;
        }
        if (Take("["))
        {
            var items = List("]");
            return row => items.Select(i => i(row)).ToList();
        }
        if (Take("{"))
        {
            var members = new List<(string Name, Node Value)>();
            while (!Take("}"))
            {
                if (members.Count > 0) Expect(",");
                Skip();
                string key = _at < _text.Length && _text[_at] is '"' or '\'' ? Quoted() : Name();
                Expect(":");
                members.Add((key, Ternary()));
            }
            return row =>
            {
                var result = new Row();
                foreach (var (key, value) in members) result[key] = value(row);
                return result;
            };
        }
        if (c is '"' or '\'')
        {
            string text = Quoted();
            return _ => text;
        }
        if (char.IsAsciiDigit(c) || c == '.')
        {
            int start = _at;
            while (_at < _text.Length && (char.IsAsciiLetterOrDigit(_text[_at]) || _text[_at] == '.' || _text[_at] is '+' or '-' && _text[_at - 1] is 'e' or 'E')) _at++;
            if (!double.TryParse(_text.AsSpan(start, _at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)) throw new FormatException($"Invalid number “{_text[start.._at]}”");
            return _ => number;
        }
        string name = Name();
        if (name.Length == 0) throw Unexpected();
        if (Take("(")) return Call(name, List(")"));
        object? constant = name switch
        {
            "datum" => null,
            "true" => true,
            "false" => false,
            "null" or "undefined" => null,
            "NaN" => double.NaN,
            "PI" => Math.PI,
            "E" => Math.E,
            "LN2" => Math.Log(2),
            "LN10" => Math.Log(10),
            "SQRT2" => Math.Sqrt(2),
            "SQRT1_2" => Math.Sqrt(0.5),
            "MAX_VALUE" => double.MaxValue,
            "MIN_VALUE" => double.Epsilon,
            _ => throw new NotSupportedException($"Unknown name “{name}” in an expression"),
        };
        return name == "datum" ? static row => row : _ => constant;
    }

    private List<Node> List(string end)
    {
        var items = new List<Node>();
        while (!Take(end))
        {
            if (items.Count > 0) Expect(",");
            items.Add(Ternary());
        }
        return items;
    }

    private string Quoted()
    {
        char quote = _text[_at++];
        var text = new System.Text.StringBuilder();
        while (_at < _text.Length && _text[_at] != quote)
        {
            char c = _text[_at++];
            if (c == '\\' && _at < _text.Length)
            {
                c = _text[_at++];
                c = c switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => c };
            }
            text.Append(c);
        }
        if (_at++ >= _text.Length) throw Unexpected();
        return text.ToString();
    }

    private static Node Call(string name, List<Node> arguments)
    {
        object? A(Row row, int index)
        {
            object? value = index < arguments.Count ? arguments[index](row) : null;
            Effort.Spend(value switch { List<object?> list => list.Count, string text => text.Length / 8, _ => 0 });
            return value;
        }
        double N(Row row, int index) => index < arguments.Count ? Value.Number(arguments[index](row)) : double.NaN;
        string S(Row row, int index) => Value.Text(A(row, index));
        DateTime? D(Row row, int index) => Value.Date(A(row, index));
        Node Math1(Func<double, double> f) => row => f(N(row, 0));
        Node Part(Func<DateTime, double> f) => row => D(row, 0) is { } t ? f(t) : double.NaN;
        switch (name)
        {
            case "abs": return Math1(Math.Abs);
            case "acos": return Math1(Math.Acos);
            case "asin": return Math1(Math.Asin);
            case "atan": return Math1(Math.Atan);
            case "atan2": return row => Math.Atan2(N(row, 0), N(row, 1));
            case "ceil": return Math1(Math.Ceiling);
            case "cos": return Math1(Math.Cos);
            case "exp": return Math1(Math.Exp);
            case "floor": return Math1(Math.Floor);
            case "log": return Math1(Math.Log);
            case "pow": return row => Math.Pow(N(row, 0), N(row, 1));
            case "round": return Math1(static d => Math.Floor(d + 0.5));
            case "sin": return Math1(Math.Sin);
            case "sqrt": return Math1(Math.Sqrt);
            case "tan": return Math1(Math.Tan);
            case "hypot": return row => Math.Sqrt(arguments.Sum(a => Math.Pow(Value.Number(a(row)), 2)));
            case "min": return row => arguments.Min(a => Value.Number(a(row)));
            case "max": return row => arguments.Max(a => Value.Number(a(row)));
            case "clamp": return row => Math.Min(Math.Max(N(row, 0), N(row, 1)), N(row, 2));
            case "if": return row => Value.IsTrue(A(row, 0)) ? A(row, 1) : A(row, 2);
            case "isNaN": return row => double.IsNaN(N(row, 0));
            case "isFinite": return row => double.IsFinite(N(row, 0));
            case "isValid": return row => A(row, 0) is { } v && v is not double.NaN;
            case "isDefined": return row => A(row, 0) is not null;
            case "isNumber": return row => A(row, 0) is double;
            case "isString": return row => A(row, 0) is string;
            case "isBoolean": return row => A(row, 0) is bool;
            case "isArray": return row => A(row, 0) is List<object?>;
            case "isObject": return row => A(row, 0) is Row or List<object?>;
            case "isDate": return row => A(row, 0) is DateTime;
            case "toNumber" or "parseFloat": return row => A(row, 0) is null ? null : N(row, 0);
            case "parseInt": return row => Math.Truncate(N(row, 0));
            case "toString": return row => A(row, 0) is null ? null : S(row, 0);
            case "toBoolean": return row => Value.IsTrue(A(row, 0));
            case "toDate": return row => D(row, 0);
            case "length": return row => A(row, 0) switch { string s => (double)s.Length, List<object?> l => l.Count, _ => 0.0 };
            case "lower": return row => S(row, 0).ToLowerInvariant();
            case "upper": return row => S(row, 0).ToUpperInvariant();
            case "trim": return row => S(row, 0).Trim();
            case "substring" or "slice":
                return row =>
                {
                    var list = A(row, 0) as List<object?>;
                    string text = list is null ? S(row, 0) : "";
                    int length = list?.Count ?? text.Length;
                    int from = At(N(row, 1), 0), to = arguments.Count > 2 ? At(N(row, 2), length) : length;
                    if (name == "substring" && from > to) (from, to) = (to, from);
                    to = Math.Max(from, to);
                    return list is null ? text[from..to] : list.GetRange(from, to - from);

                    int At(double position, int other) => double.IsNaN(position) ? other : (int)Math.Clamp(position < 0 && name == "slice" ? length + position : position, 0, length);
                };
            case "indexof": return row => A(row, 0) is List<object?> list ? list.FindIndex(i => Same(i, A(row, 1), false)) : (double)S(row, 0).IndexOf(S(row, 1), StringComparison.Ordinal);
            case "lastindexof": return row => A(row, 0) is List<object?> list ? list.FindLastIndex(i => Same(i, A(row, 1), false)) : (double)S(row, 0).LastIndexOf(S(row, 1), StringComparison.Ordinal);
            case "replace":
                return row =>
                {
                    string text = S(row, 0), what = S(row, 1);
                    int at = text.IndexOf(what, StringComparison.Ordinal);
                    return at < 0 ? text : Effort.Made(text[..at] + S(row, 2) + text[(at + what.Length)..]);
                };
            case "split": return row => Effort.Made(S(row, 0)).Split(S(row, 1)).Select(static s => (object?)s).ToList();
            case "join": return row => A(row, 0) is List<object?> list ? Value.Join(arguments.Count > 1 ? S(row, 1) : ",", list) : null;
            case "inrange": return row => A(row, 1) is List<object?> { Count: 2 } r && N(row, 0) is var v && v >= Math.Min(Value.Number(r[0]), Value.Number(r[1])) && v <= Math.Max(Value.Number(r[0]), Value.Number(r[1]));
            case "span": return row => A(row, 0) is List<object?> { Count: > 0 } r ? Value.Number(r[^1]) - Value.Number(r[0]) : 0.0;
            case "extent": return row => A(row, 0) is List<object?> { Count: > 0 } r ? new List<object?> { r.Min(Value.Number), r.Max(Value.Number) } : null;
            case "sequence":
                return row =>
                {
                    double start = arguments.Count > 1 ? N(row, 0) : 0, stop = N(row, arguments.Count > 1 ? 1 : 0), step = arguments.Count > 2 ? N(row, 2) : 1;
                    int count = (int)Math.Clamp(Math.Ceiling((stop - start) / step), 0, 100_000);
                    Effort.Spend(4 * count);
                    return Enumerable.Range(0, count).Select(i => (object?)(start + i * step)).ToList();
                };
            case "pad":
                return row =>
                {
                    string text = S(row, 0), fill = arguments.Count > 2 ? S(row, 2) : " ", align = arguments.Count > 3 ? S(row, 3) : "right";
                    int width = (int)Math.Clamp(N(row, 1), 0, 1000);
                    char c = fill.Length > 0 ? fill[0] : ' ';
                    return align == "left" ? text.PadLeft(width, c) : text.PadRight(width, c);
                };
            case "format": return row => Formats.Number(N(row, 0), S(row, 1));
            case "timeFormat" or "utcFormat": return row => D(row, 0) is { } t ? arguments.Count > 1 ? Formats.Time(t, S(row, 1)) : Formats.Time(t) : null;
            case "monthFormat" or "monthAbbrevFormat": return row => Formats.Time(new DateTime(2012, (int)Math.Clamp(N(row, 0) + 1, 1, 12), 1), name == "monthFormat" ? "%B" : "%b");
            case "dayFormat" or "dayAbbrevFormat": return row => Formats.Time(new DateTime(2012, 1, (int)Math.Clamp(N(row, 0) + 1, 1, 7)), name == "dayFormat" ? "%A" : "%a");
            case "datetime" or "utc":
                return row =>
                {
                    if (arguments.Count == 1) return D(row, 0);
                    double Get(int index, double other) => index < arguments.Count ? N(row, index) : other;
                    double year = Get(0, 2012);
                    return double.IsFinite(year) && year is >= 1 and <= 9000
                        ? new DateTime((int)year, 1, 1).AddMonths((int)Math.Clamp(Get(1, 0), -10_000, 10_000)).AddDays(Get(2, 1) - 1).AddHours(Get(3, 0)).AddMinutes(Get(4, 0)).AddSeconds(Get(5, 0)).AddMilliseconds(Get(6, 0)) : null;
                };
            case "year" or "utcyear": return Part(static t => t.Year);
            case "quarter": return Part(static t => (t.Month + 2) / 3);
            case "month" or "utcmonth": return Part(static t => t.Month - 1);
            case "date" or "utcdate": return Part(static t => t.Day);
            case "day" or "utcday": return Part(static t => (int)t.DayOfWeek);
            case "dayofyear": return Part(static t => t.DayOfYear);
            case "hours" or "utchours": return Part(static t => t.Hour);
            case "minutes": return Part(static t => t.Minute);
            case "seconds": return Part(static t => t.Second);
            case "milliseconds": return Part(static t => t.Millisecond);
            case "time": return row => D(row, 0) is { } t ? Value.Number(t) : double.NaN;
            // Charts in documents must look the same tomorrow.
            default: throw new NotSupportedException($"The function “{name}” is not supported in expressions.");
        }
    }
}
