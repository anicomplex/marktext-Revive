using System.Globalization;
using System.Windows.Media.TextFormatting;

namespace MarkText.Revive.Editor;

/// <summary>What text looks like before inline styles apply.</summary>
internal readonly record struct TextRole(TextRoleKind Kind, int Level = 0, string? Token = null);

internal enum TextRoleKind : byte { Body, Heading, Quote, TableHeader, Code, Source, Definition, Dimmed, Label, Done }

/// <summary>Font, size and line geometry of a role.</summary>
internal sealed class TextStyle
{
    public required Typeface Typeface { get; init; }
    public required double Size { get; init; }
    public required double LineHeight { get; init; }
    public required Brush Foreground { get; init; }
    public required TextRole Role { get; init; }

    /// <summary>Height and ascent of the main font. Lines are aligned by them, so a fallback font does not move the baseline.</summary>
    public double Ascent { get; private set; }
    public double NaturalHeight { get; private set; }

    public void Measure()
    {
        NaturalHeight = Typeface.FontFamily.LineSpacing * Size;
        Ascent = Typeface.FontFamily.Baseline * Size;
        if (Typeface.TryGetGlyphTypeface(out var glyphs) && glyphs is not null)
        {
            NaturalHeight = glyphs.Height * Size;
            Ascent = glyphs.Baseline * Size;
        }
    }
}

internal sealed class RunProperties(TextStyle style, Typeface typeface, double size, Brush foreground, TextDecorationCollection? decorations, BaselineAlignment alignment, double pixelsPerDip) : TextRunProperties
{
    public override Typeface Typeface { get; } = typeface;
    public override double FontRenderingEmSize { get; } = size;
    public override double FontHintingEmSize => FontRenderingEmSize;
    public override TextDecorationCollection? TextDecorations { get; } = decorations;
    public override Brush ForegroundBrush { get; } = foreground;
    public override Brush? BackgroundBrush => null;
    public override CultureInfo CultureInfo => CultureInfo.CurrentUICulture;
    public override TextEffectCollection? TextEffects => null;
    public override BaselineAlignment BaselineAlignment { get; } = alignment;
    public TextStyle Style { get; } = style;
    public double Scale { get; } = pixelsPerDip;
}

/// <summary>
/// Fonts, colors and measures for one combination of theme, preferences and screen resolution. All of it is frozen and
/// cached, so drawing allocates next to nothing. A change of any input creates a new palette.
/// </summary>
internal sealed class Palette
{
    private readonly Dictionary<TextRole, TextStyle> _styles = [];
    private readonly Dictionary<(TextRole, InlineStyle, string?), RunProperties> _runs = [];
    private readonly Dictionary<Rgba, SolidColorBrush> _brushes = [];
    private readonly Dictionary<string, Rgba?> _htmlColors = [];

    /// <param name="isPage">Whether this is for paper or a picture and not for the screen.</param>
    public Palette(Theme theme, Preferences preferences, double zoom, double pixelsPerDip, bool isPage = false)
    {
        IsPage = isPage;
        Theme = theme;
        PixelsPerDip = pixelsPerDip;
        Zoom = zoom;
        // What the user has set goes before what the theme says, and that before the defaults.
        var style = theme.Style;
        double Number(string key, double? own, double least, double most) => Math.Clamp(own is { } value && (style!.IsFixed || !preferences.IsChanged(key)) ? value : preferences.Number(key), least, most);
        string Name(string key, string? own) => own is not null && (style!.IsFixed || !preferences.IsChanged(key)) ? own : preferences.String(key);
        FontSize = Number("fontSize", style?.FontSize, 6, 72) * zoom;
        LineHeight = Number("lineHeight", style?.LineHeight, 1, 3);
        CodeSize = Number("codeFontSize", style?.CodeSize, 6, 72) * zoom;
        BodyFont = Fonts.Family(Name("editorFontFamily", style?.Font), "Open Sans", isCode: false, style?.Fonts);
        CodeFont = Fonts.Family(Name("codeFontFamily", style?.CodeFont), "DejaVu Sans Mono", isCode: true, style?.Fonts);
        TabSize = Math.Clamp(preferences.Int("tabSize"), 1, 8);
        // Below 150 % hinted glyphs on whole pixels are much clearer, above it the exact outlines are.
        Formatting = pixelsPerDip * zoom < 1.5 ? TextFormattingMode.Display : TextFormattingMode.Ideal;
        ColumnWidth = ParseWidth(preferences.String("editorLineWidth"), theme) * (preferences.String("editorLineWidth").EndsWith('%') ? 1 : zoom);
        SmoothScrolling = preferences.Is("smoothScrolling");
        LineNumbers = preferences.Is("codeBlockLineNumbers");
        SourceLineNumbers = preferences.Is("sourceCodeLineNumbers");
        WrapCode = preferences.Is("wrapCodeBlocks");
        MermaidTheme = preferences.String(theme.IsDark ? "mermaidDarkTheme" : "mermaidLightTheme");
        HasSimpleSequences = preferences.String("sequenceTheme") == "simple";
        Direction = preferences.String("textDirection") == "rtl" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        if (isPage) (Formatting, WrapCode, SmoothScrolling, ColumnWidth) = (TextFormattingMode.Ideal, true, false, 100_000);
        TypographyOf = Style(new TextRole(TextRoleKind.Body));
    }

    public bool IsPage { get; }

    public Theme Theme { get; }
    public double PixelsPerDip { get; }
    public double Zoom { get; }
    public double FontSize { get; }
    public double LineHeight { get; }
    public double CodeSize { get; }
    public FontFamily BodyFont { get; }
    public FontFamily CodeFont { get; }
    public TextFormattingMode Formatting { get; }
    public int TabSize { get; }
    public bool SmoothScrolling { get; }
    public bool LineNumbers { get; }
    public bool SourceLineNumbers { get; }
    public bool WrapCode { get; }
    public string MermaidTheme { get; }
    public bool HasSimpleSequences { get; }
    public FlowDirection Direction { get; }
    public TextStyle TypographyOf { get; }

    /// <summary>Width of the text column, or a negative share of the window for a percentage.</summary>
    public double ColumnWidth { get; }

    /// <summary>Scales the measures of the style sheet, which are written for a 16 px font.</summary>
    public double Unit => FontSize / 16;

    private static double ParseWidth(string text, Theme theme)
    {
        text = text.Trim();
        double Number(string suffix) => double.TryParse(text[..^suffix.Length], CultureInfo.InvariantCulture, out double value) ? value : 0;
        if (text.EndsWith("px")) return Math.Clamp(Number("px"), 200, 10000);
        if (text.EndsWith("ch")) return Math.Clamp(Number("ch") * 8.8, 200, 10000);
        if (text.EndsWith('%')) return -Math.Clamp(Number("%"), 10, 100) / 100;
        return theme.EditorWidth;
    }

    public SolidColorBrush Brush(Rgba color)
    {
        if (_brushes.TryGetValue(color, out var brush)) return brush;
        brush = new SolidColorBrush(Color.FromArgb(color.A, color.R, color.G, color.B));
        brush.Freeze();
        return _brushes[color] = brush;
    }

    public SolidColorBrush Brush(string variable) => Brush(Theme[variable]);

    public Pen Pen(string variable, double width)
    {
        var pen = new Pen(Brush(variable), width);
        pen.Freeze();
        return pen;
    }

    /// <summary>The look of a level when the theme has its own.</summary>
    public HeadingStyle? HeadingOf(int level) => Theme.Style?.Headings is { } own ? own[Math.Clamp(level, 1, 6) - 1] : null;

    private static readonly double[] s_headingSizes = [1.875, 1.5, 1.375, 1.25, 1.125, 1];

    public TextStyle Style(TextRole role)
    {
        if (_styles.TryGetValue(role, out var style)) return style;
        var (family, size, weight, line, color) = role.Kind switch
        {
            TextRoleKind.Heading when HeadingOf(role.Level) is { } own => (own.Font is null ? BodyFont : Fonts.Family(own.Font, "Open Sans", isCode: false, Theme.Style!.Fonts), FontSize * own.Size, FontWeight.FromOpenTypeWeight(own.Weight), own.LineHeight, own.Color),
            TextRoleKind.Heading => (BodyFont, FontSize * s_headingSizes[role.Level - 1], FontWeights.Bold, 1.4, Theme.Heading(role.Level)),
            TextRoleKind.Quote => (BodyFont, FontSize, FontWeights.Normal, LineHeight, Theme["blockquoteTextColor"]),
            TextRoleKind.TableHeader => (BodyFont, FontSize, FontWeights.Bold, LineHeight, Theme.Style?.TableHeaderText ?? Theme["editorColor"]),
            TextRoleKind.Code => (CodeFont, CodeSize, FontWeights.Normal, Theme.Style?.CodeLineHeight ?? 1.6, Theme.CodeText),
            TextRoleKind.Source => (CodeFont, CodeSize, FontWeights.Normal, 1.6, Theme["editorColor"]),
            TextRoleKind.Label => (CodeFont, CodeSize * 0.88, FontWeights.SemiBold, 1.4, Theme["editorColor50"]),
            TextRoleKind.Definition or TextRoleKind.Dimmed => (BodyFont, FontSize, FontWeights.Normal, LineHeight, Theme["editorColor50"]),
            TextRoleKind.Done => (BodyFont, FontSize, FontWeights.Normal, LineHeight, Theme["editorColor40"]),
            _ => (BodyFont, FontSize, FontWeights.Normal, LineHeight, Theme["editorColor"]),
        };
        style = new TextStyle
        {
            Role = role, Typeface = new Typeface(family, role.Kind == TextRoleKind.Heading && HeadingOf(role.Level)?.IsItalic == true ? FontStyles.Italic : FontStyles.Normal, weight, FontStretches.Normal), Size = size,
            LineHeight = Math.Round(size * line * PixelsPerDip) / PixelsPerDip, Foreground = Brush(color),
        };
        style.Measure();
        return _styles[role] = style;
    }

    /// <summary>Properties of a run, combining the role of its block with inline styles, a highlighter token or an HTML color.</summary>
    public RunProperties Run(TextRole role, InlineStyle inline, string? color)
    {
        inline &= ~InlineStyle.Decoded;
        if (_runs.TryGetValue((role, inline, color), out var run)) return run;
        var style = Style(role with { Token = null });
        var family = style.Typeface.FontFamily;
        double size = style.Size;
        var weight = style.Typeface.Weight;
        var slant = style.Typeface.Style;
        var brush = style.Foreground;
        var alignment = BaselineAlignment.Baseline;
        var decorations = new TextDecorationCollection();

        if (role.Token is not null && Theme.TokenColors.TryGetValue(role.Token, out var token))
        {
            if (token.Color is { } tokenColor) brush = Brush(tokenColor);
            if (token.Bold) weight = FontWeights.Bold;
            if (token.Italic) slant = FontStyles.Italic;
        }
        if (inline.HasFlag(InlineStyle.Bold))
        {
            weight = FontWeights.Bold;
            if (role.Kind is not TextRoleKind.Heading) brush = Brush("strongColor");
        }
        if (inline.HasFlag(InlineStyle.Italic))
        {
            slant = FontStyles.Italic;
            if (role.Kind is not TextRoleKind.Heading) brush = Brush("emColor");
        }
        if ((inline & (InlineStyle.Code | InlineStyle.Keyboard | InlineStyle.MathSource)) != 0)
        {
            family = CodeFont;
            size *= 0.85;
            if (inline.HasFlag(InlineStyle.Code) && role.Kind is not TextRoleKind.Heading) brush = Theme.Style?.InlineCodeText is { } own ? Brush(own) : Brush("editorColor80");
        }
        if (inline.HasFlag(InlineStyle.Definition)) brush = Brush("editorColor50");
        if (inline.HasFlag(InlineStyle.Link))
        {
            brush = Brush("linkColor");
        }
        if (inline.HasFlag(InlineStyle.Highlight) && Theme.Style?.MarkText is { } marked) brush = Brush(marked);
        if (inline.HasFlag(InlineStyle.Underline) || inline.HasFlag(InlineStyle.Link) && Theme.Style?.HasUnderlinedLinks == true) decorations.Add(Line(TextDecorationLocation.Underline, brush));
        if (inline.HasFlag(InlineStyle.Addition)) brush = Brush(new Rgba(0x1a, 0x7f, 0x37));
        if (inline.HasFlag(InlineStyle.Deletion)) brush = Brush("deleteColor");
        if ((inline & (InlineStyle.Strike | InlineStyle.Deletion)) != 0) decorations.Add(Line(TextDecorationLocation.Strikethrough, brush));
        if ((inline & (InlineStyle.Superscript | InlineStyle.Subscript | InlineStyle.Small)) != 0) size *= 0.75;
        if (inline.HasFlag(InlineStyle.Superscript)) alignment = BaselineAlignment.Superscript;
        if (inline.HasFlag(InlineStyle.Subscript)) alignment = BaselineAlignment.Subscript;
        if ((inline & (InlineStyle.Marker | InlineStyle.Tag)) != 0)
        {
            brush = Brush("editorColor30");
            weight = inline.HasFlag(InlineStyle.Bold) ? weight : style.Typeface.Weight;
        }
        if (color is not null && HtmlColor(color) is { } custom) brush = Brush(custom);
        decorations.Freeze();
        run = new RunProperties(style, new Typeface(family, slant, weight, FontStretches.Normal), size, brush, decorations.Count > 0 ? decorations : null, alignment, PixelsPerDip)
        {
            PixelsPerDip = PixelsPerDip,
        };
        return _runs[(role, inline, color)] = run;
    }

    private static TextDecoration Line(TextDecorationLocation location, Brush brush)
    {
        var pen = new Pen(brush, 1);
        pen.Freeze();
        return new TextDecoration(location, pen, location == TextDecorationLocation.Underline ? 1 : 0, TextDecorationUnit.FontRecommended, TextDecorationUnit.Pixel);
    }

    private Rgba? HtmlColor(string css)
    {
        if (!_htmlColors.TryGetValue(css, out var color)) _htmlColors[css] = color = Rgba.Parse(css);
        return color;
    }

    public Brush? CssBrush(string css) => HtmlColor(css) is { } color ? Brush(color) : null;

    /// <summary>Width of a text without shaping it, precise enough to size table columns and to estimate heights.</summary>
    public (double Total, double LongestWord) Measure(string text, RunProperties run)
    {
        double total = 0, word = 0, longest = 0;
        var advances = Advances.Of(run.Typeface);
        foreach (char c in text)
        {
            double advance = advances[c] * run.FontRenderingEmSize;
            if (Formatting == TextFormattingMode.Display) advance = Math.Ceiling(advance * PixelsPerDip) / PixelsPerDip;
            total += advance;
            if (char.IsWhiteSpace(c)) word = 0;
            else if (c >= Advances.Wide) word = Math.Max(advance, 0);
            else word += advance;
            longest = Math.Max(longest, word);
        }
        return (total, longest);
    }

    /// <summary>
    /// Widths of the characters of one font. Finding the file behind a typeface takes longer than formatting a line,
    /// so it happens once for the whole program and not per document or character.
    /// </summary>
    private sealed class Advances
    {
        public const char Wide = '\u2E80';

        // The printer lays out on a thread of its own.
        [ThreadStatic]
        private static Dictionary<Typeface, Advances>? s_known;

        private readonly float[] _widths = new float[Wide];
        private readonly GlyphTypeface? _glyphs;

        private Advances(Typeface typeface)
        {
            if (typeface.TryGetGlyphTypeface(out var glyphs)) _glyphs = glyphs;
        }

        public static Advances Of(Typeface typeface)
        {
            var known = s_known ??= [];
            if (!known.TryGetValue(typeface, out var found)) known[typeface] = found = new Advances(typeface);
            return found;
        }

        public float this[char c]
        {
            get
            {
                if (c >= Wide) return char.IsLowSurrogate(c) ? 0 : 1.05f;
                ref float width = ref _widths[c];
                if (width == 0) width = _glyphs is not null && _glyphs.CharacterToGlyphMap.TryGetValue(c, out ushort glyph) ? Math.Max((float)_glyphs.AdvanceWidths[glyph], float.Epsilon) : 0.6f;
                return width;
            }
        }
    }
}

/// <summary>Finds font families, preferring the ones that come with the application.</summary>
internal static class Fonts
{
    private static readonly Uri s_folder = new(Path.Combine(AppContext.BaseDirectory, "Fonts") + Path.DirectorySeparatorChar);
    private static readonly HashSet<string> s_bundled = new(StringComparer.OrdinalIgnoreCase) { "Open Sans", "DejaVu Sans Mono" };

    public static FontFamily Interface { get; } = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI, Microsoft JhengHei UI, Yu Gothic UI, Malgun Gothic");

    /// <summary>Chinese, Japanese and Korean share code points that look different, so the language of the interface decides.</summary>
    public static string[] EastAsian => CultureInfo.CurrentUICulture.Name switch
    {
        "zh-TW" or "zh-HK" or "zh-Hant" => ["Microsoft JhengHei UI", "Microsoft YaHei UI", "Yu Gothic UI", "Malgun Gothic"],
        ['j', 'a', ..] => ["Yu Gothic UI", "Meiryo UI", "Microsoft YaHei UI", "Malgun Gothic"],
        ['k', 'o', ..] => ["Malgun Gothic", "Microsoft YaHei UI", "Yu Gothic UI"],
        _ => ["Microsoft YaHei UI", "Microsoft JhengHei UI", "Yu Gothic UI", "Malgun Gothic"],
    };

    /// <summary>Where the fonts that come with a theme are, under the names that its style sheet has for them.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> s_files = new();

    private static string? Address(FontFace face) => s_files.GetOrAdd(face.File, static file =>
    {
        try
        {
            // The list of names has commas between them, so one in a path is written twice.
            return System.Windows.Media.Fonts.GetFontFamilies(new Uri(file)).FirstOrDefault() is { } family && family.Source.Contains('#', StringComparison.Ordinal)
                ? new Uri(file).AbsoluteUri.Replace(",", ",,", StringComparison.Ordinal) + family.Source[family.Source.LastIndexOf('#')..] : null;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or FileFormatException or UriFormatException) { return null; }
    });

    /// <summary>What a browser on Windows takes for names that are common in style sheets and that no font here has.</summary>
    private static string[] Installed(string name) => name.ToLowerInvariant() switch
    {
        "helvetica" or "helvetica neue" => [name, "Arial"], "times" => ["Times New Roman"], "courier" => ["Courier New"], "monaco" or "menlo" or "monospace" => [name, "Consolas"],
        "serif" => ["Georgia", "Times New Roman"], "sans-serif" => ["Segoe UI"], "system-ui" or "ui-sans-serif" or "-apple-system" or "blinkmacsystemfont" => ["Segoe UI Variable Text", "Segoe UI"],
        _ => [name],
    };

    public static FontFamily Family(string css, string fallback, bool isCode, IReadOnlyList<FontFace>? brought = null)
    {
        // Fonts for emoji have digits as well, made for something else than text. They come last.
        var names = css.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(static n => n.Trim('"', '\'')).Where(static n => !n.Contains("emoji", StringComparison.OrdinalIgnoreCase)).SelectMany(Installed).ToList();
        if (!names.Contains(fallback, StringComparer.OrdinalIgnoreCase)) names.Add(fallback);
        names.AddRange(isCode ? ["Cascadia Mono", "Consolas"] : ["Segoe UI"]);
        names.AddRange(EastAsian);
        names.AddRange(["Segoe UI Emoji", "Segoe UI Symbol"]);
        return new FontFamily(s_folder, string.Join(", ", names.SelectMany(n => brought?.Where(f => f.Name.Equals(n, StringComparison.OrdinalIgnoreCase)).Select(Address).OfType<string>().Distinct() is { } files && files.Any() ? files : [s_bundled.Contains(n) ? "./#" + n : n])));
    }
}
