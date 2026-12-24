using System.Text;

namespace MarkText.Revive.Core.Mathematics;

/// <summary>Translates the common part of the mhchem syntax, \ce and \pu, into LaTeX.</summary>
internal static class Chemistry
{
    private static readonly (string Text, string Command)[] s_arrows =
    [
        ("<=>>", "xrightleftharpoons"), ("<<=>", "xrightleftharpoons"), ("<-->", "xrightleftarrows"), ("<=>", "xrightleftharpoons"), ("<->", "xleftrightarrow"), ("->", "xrightarrow"), ("<-", "xleftarrow"),
        ("⇌", "xrightleftharpoons"), ("→", "xrightarrow"), ("←", "xleftarrow"),
    ];

    public static string Formula(string text)
    {
        var result = new StringBuilder();
        int i = 0;
        // Whether the last thing was part of a molecule, so digits are subscripts and signs are charges.
        bool inMolecule = false;
        while (i < text.Length)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                if (i < text.Length && text[i] is '^' or 'v' && (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1])))
                {
                    result.Append(text[i] == '^' ? @"\uparrow " : @"\downarrow ");
                    i++;
                    continue;
                }
                if (inMolecule && i < text.Length && (char.IsLetter(text[i]) || text[i] is '(' or '[')) result.Append(@"\ ");
                inMolecule = false;
                continue;
            }
            if (Arrow(text, ref i, result))
            {
                inMolecule = false;
                continue;
            }
            switch (c)
            {
                case '$':
                    int close = text.IndexOf('$', i + 1);
                    if (close < 0) close = text.Length;
                    result.Append('{').Append(text.AsSpan(i + 1, close - i - 1)).Append('}');
                    i = Math.Min(text.Length, close + 1);
                    inMolecule = true;
                    continue;
                case '\\':
                    int end = i + 1;
                    while (end < text.Length && char.IsAsciiLetter(text[end])) end++;
                    if (end == i + 1) end = Math.Min(text.Length, end + 1);
                    result.Append(text.AsSpan(i, end - i)).Append(' ');
                    i = end;
                    while (i < text.Length && text[i] == '{') result.Append('{').Append(Group(text, ref i)).Append('}');
                    inMolecule = true;
                    continue;
                case '^' or '_':
                    i++;
                    string script = i < text.Length && text[i] == '{' ? Group(text, ref i) : Charge(text, ref i, c == '^');
                    if (!inMolecule) result.Append("{}");
                    result.Append(c).Append("{\\mathrm{").Append(Signs(script)).Append("}}");
                    // In an isotope such as ^{227}_{90}Th the letter follows both numbers.
                    continue;
                case '{':
                    result.Append("{\\mathrm{").Append(Group(text, ref i)).Append("}}");
                    inMolecule = true;
                    continue;
                case '(' or '[' or ')' or ']':
                    string? state = c == '(' ? State(text, i) : null;
                    if (state is not null)
                    {
                        result.Append(@"\,\mathrm{(").Append(state).Append(")}");
                        i += state.Length + 2;
                        inMolecule = true;
                        continue;
                    }
                    result.Append(c);
                    i++;
                    inMolecule = c is ')' or ']';
                    continue;
                case '+' or '-' when inMolecule && (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1]) || text[i + 1] is ')' or ']' or ',') :
                    result.Append("^{").Append(c).Append('}');
                    i++;
                    continue;
                case '+':
                    result.Append(" {}+{} ");
                    i++;
                    inMolecule = false;
                    continue;
                case '-':
                    result.Append(inMolecule ? @"{-}" : "-");
                    i++;
                    inMolecule = false;
                    continue;
                case '=':
                    result.Append(inMolecule ? "{=}" : "=");
                    i++;
                    inMolecule = false;
                    continue;
                case '#':
                    result.Append(@"{\equiv}");
                    i++;
                    inMolecule = false;
                    continue;
                case '.' or '*' or '·':
                    result.Append(@"\cdot ");
                    i++;
                    inMolecule = false;
                    continue;
            }
            if (char.IsAsciiDigit(c))
            {
                int end = i;
                while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] is '.' or '/' && end + 1 < text.Length && char.IsAsciiDigit(text[end + 1]))) end++;
                string number = text[i..end];
                i = end;
                if (inMolecule) result.Append("_{").Append(number).Append('}');
                else
                {
                    if (number.Split('/') is [var top, var bottom]) result.Append(@"\tfrac{").Append(top).Append("}{").Append(bottom).Append('}');
                    else result.Append(number);
                    if (i < text.Length && !char.IsWhiteSpace(text[i])) result.Append(@"\,");
                }
                continue;
            }
            if (char.IsLetter(c))
            {
                int end = i;
                while (end < text.Length && char.IsLetter(text[end])) end++;
                result.Append(@"\mathrm{").Append(text.AsSpan(i, end - i)).Append('}');
                i = end;
                inMolecule = true;
                continue;
            }
            result.Append(c is '&' or '%' ? "\\" + c : c.ToString());
            i++;
        }
        return result.ToString();
    }

    /// <summary>A number with a unit, for example "123.45e-3 kJ mol^-1".</summary>
    public static string Quantity(string text)
    {
        var result = new StringBuilder();
        text = text.Trim();
        int i = 0;
        while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] is '.' or ',' or '+' or '-' or ' ' && i > 0 && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]))) i++;
        result.Append(text[..i].Trim().Replace("+-", @"\pm ", StringComparison.Ordinal).Replace(",", "{,}", StringComparison.Ordinal).Replace(" ", @"\,", StringComparison.Ordinal));
        if (i < text.Length && text[i] is 'e' or 'E' && i + 1 < text.Length && (char.IsAsciiDigit(text[i + 1]) || text[i + 1] is '-' or '+'))
        {
            int end = i + 2;
            while (end < text.Length && char.IsAsciiDigit(text[end])) end++;
            result.Append(@"\cdot 10^{").Append(text.AsSpan(i + 1, end - i - 1)).Append('}');
            i = end;
        }
        string unit = text[i..].Trim();
        if (unit.Length == 0) return result.ToString();
        if (result.Length > 0) result.Append(@"~");
        for (int at = 0; at < unit.Length;)
        {
            char c = unit[at];
            if (c == '^')
            {
                at++;
                string script = at < unit.Length && unit[at] == '{' ? Group(unit, ref at) : Charge(unit, ref at, true);
                result.Append("^{").Append(script).Append('}');
            }
            else if (char.IsLetter(c))
            {
                int end = at;
                while (end < unit.Length && char.IsLetter(unit[end])) end++;
                result.Append(@"\mathrm{").Append(unit.AsSpan(at, end - at)).Append('}');
                at = end;
            }
            else
            {
                result.Append(c switch { ' ' => @"\,", '*' or '.' => @"\cdot ", '%' => @"\%", '°' => @"\degree ", _ => c.ToString() });
                at++;
            }
        }
        return result.ToString();
    }

    private static bool Arrow(string text, ref int i, StringBuilder result)
    {
        foreach (var (arrow, command) in s_arrows)
        {
            if (string.CompareOrdinal(text, i, arrow, 0, arrow.Length) != 0) continue;
            i += arrow.Length;
            string? over = Label(text, ref i), under = Label(text, ref i);
            result.Append('\\').Append(command);
            if (under is not null) result.Append('[').Append(Formula(under)).Append(']');
            result.Append("{\\ ").Append(over is null ? "" : Formula(over)).Append("\\ }");
            return true;
        }
        return false;
    }

    private static string? Label(string text, ref int i)
    {
        if (i >= text.Length || text[i] != '[') return null;
        int depth = 0, start = i + 1;
        for (; i < text.Length; i++)
        {
            if (text[i] is '[' or '{') depth++;
            else if (text[i] is ']' or '}' && --depth == 0) return text[start..i++];
        }
        return text[start..];
    }

    private static string? State(string text, int i)
    {
        foreach (string state in (string[])["aq", "s", "l", "g", "cr", "am"])
            if (string.CompareOrdinal(text, i + 1, state, 0, state.Length) == 0 && i + 1 + state.Length < text.Length && text[i + 1 + state.Length] == ')') return state;
        return null;
    }

    private static string Group(string text, ref int i)
    {
        int depth = 0, start = i + 1;
        for (; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[start..i++];
        }
        return text[start..];
    }

    private static string Charge(string text, ref int i, bool isSuper)
    {
        int start = i;
        if (isSuper && i < text.Length && text[i] is '+' or '-') i++;
        while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
        if (isSuper && i < text.Length && i > start && text[i] is '+' or '-') i++;
        if (i == start && i < text.Length) i++;
        return text[start..i];
    }

    private static string Signs(string script) => script.Replace(".", @"\bullet ", StringComparison.Ordinal);
}
