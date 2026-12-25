using System.Collections.Frozen;
using System.Text;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Mathematics;

internal enum MathClass : byte { Ord, Op, Bin, Rel, Open, Close, Punct, Inner }

internal enum MathVariant : byte { Default, Roman, Bold, Italic, BoldItalic, Sans, SansBold, SansItalic, Mono, DoubleStruck, Script, BoldScript, Fraktur, BoldFraktur }

internal enum MathStyle : byte { Display, Text, Script, ScriptScript }

internal abstract class MathNode
{
    public MathClass Class { get; set; } = MathClass.Ord;
}

internal sealed class SymbolNode(int codepoint, MathVariant variant) : MathNode
{
    public int Codepoint { get; } = codepoint;
    public MathVariant Variant { get; } = variant;
    public bool IsLargeOperator { get; init; }
    public bool? Limits { get; set; }
    public bool IsNegated { get; init; }
}

internal sealed class ListNode(List<MathNode> items) : MathNode
{
    public List<MathNode> Items { get; } = items;
}

/// <summary>Upright names such as "sin", and the content of \text.</summary>
internal sealed class TextNode(string text, MathVariant variant) : MathNode
{
    public string Text { get; } = text;
    public MathVariant Variant { get; } = variant;
}

/// <summary>Something that behaves like a big operator, for example \operatorname* or an overbrace.</summary>
internal sealed class OperatorNode(MathNode body) : MathNode
{
    public MathNode Body { get; } = body;
    public bool? Limits { get; set; }

    /// <summary>Limits go above and below in every style.</summary>
    public bool AlwaysLimits { get; init; }
}

internal sealed class ScriptsNode(MathNode? body) : MathNode
{
    public MathNode? Body { get; } = body;
    public MathNode? Sub { get; set; }
    public MathNode? Super { get; set; }
    public int Primes { get; set; }
}

internal sealed class FractionNode(MathNode numerator, MathNode denominator) : MathNode
{
    public MathNode Numerator { get; } = numerator;
    public MathNode Denominator { get; } = denominator;
    public double? Thickness { get; init; }
    public string Left { get; init; } = "";
    public string Right { get; init; } = "";
    public MathStyle? Style { get; init; }
    public bool IsContinued { get; init; }
}

internal sealed class RadicalNode(MathNode body, MathNode? index) : MathNode
{
    public MathNode Body { get; } = body;
    public MathNode? Index { get; } = index;
}

/// <summary>\left … \middle … \right. Separators are kept as <see cref="DelimiterNode"/> items without a size.</summary>
internal sealed class FencedNode(string left, List<MathNode> items, string right) : MathNode
{
    public string Left { get; } = left;
    public List<MathNode> Items { get; } = items;
    public string Right { get; } = right;
}

internal sealed class DelimiterNode(string text, double size) : MathNode
{
    public string Text { get; } = text;

    /// <summary>Height in em, or 0 for the size of the surrounding \left and \right.</summary>
    public double Size { get; } = size;
}

internal sealed class AccentNode(MathNode body, int accent) : MathNode
{
    public MathNode Body { get; } = body;
    public int Accent { get; } = accent;
    public bool Stretches { get; init; }
    public bool IsUnder { get; init; }

    /// <summary>A brace or bracket that keeps its distance instead of an accent that sits on the letter.</summary>
    public bool IsBrace { get; init; }
}

internal sealed class LineNode(MathNode body, bool isUnder) : MathNode
{
    public MathNode Body { get; } = body;
    public bool IsUnder { get; } = isUnder;
}

/// <summary>\overset, \underset, \stackrel and arrows with labels.</summary>
internal sealed class StackNode(MathNode body, MathNode? over, MathNode? under) : MathNode
{
    public MathNode Body { get; } = body;
    public MathNode? Over { get; } = over;
    public MathNode? Under { get; } = under;
}

internal sealed class ArrowNode(int codepoint, MathNode? over, MathNode? under) : MathNode
{
    public int Codepoint { get; } = codepoint;
    public MathNode? Over { get; } = over;
    public MathNode? Under { get; } = under;
}

internal sealed class SpaceNode(double em) : MathNode
{
    public double Em { get; } = em;
}

internal sealed class RuleNode(double width, double height, double raise) : MathNode
{
    public double Width { get; } = width;
    public double Height { get; } = height;
    public double Raise { get; } = raise;
}

internal sealed class StyledNode(MathNode body) : MathNode
{
    public MathNode Body { get; } = body;
    public MathStyle? Style { get; init; }
    public string? Color { get; init; }
    public double Scale { get; init; } = 1;
}

internal enum Decoration : byte { Box, Background, Cancel, BackCancel, CrossCancel, Strike, Phantom, HorizontalPhantom, VerticalPhantom, Smash, Raise, LeftOverlap, RightOverlap, CenterOverlap }

internal sealed class DecoratedNode(MathNode body, Decoration kind) : MathNode
{
    public MathNode Body { get; } = body;
    public Decoration Kind { get; } = kind;
    public string? Color { get; init; }
    public double Amount { get; init; }
}

/// <summary>Place of an equation number, which depends on the formulas above.</summary>
internal sealed class NumberNode : MathNode
{
    public static NumberNode Next { get; } = new();

    public static MathNode Of(int number) => new TextNode($"({number})", MathVariant.Roman);
    public static MathNode Plain(int number) => new TextNode(number.ToString(System.Globalization.CultureInfo.InvariantCulture), MathVariant.Roman);
}

/// <summary>\ref and \eqref. What they show depends on the other formulas of the document.</summary>
internal sealed class ReferenceNode(string label, bool hasParentheses) : MathNode
{
    public string Label { get; } = label;
    public MathNode? Target { get; set; }

    public MathNode Shown
    {
        get
        {
            var target = Target ?? new TextNode("??", MathVariant.Roman);
            return hasParentheses ? new ListNode([new TextNode("(", MathVariant.Roman), target, new TextNode(")", MathVariant.Roman)]) : target;
        }
    }
}

internal sealed class ArrayNode : MathNode
{
    public List<List<MathNode>> Rows { get; } = [];
    public List<double> RowGaps { get; } = [];
    public string Columns { get; set; } = "";

    /// <summary>Horizontal lines before each row, and after the last one.</summary>
    public List<int> Lines { get; } = [0];

    /// <summary>
    /// What stands at the margin of each row, for the environments that number their rows. <see cref="NumberNode"/> stands
    /// for the next number of the document, null for nothing.
    /// </summary>
    public List<MathNode?>? Tags { get; init; }

    /// <summary>First label of each row, for the environments with <see cref="Tags"/>.</summary>
    public List<string?> Labels { get; } = [];
    public string Left { get; init; } = "";
    public string Right { get; init; } = "";
    public MathStyle Style { get; init; } = MathStyle.Text;
    public double ColumnGap { get; init; } = 1;
    public bool IsAligned { get; init; }
    public double RowStretch { get; init; } = 1;
    public double ExtraGap { get; init; }
    public bool HasOuterGap { get; init; }
}

internal static class MathSymbols
{
    public static FrozenDictionary<string, (int Codepoint, MathClass Class)> ByName { get; }
    public static FrozenDictionary<int, MathClass> ByCodepoint { get; }

    static MathSymbols()
    {
        var names = new Dictionary<string, (int, MathClass)>();
        var characters = new Dictionary<int, MathClass>();
        using var reader = new StreamReader(InlineText.Resource("math-symbols.txt"));
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var type = Enum.Parse<MathClass>(parts[0], true);
            for (int i = 1; i + 1 < parts.Length; i += 2)
            {
                int code = Rune.GetRuneAt(parts[i + 1], 0).Value;
                names.TryAdd(parts[i], (code, type));
                characters.TryAdd(code, type);
            }
        }
        foreach (char c in "+−∗/") characters[c] = c == '/' ? MathClass.Ord : MathClass.Bin;
        foreach (char c in "=<>:") characters[c] = MathClass.Rel;
        foreach (char c in "([{⟨⌊⌈") characters[c] = MathClass.Open;
        foreach (char c in ")]}⟩⌋⌉!?") characters[c] = MathClass.Close;
        foreach (char c in ",;") characters[c] = MathClass.Punct;
        ByName = names.ToFrozenDictionary();
        ByCodepoint = characters.ToFrozenDictionary();
    }

    private static readonly FrozenDictionary<int, int> s_negated = new Dictionary<int, int>
    {
        ['='] = 0x2260, ['∈'] = 0x2209, ['∋'] = 0x220C, ['⊂'] = 0x2284, ['⊃'] = 0x2285, ['⊆'] = 0x2288, ['⊇'] = 0x2289, ['≡'] = 0x2262, ['∼'] = 0x2241,
        ['≈'] = 0x2249, ['≅'] = 0x2247, ['<'] = 0x226E, ['>'] = 0x226F, ['≤'] = 0x2270, ['≥'] = 0x2271, ['∣'] = 0x2224, ['∥'] = 0x2226, ['∃'] = 0x2204,
        ['⊢'] = 0x22AC, ['⊨'] = 0x22AD, ['→'] = 0x219B, ['←'] = 0x219A, ['⇒'] = 0x21CF, ['⇐'] = 0x21CD, ['⇔'] = 0x21CE, ['≃'] = 0x2244,
    }.ToFrozenDictionary();

    public static int? Negate(int codepoint) => s_negated.TryGetValue(codepoint, out int negated) ? negated : null;

    /// <summary>The code point of a letter or digit in a mathematical alphabet.</summary>
    public static int Map(int c, MathVariant variant)
    {
        if (c is >= 'A' and <= 'Z') return Latin(c - 'A', variant, true);
        if (c is >= 'a' and <= 'z') return Latin(c - 'a', variant, false);
        if (c is >= '0' and <= '9')
        {
            int digits = variant switch
            {
                MathVariant.Bold or MathVariant.BoldItalic or MathVariant.BoldScript or MathVariant.BoldFraktur => 0x1D7CE,
                MathVariant.DoubleStruck => 0x1D7D8, MathVariant.Sans or MathVariant.SansItalic => 0x1D7E2, MathVariant.SansBold => 0x1D7EC, MathVariant.Mono => 0x1D7F6, _ => 0,
            };
            return digits == 0 ? c : digits + c - '0';
        }
        int greek = c is >= 0x3B1 and <= 0x3C9 ? c - 0x3B1 + 26 : c is >= 0x391 and <= 0x3A9 ? c - 0x391
            : c switch { 0x2207 => 25, 0x2202 => 51, 0x3F5 => 52, 0x3D1 => 53, 0x3F0 => 54, 0x3D5 => 55, 0x3F1 => 56, 0x3D6 => 57, _ => -1 };
        if (greek < 0) return c;
        // Upper case Greek is upright by default, as TeX sets it.
        bool isUpper = greek < 26;
        return variant switch
        {
            MathVariant.Bold => 0x1D6A8 + greek,
            MathVariant.BoldItalic => 0x1D71C + greek,
            MathVariant.Italic => 0x1D6E2 + greek,
            MathVariant.Default when !isUpper => 0x1D6E2 + greek,
            _ => c,
        };
    }

    private static int Latin(int i, MathVariant variant, bool isUpper)
    {
        int lower = isUpper ? 0 : 26;
        int special = (variant, isUpper, i) switch
        {
            (MathVariant.Default or MathVariant.Italic, false, 7) => 0x210E,
            (MathVariant.Script, true, 1) => 0x212C, (MathVariant.Script, true, 4) => 0x2130, (MathVariant.Script, true, 5) => 0x2131, (MathVariant.Script, true, 7) => 0x210B,
            (MathVariant.Script, true, 8) => 0x2110, (MathVariant.Script, true, 11) => 0x2112, (MathVariant.Script, true, 12) => 0x2133, (MathVariant.Script, true, 17) => 0x211B,
            (MathVariant.Script, false, 4) => 0x212F, (MathVariant.Script, false, 6) => 0x210A, (MathVariant.Script, false, 14) => 0x2134,
            (MathVariant.Fraktur, true, 2) => 0x212D, (MathVariant.Fraktur, true, 7) => 0x210C, (MathVariant.Fraktur, true, 8) => 0x2111, (MathVariant.Fraktur, true, 17) => 0x211C, (MathVariant.Fraktur, true, 25) => 0x2128,
            (MathVariant.DoubleStruck, true, 2) => 0x2102, (MathVariant.DoubleStruck, true, 7) => 0x210D, (MathVariant.DoubleStruck, true, 13) => 0x2115, (MathVariant.DoubleStruck, true, 15) => 0x2119,
            (MathVariant.DoubleStruck, true, 16) => 0x211A, (MathVariant.DoubleStruck, true, 17) => 0x211D, (MathVariant.DoubleStruck, true, 25) => 0x2124,
            _ => 0,
        };
        if (special != 0) return special;
        int start = variant switch
        {
            MathVariant.Roman => 0, MathVariant.Bold => 0x1D400, MathVariant.BoldItalic => 0x1D468, MathVariant.Script => 0x1D49C, MathVariant.BoldScript => 0x1D4D0,
            MathVariant.Fraktur => 0x1D504, MathVariant.DoubleStruck => 0x1D538, MathVariant.BoldFraktur => 0x1D56C, MathVariant.Sans => 0x1D5A0, MathVariant.SansBold => 0x1D5D4,
            MathVariant.SansItalic => 0x1D608, MathVariant.Mono => 0x1D670, _ => 0x1D434,
        };
        return start == 0 ? (isUpper ? 'A' : 'a') + i : start + lower + i;
    }
}
