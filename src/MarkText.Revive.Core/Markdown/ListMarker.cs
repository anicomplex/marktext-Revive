using System.Globalization;

namespace MarkText.Revive.Core.Markdown;

/// <summary>Numbering of ordered lists. Everything but <see cref="Decimal"/> needs pandoc's <c>fancy_lists</c>.</summary>
public enum ListStyle : byte { Decimal, Default, LowerAlpha, UpperAlpha, LowerRoman, UpperRoman }

/// <summary>
/// Markers of ordered lists as pandoc reads and writes them. The delimiter is '.' for "1.", ')' for "1)" and '('
/// for "(1)".
/// </summary>
public readonly record struct ListMarker(int Value, ListStyle Style, char Delimiter)
{
    // Pandoc's grammar of numerals also takes forms such as "IIII".
    private static readonly (string Symbol, int Weight, bool Repeats)[] s_roman =
    [
        ("M", 1000, true), ("CM", 900, false), ("D", 500, false), ("CD", 400, false), ("C", 100, true), ("XC", 90, false), ("L", 50, false),
        ("XL", 40, false), ("X", 10, true), ("IX", 9, false), ("V", 5, false), ("IV", 4, false), ("I", 1, true),
    ];

    private static readonly (ListStyle Style, char Delimiter)[] s_outline =
    [
        (ListStyle.UpperRoman, '.'), (ListStyle.UpperAlpha, '.'), (ListStyle.Decimal, '.'), (ListStyle.LowerAlpha, '.'), (ListStyle.LowerRoman, '.'), (ListStyle.Decimal, '('), (ListStyle.LowerAlpha, '('),
    ];

    /// <summary>Marker of an academic outline at a depth, the outermost being 0.</summary>
    public static (ListStyle Style, char Delimiter) Outline(int depth) => s_outline[Math.Clamp(depth, 0, s_outline.Length - 1)];

    private static int ReadRoman(ReadOnlySpan<char> upper)
    {
        int value = 0, at = 0;
        foreach (var (symbol, weight, repeats) in s_roman)
        {
            while (upper[at..].StartsWith(symbol))
            {
                value += weight;
                at += symbol.Length;
                if (!repeats) break;
            }
        }
        return at == upper.Length ? value : 0;
    }

    private static string WriteRoman(int value)
    {
        var text = new System.Text.StringBuilder();
        foreach (var (symbol, weight, _) in s_roman)
        {
            for (; value >= weight; value -= weight) text.Append(symbol);
        }
        return text.ToString();
    }

    /// <summary>Reads "IV.", "(a)" or "3)" at the start of a text. Returns its length, or 0.</summary>
    /// <param name="continued">Style of the list an item would continue: "v." after "iv." is five, and a letter otherwise.</param>
    public static int Read(ReadOnlySpan<char> text, ListStyle? continued, out ListMarker marker)
    {
        marker = default;
        bool isEnclosed = text.StartsWith("(");
        int from = isEnclosed ? 1 : 0, to = from;
        if (to < text.Length && text[to] == '#') to++;
        else if (to < text.Length && char.IsAsciiDigit(text[to])) while (to < text.Length && char.IsAsciiDigit(text[to])) to++;
        else while (to < text.Length && char.IsAsciiLetter(text[to])) to++;
        if (to == from || to - from > 20 || to >= text.Length || (isEnclosed ? text[to] != ')' : text[to] is not ('.' or ')'))) return 0;
        var body = text[from..to];
        char delimiter = isEnclosed ? '(' : text[to];
        var style = continued ?? FirstStyle(body);
        int value = body is "#" ? 1 : ValueOf(body, style);
        if (value < 0) return 0;
        marker = new ListMarker(value, style, delimiter);
        return to + 1;
    }

    private static ListStyle FirstStyle(ReadOnlySpan<char> body)
    {
        if (body[0] == '#') return ListStyle.Default;
        if (char.IsAsciiDigit(body[0])) return ListStyle.Decimal;
        bool isUpper = char.IsAsciiLetterUpper(body[0]);
        return body.Length > 1 || body[0] is 'i' or 'I' ? isUpper ? ListStyle.UpperRoman : ListStyle.LowerRoman : isUpper ? ListStyle.UpperAlpha : ListStyle.LowerAlpha;
    }

    private static int ValueOf(ReadOnlySpan<char> body, ListStyle style)
    {
        switch (style)
        {
            case ListStyle.Decimal or ListStyle.Default:
                return body.Length <= 9 && int.TryParse(body, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : -1;
            case ListStyle.LowerAlpha:
                return body.Length == 1 && char.IsAsciiLetterLower(body[0]) ? body[0] - 'a' + 1 : -1;
            case ListStyle.UpperAlpha:
                return body.Length == 1 && char.IsAsciiLetterUpper(body[0]) ? body[0] - 'A' + 1 : -1;
            default:
                foreach (char c in body) if (style == ListStyle.LowerRoman ? !char.IsAsciiLetterLower(c) : !char.IsAsciiLetterUpper(c)) return -1;
                Span<char> upper = stackalloc char[body.Length];
                body.ToUpperInvariant(upper);
                return ReadRoman(upper) is > 0 and var roman ? roman : -1;
        }
    }

    /// <summary>
    /// The marker as written. Letters start again after "z": any single letter continues such a list, so the text still
    /// reads as the same list.
    /// </summary>
    public override string ToString()
    {
        string letter = ((char)('a' + (Math.Max(Value, 1) - 1) % 26)).ToString();
        string body = Style switch
        {
            ListStyle.Default => "#",
            ListStyle.LowerAlpha => letter,
            ListStyle.UpperAlpha => letter.ToUpperInvariant(),
            ListStyle.LowerRoman => WriteRoman(Value).ToLowerInvariant(),
            ListStyle.UpperRoman => WriteRoman(Value),
            _ => Value.ToString(CultureInfo.InvariantCulture),
        };
        return Delimiter == '(' ? $"({body})" : body + Delimiter;
    }

    /// <summary>What a reader sees in front of the item: "#." counts as numbers.</summary>
    public string Shown => (Style == ListStyle.Default ? this with { Style = ListStyle.Decimal } : this).ToString();

    /// <summary>Pandoc wants two spaces behind what could be an initial, so that "B. Russell won" stays a sentence.</summary>
    public int SpacesBefore(ReadOnlySpan<char> text)
    {
        if (Delimiter != '.') return 1;
        bool isInitial = Style == ListStyle.UpperAlpha || Style == ListStyle.UpperRoman && Value is (1 or 5 or 10 or 50 or 100 or 500 or 1000);
        bool isPage = Style == ListStyle.LowerAlpha && (Value - 1) % 26 == 'p' - 'a' && text.Length > 0 && char.IsAsciiDigit(text[0]);
        return isInitial || isPage ? 2 : 1;
    }
}
