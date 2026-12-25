using System.Globalization;
using System.Text;

namespace MarkText.Revive.Core.Theming;

/// <summary>An edge of a box. A width of zero means that nothing is drawn.</summary>
public readonly record struct Edge(double Width, Rgba Color)
{
    public bool IsVisible => Width > 0 && Color.A > 0;
}

/// <summary>A font that a style sheet brings along, under the name it uses for it.</summary>
public sealed record FontFace(string Name, string File);

/// <summary>
/// The part of CSS that says how the elements of a document look: selectors, the cascade, inheritance, variables, media
/// queries and imports. It reads files next to the style sheet and nothing else, so no style sheet can reach the network.
/// </summary>
public sealed class StyleSheet
{
    private const int MostCharacters = 4_000_000, MostRules = 50_000, MostImports = 32;

    private readonly record struct Declaration(string Name, string Value, bool IsImportant);
    private readonly record struct Rule(Selector Selector, Declaration[] Declarations, int Order);

    private readonly List<Rule> _rules = [];
    private readonly bool _isPaper;
    private readonly double _width;
    private readonly string? _root;
    private int _characters, _imports;

    /// <param name="isPaper">Whether rules for print apply instead of those for the screen.</param>
    /// <param name="width">Width of the window that media queries see.</param>
    public StyleSheet(bool isPaper = false, double width = 1200, string? root = null) => (_isPaper, _width, _root) = (isPaper, width, root is null ? null : Path.GetFullPath(root));

    public List<FontFace> Fonts { get; } = [];

    /// <summary>Whether a rule names this class, such as those of the code highlighter.</summary>
    public bool Mentions(string className) => _rules.Exists(r => r.Selector.Mentions(className));

    public static StyleSheet Load(string path, string? before = null, bool isPaper = false)
    {
        var sheet = new StyleSheet(isPaper, root: Path.GetDirectoryName(Path.GetFullPath(path)));
        if (before is not null) sheet.Add(before);
        sheet.AddFile(Path.GetFullPath(path));
        return sheet;
    }

    private void AddFile(string path)
    {
        // Only files of the folder with the theme. A path like "../../" or on another computer is none of them.
        if (_root is null || ++_imports > MostImports || !path.StartsWith(Path.TrimEndingDirectorySeparator(_root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > MostCharacters) return;
        Add(File.ReadAllText(path), Path.GetDirectoryName(path));
    }

    /// <summary>The file that an address in a style sheet means, or null when it is anything but a file nearby.</summary>
    private static string? FileOf(string address, string? folder)
    {
        int end = address.AsSpan().IndexOfAny('?', '#');
        if (end >= 0) address = address[..end];
        if (folder is null || address.Length == 0 || address.Contains(':', StringComparison.Ordinal) || address[0] is '/' or '\\') return null;
        try { return Path.GetFullPath(Path.Combine(folder, Uri.UnescapeDataString(address))); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    public void Add(string css, string? folder = null)
    {
        _characters += css.Length;
        if (_characters > MostCharacters) return;
        Read(WithoutComments(css), folder);
    }

    // ---- Parsing -----------------------------------------------------------------------------------------------

    private static string WithoutComments(string css)
    {
        if (!css.Contains("/*", StringComparison.Ordinal)) return css;
        var result = new StringBuilder(css.Length);
        for (int i = 0; i < css.Length;)
        {
            if (css[i] is '"' or '\'')
            {
                int end = EndOfString(css, i);
                result.Append(css, i, end - i);
                i = end;
            }
            else if (css[i] == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                int end = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                result.Append(' ');
                i = end < 0 ? css.Length : end + 2;
            }
            else result.Append(css[i++]);
        }
        return result.ToString();
    }

    private static int EndOfString(string css, int start)
    {
        for (int i = start + 1; i < css.Length; i++)
        {
            if (css[i] == '\\') i++;
            else if (css[i] == css[start]) return i + 1;
            else if (css[i] == '\n') return i;
        }
        return css.Length;
    }

    /// <summary>The first of some characters outside of strings and brackets, or the end.</summary>
    private static int Find(string css, int from, int to, ReadOnlySpan<char> wanted)
    {
        int depth = 0;
        for (int i = from; i < to; i++)
        {
            char c = css[i];
            if (c is '"' or '\'') i = EndOfString(css, i) - 1;
            else if (c == '\\') i++;
            else if (depth == 0 && wanted.Contains(c)) return i;
            else if (c is '(' or '[') depth++;
            else if (c is ')' or ']' && depth > 0) depth--;
        }
        return to;
    }

    private static int EndOfBlock(string css, int open, int to)
    {
        int depth = 0;
        for (int i = open; i < to; i++)
        {
            char c = css[i];
            if (c is '"' or '\'') i = EndOfString(css, i) - 1;
            else if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return i;
        }
        return to;
    }

    private void Read(string css, string? folder)
    {
        for (int i = 0; i < css.Length && _rules.Count < MostRules;)
        {
            int stop = Find(css, i, css.Length, "{;}");
            string prelude = css[i..stop].Trim();
            if (stop == css.Length) return;
            if (css[stop] != '{')
            {
                if (prelude.StartsWith("@import", StringComparison.OrdinalIgnoreCase)) Import(prelude[7..].Trim(), folder);
                i = stop + 1;
                continue;
            }
            int end = EndOfBlock(css, stop, css.Length);
            string body = css[(stop + 1)..end];
            i = Math.Min(end + 1, css.Length);
            if (prelude.StartsWith('@'))
            {
                int space = prelude.AsSpan().IndexOfAny(' ', '(');
                string name = (space < 0 ? prelude : prelude[..space]).ToLowerInvariant(), condition = space < 0 ? "" : prelude[space..].Trim();
                if (name == "@media" && Applies(condition) || name == "@supports" && !condition.StartsWith("not", StringComparison.OrdinalIgnoreCase) || name == "@layer") Read(body, folder);
                else if (name == "@font-face") AddFont(body, folder);
                continue;
            }
            var declarations = Declarations(body);
            if (declarations.Length == 0) continue;
            foreach (string part in Split(prelude, ','))
                if (Selector.Parse(part) is { } selector) _rules.Add(new Rule(selector, declarations, _rules.Count));
        }
    }

    private void Import(string text, string? folder)
    {
        string? address = AddressIn(text, out string rest);
        if (address is not null && Applies(rest) && FileOf(address, folder) is { } file) AddFile(file);
    }

    private static string? AddressIn(string text, out string rest)
    {
        rest = "";
        int from = 0;
        bool isUrl = text.StartsWith("url(", StringComparison.OrdinalIgnoreCase);
        if (isUrl) from = 4;
        while (from < text.Length && char.IsWhiteSpace(text[from])) from++;
        if (from >= text.Length) return null;
        int end;
        string address;
        if (text[from] is '"' or '\'')
        {
            end = EndOfString(text, from);
            address = text[(from + 1)..Math.Max(from + 1, end - 1)];
            if (isUrl) end = Math.Max(end, text.IndexOf(')', end - 1) + 1);
        }
        else if (isUrl)
        {
            end = text.IndexOf(')', from);
            if (end < 0) return null;
            address = text[from..end++].Trim();
        }
        else return null;
        rest = text[Math.Min(end, text.Length)..].Trim();
        return address;
    }

    private void AddFont(string body, string? folder)
    {
        string? name = null;
        foreach (var declaration in Declarations(body))
        {
            if (declaration.Name == "font-family") name = Unquote(declaration.Value);
            if (declaration.Name != "src" || name is not { Length: > 0 }) continue;
            foreach (string source in Split(declaration.Value, ','))
            {
                if (!source.StartsWith("url(", StringComparison.OrdinalIgnoreCase) || AddressIn(source, out _) is not { } address || FileOf(address, folder) is not { } file) continue;
                // The compressed formats of the web are none that Windows opens.
                if (Path.GetExtension(file).ToLowerInvariant() is not (".ttf" or ".otf" or ".ttc")) continue;
                if (_root is null || !file.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) continue;
                Fonts.Add(new FontFace(name, file));
                break;
            }
        }
    }

    private static Declaration[] Declarations(string body)
    {
        var result = new List<Declaration>();
        for (int i = 0; i < body.Length;)
        {
            int stop = Find(body, i, body.Length, ";{");
            if (stop < body.Length && body[stop] == '{')
            {
                // Nested rules are beyond this.
                i = EndOfBlock(body, stop, body.Length) + 1;
                continue;
            }
            int colon = body.IndexOf(':', i, stop - i);
            if (colon > i)
            {
                string name = body[i..colon].Trim(), value = body[(colon + 1)..stop].Trim();
                bool isImportant = false;
                int mark = value.LastIndexOf('!');
                if (mark >= 0 && value.AsSpan(mark + 1).Trim().Equals("important", StringComparison.OrdinalIgnoreCase)) (value, isImportant) = (value[..mark].TrimEnd(), true);
                if (name.Length > 0 && value.Length > 0) result.Add(new Declaration(name.StartsWith("--", StringComparison.Ordinal) ? name : name.ToLowerInvariant(), value, isImportant));
            }
            i = stop + 1;
        }
        return [.. result];
    }

    /// <summary>Cuts a list at a separator outside of brackets and strings. Without one, at white space.</summary>
    internal static List<string> Split(string text, char separator = '\0')
    {
        var result = new List<string>();
        for (int i = 0; i <= text.Length;)
        {
            int end = Find(text, i, text.Length, separator == '\0' ? " \t\r\n\f" : [separator]);
            string part = text[i..end].Trim();
            if (part.Length > 0) result.Add(part);
            i = end + 1;
        }
        return result;
    }

    internal static string Unquote(string text)
    {
        text = text.Trim();
        return text.Length >= 2 && text[0] is '"' or '\'' && text[^1] == text[0] ? text[1..^1] : text;
    }

    private bool Applies(string condition)
    {
        if (condition.Length == 0) return true;
        foreach (string query in Split(condition, ','))
        {
            bool applies = true, isNegated = false;
            foreach (string word in Split(query))
            {
                string term = word.ToLowerInvariant();
                if (term is "and" or "only" or "all") continue;
                if (term == "not") isNegated = true;
                else if (term == "screen") applies &= !_isPaper;
                else if (term == "print") applies &= _isPaper;
                else if (term.StartsWith('(')) applies &= Has(term.Trim('(', ')'));
                else applies = false;
            }
            if (applies != isNegated) return true;
        }
        return false;

        bool Has(string feature)
        {
            int colon = feature.IndexOf(':');
            if (colon < 0) return false;
            string name = feature[..colon].Trim(), value = feature[(colon + 1)..].Trim();
            double? length = new Lengths(16, 16, _width).Parse(value);
            return name switch { "min-width" => _width >= length, "max-width" => _width <= length, "prefers-color-scheme" => value == "light", _ => false };
        }
    }

    // ---- Cascade -----------------------------------------------------------------------------------------------

    /// <summary>
    /// What an element looks like. The path leads to it from the root, "html body div#write h1.md-heading" for instance,
    /// with ":2" behind an element for its place among its siblings.
    /// </summary>
    public ComputedStyle StyleOf(string path)
    {
        var elements = new List<Element>();
        var style = ComputedStyle.Initial;
        foreach (string step in Split(path))
        {
            elements.Add(Element.Parse(step));
            style = Compute(elements, style);
        }
        return style;
    }

    private ComputedStyle Compute(List<Element> path, ComputedStyle parent)
    {
        var found = new List<(bool IsImportant, int Weight, int Order, Declaration Declaration)>();
        foreach (var rule in _rules)
        {
            if (!rule.Selector.Matches(path)) continue;
            foreach (var declaration in rule.Declarations) found.Add((declaration.IsImportant, rule.Selector.Weight, rule.Order, declaration));
        }
        // Declarations of one rule keep their order, because the sort is stable.
        var ordered = found.OrderBy(static f => f.IsImportant).ThenBy(static f => f.Weight).ThenBy(static f => f.Order).Select(static f => f.Declaration).ToList();
        var style = parent.Inherit();
        foreach (var declaration in ordered) if (declaration.Name.StartsWith("--", StringComparison.Ordinal)) style.Variables[declaration.Name] = declaration.Value;
        double root = path.Count == 1 ? 16 : style.RootSize;
        // Everything else can be given in units of the size of the text.
        foreach (bool isSize in (bool[])[true, false])
        {
            foreach (var declaration in ordered)
            {
                if (declaration.Name.StartsWith("--", StringComparison.Ordinal) || declaration.Name is "font-size" or "font" != isSize) continue;
                if (Substitute(declaration.Value, style.Variables) is { } value) style.Set(declaration.Name, value, parent, root);
            }
        }
        if (path.Count == 1) style.RootSize = style.FontSize;
        style.Finish();
        return style;
    }

    /// <summary>Puts in the values of variables. Returns null when one of them does not exist and has no replacement.</summary>
    internal static string? Substitute(string value, Dictionary<string, string> variables, int depth = 0)
    {
        while (true)
        {
            int at = value.IndexOf("var(", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return value;
            if (++depth > 24 || value.Length > 20_000) return null;
            int end = Find(value, at + 4, value.Length, ")");
            string inner = value[(at + 4)..end];
            int comma = Find(inner, 0, inner.Length, ",");
            string? text = variables.TryGetValue(inner[..comma].Trim(), out string? known) ? Substitute(known, variables, depth) : null;
            text ??= comma < inner.Length ? Substitute(inner[(comma + 1)..].Trim(), variables, depth) : null;
            if (text is null) return null;
            value = string.Concat(value.AsSpan(0, at), text, value.AsSpan(Math.Min(end + 1, value.Length)));
        }
    }

    // ---- Selectors ---------------------------------------------------------------------------------------------

    private sealed record Element(string Tag, string? Id, string[] Classes, string? Pseudo, int Index, (string Name, string Value)[] Attributes)
    {
        public static Element Parse(string text)
        {
            int index = 0;
            int colon = text.LastIndexOf(':');
            if (colon > 0 && text[colon - 1] != ':' && int.TryParse(text.AsSpan(colon + 1), out index)) text = text[..colon];
            var compound = Compound.Parse(text) ?? throw new ArgumentException(text);
            return new Element(compound.Tag ?? "div", compound.Id, [.. compound.Classes], compound.PseudoElement, index, [.. compound.Attributes.Select(static a => (a.Name, a.Value ?? ""))]);
        }
    }

    private sealed class Compound
    {
        public string? Tag, Id, PseudoElement;
        public readonly List<string> Classes = [];
        public readonly List<(string Name, char Operator, string? Value)> Attributes = [];
        public readonly List<(string Name, string? Argument, List<Selector>? Inner)> Pseudos = [];

        public static Compound? Parse(string text)
        {
            var result = new Compound();
            for (int i = 0; i < text.Length;)
            {
                char c = text[i];
                if (c == '*') i++;
                else if (c is '#' or '.')
                {
                    string name = Name(text, ref i, 1);
                    if (name.Length == 0) return null;
                    if (c == '#') result.Id = name;
                    else result.Classes.Add(name);
                }
                else if (c == '[')
                {
                    int end = Find(text, i + 1, text.Length, "]");
                    string inner = text[(i + 1)..end];
                    int equals = inner.IndexOf('=');
                    if (equals <= 0) result.Attributes.Add((inner.Trim(), '\0', null));
                    else
                    {
                        char sign = inner[equals - 1];
                        bool isSign = sign is '~' or '|' or '^' or '$' or '*';
                        result.Attributes.Add((inner[..(isSign ? equals - 1 : equals)].Trim(), isSign ? sign : '=', Unquote(inner[(equals + 1)..])));
                    }
                    i = end + 1;
                }
                else if (c == ':')
                {
                    bool isElement = i + 1 < text.Length && text[i + 1] == ':';
                    string name = Name(text, ref i, isElement ? 2 : 1).ToLowerInvariant();
                    string? argument = null;
                    if (i < text.Length && text[i] == '(')
                    {
                        int end = Find(text, i + 1, text.Length, ")");
                        argument = text[(i + 1)..end];
                        i = end + 1;
                    }
                    if (isElement || name is "before" or "after" or "first-line" or "first-letter") result.PseudoElement = name;
                    else
                    {
                        List<Selector>? inner = null;
                        if (name is "not" or "is" or "where" or "matches" or "-webkit-any")
                        {
                            inner = [];
                            foreach (string part in Split(argument ?? "", ','))
                            {
                                if (Selector.Parse(part) is not { } selector) return null;
                                inner.Add(selector);
                            }
                        }
                        result.Pseudos.Add((name, argument, inner));
                    }
                }
                else
                {
                    string name = Name(text, ref i, 0);
                    if (name.Length == 0) return null;
                    result.Tag = name.ToLowerInvariant();
                }
            }
            return result;
        }

        private static string Name(string text, ref int at, int skip)
        {
            int start = at + skip, i = start;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '-' or '_' or '\\' || text[i] > 127)) i += text[i] == '\\' ? 2 : 1;
            at = Math.Min(i, text.Length);
            return text[Math.Min(start, at)..at].Replace("\\", "", StringComparison.Ordinal);
        }

        public int Weight
        {
            get
            {
                int weight = (Id is null ? 0 : 10_000) + 100 * (Classes.Count + Attributes.Count) + (Tag is null ? 0 : 1) + (PseudoElement is null ? 0 : 1);
                foreach (var (name, _, inner) in Pseudos) weight += inner is null ? 100 : name == "where" || inner.Count == 0 ? 0 : inner.Max(static s => s.Weight);
                return weight;
            }
        }

        public bool Matches(List<Element> path, int at)
        {
            var element = path[at];
            if (Tag is not null && Tag != element.Tag || Id is not null && Id != element.Id || PseudoElement != element.Pseudo) return false;
            foreach (string name in Classes) if (Array.IndexOf(element.Classes, name) < 0) return false;
            foreach (var (name, sign, value) in Attributes)
            {
                string? actual = name == "class" ? string.Join(' ', element.Classes) : name == "id" ? element.Id : Array.Find(element.Attributes, a => a.Name == name).Value;
                if (actual is null) return false;
                bool matches = sign switch
                {
                    '\0' => true, '=' => actual == value, '~' => actual.Split(' ').Contains(value), '|' => actual == value || actual.StartsWith(value + "-", StringComparison.Ordinal),
                    '^' => actual.StartsWith(value!, StringComparison.Ordinal), '$' => actual.EndsWith(value!, StringComparison.Ordinal), _ => actual.Contains(value!, StringComparison.Ordinal),
                };
                if (!matches) return false;
            }
            foreach (var (name, argument, inner) in Pseudos)
            {
                bool matches = name switch
                {
                    "root" => element.Tag == "html",
                    "not" => !inner!.Exists(s => s.Matches(path, at)),
                    "is" or "where" or "matches" or "-webkit-any" => inner!.Exists(s => s.Matches(path, at)),
                    "nth-child" or "nth-of-type" => element.Index > 0 && IsNth(element.Index, argument),
                    "first-child" or "first-of-type" => element.Index == 1,
                    "link" or "any-link" => element.Tag == "a",
                    _ => false,
                };
                if (!matches) return false;
            }
            return true;
        }

        private static bool IsNth(int index, string? formula)
        {
            formula = (formula ?? "").Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
            if (formula is "even" or "odd") return index % 2 == (formula == "even" ? 0 : 1);
            int n = formula.IndexOf('n'), step = 0, start = 0;
            if (n < 0) return int.TryParse(formula, out start) && start == index;
            string first = formula[..n], second = formula[(n + 1)..];
            if (first is "" or "+") step = 1;
            else if (first == "-") step = -1;
            else if (!int.TryParse(first, CultureInfo.InvariantCulture, out step)) return false;
            if (second.Length > 0 && !int.TryParse(second, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out start)) return false;
            return step == 0 ? index == start : (index - start) % step == 0 && (index - start) / step >= 0;
        }
    }

    private sealed class Selector
    {
        private readonly List<(Compound Compound, char Before)> _parts = [];

        public int Weight { get; private set; }
        public bool Mentions(string className) => _parts.Exists(p => p.Compound.Classes.Contains(className));

        public static Selector? Parse(string text)
        {
            var result = new Selector();
            char before = ' ';
            for (int i = 0; i < text.Length;)
            {
                if (char.IsWhiteSpace(text[i])) i++;
                else if (text[i] is '>' or '+' or '~') before = text[i++];
                else
                {
                    int end = Find(text, i, text.Length, " \t\r\n\f>+~");
                    if (Compound.Parse(text[i..end]) is not { } compound) return null;
                    result._parts.Add((compound, before));
                    result.Weight += compound.Weight;
                    before = ' ';
                    i = end;
                }
            }
            return result._parts.Count > 0 ? result : null;
        }

        public bool Matches(List<Element> path) => Matches(path, path.Count - 1);
        public bool Matches(List<Element> path, int at) => _parts[^1].Compound.Matches(path, at) && Above(path, at, _parts.Count - 1);

        private bool Above(List<Element> path, int at, int part)
        {
            if (part == 0) return true;
            char combinator = _parts[part].Before;
            // What stands next to an element is not part of its path.
            if (combinator is '+' or '~') return false;
            for (int i = at - 1; i >= 0; i--)
            {
                if (_parts[part - 1].Compound.Matches(path, i) && Above(path, i, part - 1)) return true;
                if (combinator == '>') return false;
            }
            return false;
        }
    }
}

/// <summary>Reads lengths, with the sizes that relative ones refer to.</summary>
internal readonly record struct Lengths(double Font, double Root, double Whole)
{
    public double? Parse(string text)
    {
        int at = 0;
        text = text.Trim().ToLowerInvariant();
        return Sum(text, ref at) is { } value && at >= text.Length && double.IsFinite(value) ? value : null;
    }

    private double? Sum(string s, ref int at)
    {
        var value = Product(s, ref at);
        while (value is not null)
        {
            int start = at;
            Skip(s, ref at);
            if (at >= s.Length || s[at] is not ('+' or '-')) { at = start; if (string.IsNullOrWhiteSpace(s[at..])) at = s.Length; return value; }
            char sign = s[at++];
            if (Product(s, ref at) is not { } next) return null;
            value += sign == '+' ? next : -next;
        }
        return null;
    }

    private double? Product(string s, ref int at)
    {
        var value = Term(s, ref at);
        while (value is not null)
        {
            int start = at;
            Skip(s, ref at);
            if (at >= s.Length || s[at] is not ('*' or '/')) { at = start; return value; }
            char sign = s[at++];
            if (Term(s, ref at) is not { } next) return null;
            value = sign == '*' ? value * next : value / next;
        }
        return null;
    }

    private double? Term(string s, ref int at)
    {
        Skip(s, ref at);
        int start = at;
        while (at < s.Length && (char.IsAsciiLetter(s[at]) || s[at] == '-' && at > start)) at++;
        if (at < s.Length && s[at] == '(')
        {
            string name = s[start..at++];
            if (name is not ("" or "calc" or "min" or "max" or "clamp")) return null;
            var values = new List<double>();
            while (true)
            {
                if (Sum(s, ref at) is not { } value) return null;
                values.Add(value);
                Skip(s, ref at);
                if (at >= s.Length) return null;
                if (s[at++] == ')') break;
            }
            return name switch { "min" => values.Min(), "max" => values.Max(), "clamp" when values.Count == 3 => Math.Max(values[0], Math.Min(values[1], values[2])), _ => values[0] };
        }
        at = start;
        if (at < s.Length && s[at] is '+' or '-') at++;
        while (at < s.Length && (char.IsAsciiDigit(s[at]) || s[at] == '.')) at++;
        if (!double.TryParse(s.AsSpan(start, at - start), CultureInfo.InvariantCulture, out double number)) return null;
        int unit = at;
        while (at < s.Length && (char.IsAsciiLetter(s[at]) || s[at] == '%')) at++;
        return s[unit..at] switch
        {
            "" or "px" => number, "em" => number * Font, "rem" => number * Root, "%" => number / 100 * Whole, "pt" => number * 96 / 72, "ex" or "ch" => number * Font / 2,
            "vw" => number / 100 * 1200, "vh" => number / 100 * 800, "cm" => number * 96 / 2.54, "mm" => number * 96 / 25.4, "in" => number * 96, _ => null,
        };
    }

    private static void Skip(string s, ref int at)
    {
        while (at < s.Length && char.IsWhiteSpace(s[at])) at++;
    }
}

/// <summary>The properties of an element that the editor can draw.</summary>
public sealed class ComputedStyle
{
    internal static ComputedStyle Initial => new();

    public Dictionary<string, string> Variables { get; private init; } = [];
    public Rgba Color { get; private set; } = new(0, 0, 0);
    public Rgba Background { get; private set; } = new(0, 0, 0, 0);
    public string? Font { get; private set; }
    public double FontSize { get; private set; } = 16;
    internal double RootSize { get; set; } = 16;
    public int Weight { get; private set; } = 400;
    public bool IsItalic { get; private set; }
    public bool IsUnderlined { get; private set; }
    public string Align { get; private set; } = "";

    /// <summary>Height of a line as a multiple of the size, or null for the one of the font.</summary>
    public double? LineHeight => _lineFactor ?? _lineLength / FontSize;
    private double? _lineFactor, _lineLength;

    public Edge Left => _edges[0];
    public Edge Top => _edges[1];
    public Edge Right => _edges[2];
    public Edge Bottom => _edges[3];
    private readonly Edge[] _edges = new Edge[4];
    private readonly double[] _widths = [3, 3, 3, 3];
    private readonly Rgba?[] _colors = new Rgba?[4];
    private readonly bool[] _hasLine = new bool[4];

    public double? Height { get; private set; }

    /// <summary>Widest that the element becomes, as it was written.</summary>
    public string? MaxWidth { get; private set; }

    /// <summary>Whether the box is only as wide as its text.</summary>
    public bool IsShrunk { get; private set; }

    internal ComputedStyle Inherit() => new()
    {
        Variables = new Dictionary<string, string>(Variables), Color = Color, Font = Font, FontSize = FontSize, RootSize = RootSize, Weight = Weight, IsItalic = IsItalic, Align = Align, _lineFactor = _lineFactor, _lineLength = _lineLength,
    };

    internal void Finish()
    {
        for (int i = 0; i < 4; i++) _edges[i] = _hasLine[i] ? new Edge(_widths[i], _colors[i] ?? Color) : default;
    }

    private static readonly string[] s_sides = ["left", "top", "right", "bottom"];

    internal void Set(string name, string value, ComputedStyle parent, double root)
    {
        string word = value.Trim().ToLowerInvariant();
        bool inherits = word is "inherit", isReset = word is "initial" or "unset" or "revert" or "none";
        var lengths = new Lengths(FontSize, root, 0);
        switch (name)
        {
            case "color":
                if (inherits || word is "unset" or "currentcolor") Color = parent.Color;
                else if (Rgba.Parse(value) is { } color) Color = color;
                break;
            case "background" or "background-color":
                if (inherits) Background = parent.Background;
                else if (word is "currentcolor") Background = Color;
                else if (isReset) Background = default;
                else if (Rgba.Parse(value) is { } whole) Background = whole;
                else if (name == "background")
                {
                    foreach (string part in StyleSheet.Split(value))
                    {
                        if (Rgba.Parse(part) is not { } found) continue;
                        Background = found;
                        return;
                    }
                    // A picture without a color takes away the one there was.
                    Background = default;
                }
                break;
            case "font-family":
                if (inherits) Font = parent.Font;
                else if (!isReset) Font = value;
                break;
            case "font-size":
                if (SizeOf(word, parent.FontSize, root) is { } size) FontSize = size;
                break;
            case "font":
                var parts = StyleSheet.Split(value);
                int at = parts.FindIndex(p => char.IsAsciiDigit(p[0]) && p.AsSpan().IndexOfAnyInRange('a', 'z') > 0 || p.EndsWith('%') || p.Contains('/', StringComparison.Ordinal));
                if (at < 0 || at + 1 >= parts.Count) break;
                string[] both = parts[at].Split('/');
                Set("font-size", both[0], parent, root);
                if (both.Length > 1) Set("line-height", both[1], parent, root);
                Font = string.Join(' ', parts.Skip(at + 1));
                Weight = parts.Take(at).Any(static p => p is "bold" or "600" or "700" or "800") ? 700 : 400;
                IsItalic = parts.Take(at).Contains("italic");
                break;
            case "font-weight":
                if (inherits) Weight = parent.Weight;
                else if (word is "normal" || isReset) Weight = 400;
                else if (word is "bold") Weight = 700;
                else if (word is "bolder") Weight = parent.Weight < 600 ? 700 : 900;
                else if (word is "lighter") Weight = parent.Weight < 600 ? 300 : 400;
                else if (int.TryParse(word, out int weight)) Weight = Math.Clamp(weight, 1, 999);
                break;
            case "font-style":
                IsItalic = inherits ? parent.IsItalic : word.StartsWith("italic", StringComparison.Ordinal) || word.StartsWith("oblique", StringComparison.Ordinal);
                break;
            case "line-height":
                if (inherits) (_lineFactor, _lineLength) = (parent._lineFactor, parent._lineLength);
                else if (isReset || word is "normal") (_lineFactor, _lineLength) = (null, null);
                else if (double.TryParse(word, CultureInfo.InvariantCulture, out double factor)) (_lineFactor, _lineLength) = (factor, null);
                else if ((lengths with { Whole = FontSize }).Parse(word) is { } length) (_lineFactor, _lineLength) = (null, length);
                break;
            case "text-align":
                Align = inherits ? parent.Align : word;
                break;
            case "text-decoration" or "text-decoration-line":
                IsUnderlined = word.Contains("underline", StringComparison.Ordinal);
                break;
            case "height" when lengths.Parse(word) is { } height:
                Height = height;
                break;
            case "max-width":
                MaxWidth = word;
                break;
            case "display":
                IsShrunk = word.StartsWith("inline", StringComparison.Ordinal) || word == "table";
                break;
            case "width" when word is "fit-content" or "max-content" or "min-content":
                IsShrunk = true;
                break;
            case "border":
                for (int side = 0; side < 4; side++) SetEdge(side, value, lengths);
                break;
            case "border-width" or "border-style" or "border-color":
                var each = StyleSheet.Split(value);
                if (each.Count == 0) break;
                for (int side = 0; side < 4; side++)
                {
                    // One value counts for all sides, two for top and right, and so on from the top.
                    int index = (side + 3) % 4;
                    string part = each.Count == 1 ? each[0] : each.Count == 2 ? each[index % 2] : each.Count == 3 ? each[index == 3 ? 1 : index] : each[index];
                    SetEdgePart(side, name[7..], part, lengths);
                }
                break;
            default:
                if (!name.StartsWith("border-", StringComparison.Ordinal)) break;
                string[] words = name.Split('-');
                int which = Array.IndexOf(s_sides, words[1]);
                if (which < 0) break;
                if (words.Length == 2) SetEdge(which, value, lengths);
                else if (words.Length == 3) SetEdgePart(which, words[2], value, lengths);
                break;
        }
    }

    private void SetEdge(int side, string value, Lengths lengths)
    {
        (_hasLine[side], _widths[side], _colors[side]) = (false, 3, null);
        foreach (string part in StyleSheet.Split(value))
        {
            if (IsLine(part) is { } hasLine) _hasLine[side] = hasLine;
            else if (WidthOf(part, lengths) is { } width) _widths[side] = width;
            else if (Rgba.Parse(part) is { } color) _colors[side] = color;
        }
    }

    private void SetEdgePart(int side, string what, string value, Lengths lengths)
    {
        if (what == "style" && IsLine(value) is { } hasLine) _hasLine[side] = hasLine;
        else if (what == "width" && WidthOf(value, lengths) is { } width) _widths[side] = width;
        else if (what == "color" && Rgba.Parse(value) is { } color) _colors[side] = color;
    }

    private static bool? IsLine(string text) => text.Trim().ToLowerInvariant() switch
    {
        "none" or "hidden" or "initial" or "unset" => false,
        "solid" or "dashed" or "dotted" or "double" or "groove" or "ridge" or "inset" or "outset" => true,
        _ => null,
    };

    private static double? WidthOf(string text, Lengths lengths) => text.Trim().ToLowerInvariant() switch { "thin" => 1, "medium" => 3, "thick" => 5, var other => lengths.Parse(other) };

    private static double? SizeOf(string word, double parent, double root) => word switch
    {
        "inherit" or "unset" => parent, "smaller" => parent / 1.2, "larger" => parent * 1.2,
        "xx-small" => 9, "x-small" => 10, "small" => 13, "medium" or "initial" => 16, "large" => 18, "x-large" => 24, "xx-large" => 32,
        _ => new Lengths(parent, root, parent).Parse(word) is { } size and > 0 ? size : null,
    };
}
