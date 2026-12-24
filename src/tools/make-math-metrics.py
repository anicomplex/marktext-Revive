"""Extracts what the formula layout needs from an OpenType math font.

Usage: make-math-metrics.py latinmodern-math.otf math-metrics.bin

The layout engine runs without a font library this way, and it gives the same result on every platform.
"""
import struct
import sys

from fontTools.pens.boundsPen import BoundsPen
from fontTools.ttLib import TTFont

font = TTFont(sys.argv[1])
order = font.getGlyphOrder()
ids = {name: i for i, name in enumerate(order)}
glyphs = font.getGlyphSet()
table = font["MATH"].table
out = bytearray()


def u16(*values):
    for value in values:
        out.extend(struct.pack("<H", value & 0xFFFF))


constants = table.MathConstants
names = [
    "ScriptPercentScaleDown", "ScriptScriptPercentScaleDown", "DelimitedSubFormulaMinHeight", "DisplayOperatorMinHeight",
    "AxisHeight", "AccentBaseHeight", "SubscriptShiftDown", "SubscriptTopMax", "SubscriptBaselineDropMin",
    "SuperscriptShiftUp", "SuperscriptShiftUpCramped", "SuperscriptBottomMin", "SuperscriptBaselineDropMax",
    "SubSuperscriptGapMin", "SuperscriptBottomMaxWithSubscript", "SpaceAfterScript", "UpperLimitGapMin",
    "UpperLimitBaselineRiseMin", "LowerLimitGapMin", "LowerLimitBaselineDropMin", "StackTopShiftUp",
    "StackTopDisplayStyleShiftUp", "StackBottomShiftDown", "StackBottomDisplayStyleShiftDown", "StackGapMin",
    "StackDisplayStyleGapMin", "FractionNumeratorShiftUp", "FractionNumeratorDisplayStyleShiftUp",
    "FractionDenominatorShiftDown", "FractionDenominatorDisplayStyleShiftDown", "FractionNumeratorGapMin",
    "FractionNumDisplayStyleGapMin", "FractionRuleThickness", "FractionDenominatorGapMin",
    "FractionDenomDisplayStyleGapMin", "OverbarVerticalGap", "OverbarRuleThickness", "OverbarExtraAscender",
    "UnderbarVerticalGap", "UnderbarRuleThickness", "UnderbarExtraDescender", "RadicalVerticalGap",
    "RadicalDisplayStyleVerticalGap", "RadicalRuleThickness", "RadicalExtraAscender", "RadicalKernBeforeDegree",
    "RadicalKernAfterDegree", "RadicalDegreeBottomRaisePercent",
]
u16(len(names))
for name in names:
    value = getattr(constants, name)
    u16(value if isinstance(value, int) else value.Value)

info = table.MathGlyphInfo
italics = dict(zip(info.MathItalicsCorrectionInfo.Coverage.glyphs, info.MathItalicsCorrectionInfo.ItalicsCorrection))
accents = dict(zip(info.MathTopAccentAttachment.TopAccentCoverage.glyphs, info.MathTopAccentAttachment.TopAccentAttachment))
u16(len(order))
for name in order:
    pen = BoundsPen(glyphs)
    glyphs[name].draw(pen)
    left, bottom, right, top = pen.bounds or (0, 0, 0, 0)
    advance = font["hmtx"][name][0]
    accent = accents[name].Value if name in accents else -32768
    u16(advance, round(left), round(right), round(top), round(bottom), italics[name].Value if name in italics else 0, accent)

cmap = {code: ids[name] for code, name in font.getBestCmap().items()}
out.extend(struct.pack("<I", len(cmap)))
for code in sorted(cmap):
    out.extend(struct.pack("<IH", code, cmap[code]))

variants = table.MathVariants
u16(variants.MinConnectorOverlap)
for coverage, constructions in ((variants.VertGlyphCoverage, variants.VertGlyphConstruction), (variants.HorizGlyphCoverage, variants.HorizGlyphConstruction)):
    u16(len(coverage.glyphs))
    for name, construction in zip(coverage.glyphs, constructions):
        u16(ids[name], len(construction.MathGlyphVariantRecord))
        for record in construction.MathGlyphVariantRecord:
            u16(ids[record.VariantGlyph], record.AdvanceMeasurement)
        parts = construction.GlyphAssembly.PartRecords if construction.GlyphAssembly else []
        u16(len(parts))
        for part in parts:
            u16(ids[part.glyph], part.StartConnectorLength, part.EndConnectorLength, part.FullAdvance, part.PartFlags & 1)

with open(sys.argv[2], "wb") as file:
    file.write(out)
print(len(out), "bytes,", len(order), "glyphs")
