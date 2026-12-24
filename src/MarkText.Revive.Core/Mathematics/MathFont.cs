using System.Buffers.Binary;
using System.Collections.Frozen;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Mathematics;

internal readonly record struct GlyphMetrics(int Advance, int Left, int Right, int Top, int Bottom, int Italic, int? Accent);
internal readonly record struct GlyphPart(ushort Glyph, int StartConnector, int EndConnector, int Advance, bool IsExtender);
internal sealed record GlyphConstruction((ushort Glyph, int Size)[] Variants, GlyphPart[] Parts);

/// <summary>Metrics of Latin Modern Math, extracted by src/tools/make-math-metrics.py. One em has 1000 units.</summary>
internal static class MathFont
{
    private static readonly GlyphMetrics[] s_glyphs;
    private static readonly FrozenDictionary<int, ushort> s_map;
    private static readonly FrozenDictionary<ushort, GlyphConstruction> s_vertical, s_horizontal;
    private static readonly double[] s_constants;

    public static int MinConnectorOverlap { get; }

    static MathFont()
    {
        using var stream = InlineText.Resource("math-metrics.bin");
        byte[] data = new byte[stream.Length];
        stream.ReadExactly(data);
        int at = 0;
        s_constants = new double[Next()];
        for (int i = 0; i < s_constants.Length; i++) s_constants[i] = Signed() / 1000.0;
        s_glyphs = new GlyphMetrics[Next()];
        for (int i = 0; i < s_glyphs.Length; i++)
        {
            int advance = Next(), left = Signed(), right = Signed(), top = Signed(), bottom = Signed(), italic = Signed(), accent = Signed();
            s_glyphs[i] = new GlyphMetrics(advance, left, right, top, bottom, italic, accent == short.MinValue ? null : accent);
        }
        var map = new Dictionary<int, ushort>();
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
        at += 4;
        for (int i = 0; i < count; i++)
        {
            int code = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
            at += 4;
            map[code] = Next();
        }
        s_map = map.ToFrozenDictionary();
        MinConnectorOverlap = Next();
        s_vertical = Constructions();
        s_horizontal = Constructions();

        ushort Next()
        {
            at += 2;
            return BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at - 2));
        }

        int Signed() => (short)Next();

        FrozenDictionary<ushort, GlyphConstruction> Constructions()
        {
            var result = new Dictionary<ushort, GlyphConstruction>();
            for (int n = Next(); n > 0; n--)
            {
                ushort glyph = Next();
                var variants = new (ushort, int)[Next()];
                for (int i = 0; i < variants.Length; i++) variants[i] = (Next(), Next());
                var parts = new GlyphPart[Next()];
                for (int i = 0; i < parts.Length; i++) parts[i] = new GlyphPart(Next(), Next(), Next(), Next(), Next() == 1);
                result[glyph] = new GlyphConstruction(variants, parts);
            }
            return result.ToFrozenDictionary();
        }
    }

    public static ushort Glyph(int codepoint) => s_map.GetValueOrDefault(codepoint);
    public static GlyphMetrics Metrics(ushort glyph) => s_glyphs[glyph];
    public static GlyphConstruction? Vertical(ushort glyph) => s_vertical.GetValueOrDefault(glyph);
    public static GlyphConstruction? Horizontal(ushort glyph) => s_horizontal.GetValueOrDefault(glyph);

    /// <summary>A constant of the MATH table in em. The order is that of the extraction script.</summary>
    public static double Constant(MathConstant constant) => s_constants[(int)constant];
}

internal enum MathConstant
{
    ScriptPercentScaleDown, ScriptScriptPercentScaleDown, DelimitedSubFormulaMinHeight, DisplayOperatorMinHeight,
    AxisHeight, AccentBaseHeight, SubscriptShiftDown, SubscriptTopMax, SubscriptBaselineDropMin,
    SuperscriptShiftUp, SuperscriptShiftUpCramped, SuperscriptBottomMin, SuperscriptBaselineDropMax,
    SubSuperscriptGapMin, SuperscriptBottomMaxWithSubscript, SpaceAfterScript, UpperLimitGapMin,
    UpperLimitBaselineRiseMin, LowerLimitGapMin, LowerLimitBaselineDropMin, StackTopShiftUp,
    StackTopDisplayStyleShiftUp, StackBottomShiftDown, StackBottomDisplayStyleShiftDown, StackGapMin,
    StackDisplayStyleGapMin, FractionNumeratorShiftUp, FractionNumeratorDisplayStyleShiftUp,
    FractionDenominatorShiftDown, FractionDenominatorDisplayStyleShiftDown, FractionNumeratorGapMin,
    FractionNumDisplayStyleGapMin, FractionRuleThickness, FractionDenominatorGapMin,
    FractionDenomDisplayStyleGapMin, OverbarVerticalGap, OverbarRuleThickness, OverbarExtraAscender,
    UnderbarVerticalGap, UnderbarRuleThickness, UnderbarExtraDescender, RadicalVerticalGap,
    RadicalDisplayStyleVerticalGap, RadicalRuleThickness, RadicalExtraAscender, RadicalKernBeforeDegree,
    RadicalKernAfterDegree, RadicalDegreeBottomRaisePercent,
}
