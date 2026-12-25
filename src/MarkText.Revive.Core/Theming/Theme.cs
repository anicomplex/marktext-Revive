using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Theming;

public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
{
    /// <summary>Parses CSS color notations. Of a gradient it takes the first color.</summary>
    public static Rgba? Parse(string? css)
    {
        if (string.IsNullOrWhiteSpace(css)) return null;
        var s = css.AsSpan().Trim();
        if (s.Contains("gradient(", StringComparison.OrdinalIgnoreCase))
        {
            var inner = Regex.Match(css, @"#[0-9a-fA-F]{3,8}|(rgb|hsl)a?\([^)]*\)");
            return inner.Success ? Parse(inner.Value) : null;
        }
        if (s[0] == '#')
        {
            s = s[1..];
            if (s.Length is 3 or 4)
            {
                Span<char> wide = stackalloc char[8];
                for (int i = 0; i < s.Length; i++) wide[2 * i] = wide[2 * i + 1] = s[i];
                return Hex(wide[..(2 * s.Length)]);
            }
            return Hex(s);
        }
        if (s.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
        {
            int open = s.IndexOf('('), close = s.IndexOf(')');
            if (open < 0 || close < open) return null;
            var parts = s[(open + 1)..close].ToString().Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 3) return null;
            Span<double> values = stackalloc double[4];
            values[3] = 1;
            for (int i = 0; i < Math.Min(4, parts.Length); i++)
            {
                bool percent = parts[i].EndsWith('%');
                if (!double.TryParse(parts[i].AsSpan().TrimEnd('%'), CultureInfo.InvariantCulture, out values[i])) return null;
                if (percent) values[i] = i == 3 ? values[i] / 100 : values[i] * 2.55;
            }
            return new Rgba(Byte(values[0]), Byte(values[1]), Byte(values[2]), Byte(values[3] * 255));
        }
        if (s.StartsWith("hsl", StringComparison.OrdinalIgnoreCase)) return Hsl(s);
        if (s.Equals("transparent", StringComparison.OrdinalIgnoreCase)) return new Rgba(0, 0, 0, 0);
        var named = System.Drawing.Color.FromName(s.ToString());
        return named.IsKnownColor && !named.IsSystemColor ? new Rgba(named.R, named.G, named.B) : null;
    }

    private static Rgba? Hsl(ReadOnlySpan<char> s)
    {
        int open = s.IndexOf('('), close = s.IndexOf(')');
        if (open < 0 || close < open) return null;
        var parts = s[(open + 1)..close].ToString().Replace("deg", "", StringComparison.OrdinalIgnoreCase).Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 3) return null;
        Span<double> values = stackalloc double[4];
        values[3] = 1;
        for (int i = 0; i < Math.Min(4, parts.Length); i++)
        {
            if (!double.TryParse(parts[i].AsSpan().TrimEnd('%'), CultureInfo.InvariantCulture, out values[i])) return null;
            if (i > 0 && (i < 3 || parts[i].EndsWith('%'))) values[i] /= 100;
        }
        double hue = values[0] / 30, light = Math.Clamp(values[2], 0, 1), reach = Math.Clamp(values[1], 0, 1) * Math.Min(light, 1 - light);
        return new Rgba(Channel(0), Channel(8), Channel(4), Byte(values[3] * 255));

        byte Channel(double from)
        {
            double k = ((from + hue) % 12 + 12) % 12;
            return Byte(255 * (light - reach * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1))));
        }
    }

    private static byte Byte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);

    private static Rgba? Hex(ReadOnlySpan<char> s)
    {
        if (s.Length is not (6 or 8) || !uint.TryParse(s, NumberStyles.HexNumber, null, out uint value)) return null;
        return s.Length == 6 ? new Rgba((byte)(value >> 16), (byte)(value >> 8), (byte)value) : new Rgba((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    /// <summary>The color that results from painting this one over an opaque background.</summary>
    public Rgba Over(Rgba background)
    {
        double alpha = A / 255.0;
        return new Rgba(Byte(R * alpha + background.R * (1 - alpha)), Byte(G * alpha + background.G * (1 - alpha)), Byte(B * alpha + background.B * (1 - alpha)));
    }

    public Rgba WithAlpha(double alpha) => this with { A = Byte(A * alpha) };
    public double Luminance => (0.299 * R + 0.587 * G + 0.114 * B) / 255;
    public string Css => A == 255 ? $"#{R:x2}{G:x2}{B:x2}" : $"rgba({R}, {G}, {B}, {(A / 255.0).ToString("0.###", CultureInfo.InvariantCulture)})";
    public string Hex6 => $"#{R:x2}{G:x2}{B:x2}";
}

/// <summary>
/// A theme of the original application. The style sheets it ships with are the single source of the colors, they are read
/// here for their custom properties and for the token colors of the code highlighter.
/// </summary>
public sealed partial class Theme
{
    private static readonly HashSet<string> s_dark =
    [
        "dark", "material-dark", "dracula", "nord", "catppuccin-mocha", "gruvbox-dark", "tokyo-night", "tokyo-night-storm", "solarized-dark",
        "ayu-dark", "ayu-mirage", "everforest-dark", "rose-pine", "rose-pine-moon", "monokai-pro", "synthwave-84", "horizon-dark", "palenight",
        "oxocarbon-dark", "kanagawa", "nightfox", "cyberdream", "one-dark",
    ];

    private static readonly string[] s_light =
    [
        "light", "graphite", "ulysses", "ayu-light", "catppuccin-latte", "everforest-light", "gruvbox-light", "rose-pine-dawn", "solarized-light", "tokyo-night-light",
    ];

    public static IReadOnlyList<string> Light => s_light;
    public static IReadOnlyList<string> Dark { get; } = [.. s_dark];
    public static bool IsKnown(string id) => s_dark.Contains(id) || s_light.Contains(id);

    private static readonly ConcurrentDictionary<string, Theme> s_cache = new();
    private readonly Dictionary<string, string> _variables;
    private readonly Dictionary<string, Rgba?> _colors = [];

    private Theme(string id, string customCss = "")
    {
        Id = id;
        IsDark = s_dark.Contains(id);
        _variables = Variables(Read("theme.index.css"));
        if (id != "light") foreach (var pair in Variables(Read($"theme.{id}.theme.css"))) _variables[pair.Key] = pair.Value;
        else
        {
            // Only the other themes hand these on to the editor. The light one shows what the style sheet of the editor says.
            _variables["listMarkerColor"] = "var(--editorColor)";
            _variables["selectionColor"] = "rgba(45, 170, 219, 0.3)";
        }
        foreach (var pair in Variables(customCss)) _variables[pair.Key] = pair.Value;
        TokenColors = ReadTokens(id);
    }

    public static Theme Get(string id) => s_cache.GetOrAdd(IsKnown(id) ? id : "light", static key => new Theme(key));

    /// <summary>A theme whose custom properties are replaced by those in a style sheet of the user.</summary>
    public static Theme Get(string id, string customCss) => string.IsNullOrWhiteSpace(customCss) ? Get(id) : new Theme(IsKnown(id) ? id : "light", customCss);

    public string Id { get; }
    public bool IsDark { get; }

    /// <summary>Fonts, sizes and boxes, when the theme has its own.</summary>
    public ThemeStyle? Style { get; private init; }

    /// <summary>Colors by Prism token class, such as "keyword" or "string".</summary>
    public IReadOnlyDictionary<string, TokenStyle> TokenColors { get; }

    /// <summary>"rosePineDawn" for "rose-pine-dawn", the form that translation keys use.</summary>
    public string TranslationKey => "menu.theme." + (Id is "graphite" or "ulysses" ? Id + "Light"
        : Id == "light" ? "cadmiumLight" : Id == "dark" ? "cadmiumDark" : Regex.Replace(Id, "-([a-z0-9])", static m => m.Groups[1].Value.ToUpperInvariant()));

    private static string Read(string name)
    {
        using var reader = new StreamReader(InlineText.Resource(name));
        return reader.ReadToEnd();
    }

    private static Dictionary<string, string> Variables(string css)
    {
        var result = new Dictionary<string, string>();
        foreach (Match match in Regex.Matches(css, @"--([\w-]+)\s*:\s*([^;]+);")) result.TryAdd(match.Groups[1].Value, match.Groups[2].Value.Trim());
        return result;
    }

    private string Resolve(string value, int depth = 0)
    {
        var match = Regex.Match(value, @"^var\(--([\w-]+)\)$");
        return match.Success && depth < 10 && _variables.TryGetValue(match.Groups[1].Value, out string? target) ? Resolve(target, depth + 1) : value;
    }

    public Rgba this[string variable]
    {
        get
        {
            lock (_colors)
            {
                if (!_colors.TryGetValue(variable, out var color))
                    _colors[variable] = color = _variables.TryGetValue(variable, out string? value) ? Rgba.Parse(Resolve(value)) : null;
                return color ?? new Rgba(128, 128, 128);
            }
        }
    }

    public Rgba Background => this["editorBgColor"];

    /// <summary>Width of the editor with its margins, unless the user has set another one.</summary>
    public double EditorWidth => Style?.Width ?? (Id == "light" ? 800 : 750);

    /// <summary>These themes draw square task boxes instead of round ones.</summary>
    public bool HasSquareTasks => Id is "graphite" or "one-dark" or "ulysses";

    public Rgba CodeText => _variables.ContainsKey("codeBlockColor") ? this["codeBlockColor"] : this["editorColor"];

    public Rgba Heading(int level) => this[$"h{Math.Clamp(level, 1, 6)}Color"];

    /// <summary>Accent of an alert in the colors GitHub uses.</summary>
    public Rgba Alert(string type) => Rgba.Parse((type, IsDark) switch
    {
        ("NOTE", false) => "#0969da", ("TIP", false) => "#1a7f37", ("IMPORTANT", false) => "#8250df", ("WARNING", false) => "#9a6700", (_, false) => "#d1242f",
        ("NOTE", true) => "#4493f8", ("TIP", true) => "#3fb950", ("IMPORTANT", true) => "#ab7df8", ("WARNING", true) => "#d29922", _ => "#f85149",
    })!.Value;

    private static Dictionary<string, TokenStyle> ReadTokens(string id)
    {
        var result = new Dictionary<string, TokenStyle>();
        string name = id == "material-dark" ? "dark" : id;
        string css = Regex.Replace(id == "light" ? DefaultTokens : Read($"prism.{name}.theme.css"), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        foreach (Match rule in Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}"))
        {
            var color = Rgba.Parse(Regex.Match(rule.Groups[2].Value, @"(?:^|[;\s])color\s*:\s*([^;]+)").Groups[1].Value);
            bool bold = Regex.IsMatch(rule.Groups[2].Value, @"font-weight\s*:\s*(bold|[6-9]00)"), italic = Regex.IsMatch(rule.Groups[2].Value, @"font-style\s*:\s*italic");
            foreach (string selector in rule.Groups[1].Value.Split(','))
            {
                // Rules for one language only, such as ".language-css .token.string", are left out.
                var match = Regex.Match(selector.Trim(), @"^\.token\.([\w-]+)$");
                if (!match.Success) continue;
                result.TryGetValue(match.Groups[1].Value, out var style);
                result[match.Groups[1].Value] = new TokenStyle(color ?? style.Color, bold || style.Bold, italic || style.Italic);
            }
        }
        return result;
    }

    private const string DefaultTokens = """
        .token.comment, .token.prolog, .token.doctype, .token.cdata { color: slategray; }
        .token.punctuation { color: #999; }
        .token.property, .token.tag, .token.boolean, .token.number, .token.constant, .token.symbol, .token.deleted { color: #905; }
        .token.selector, .token.attr-name, .token.string, .token.char, .token.builtin, .token.inserted { color: #690; }
        .token.operator, .token.entity, .token.url { color: #9a6e3a; }
        .token.atrule, .token.attr-value, .token.keyword { color: #07a; }
        .token.function, .token.class-name { color: #dd4a68; }
        .token.regex, .token.important, .token.variable { color: #e90; }
        .token.important, .token.bold { font-weight: bold; }
        .token.italic { font-style: italic; }
        """;
}

public readonly record struct TokenStyle(Rgba? Color, bool Bold, bool Italic);
