using System.Text;

namespace MarkText.Revive.Core.Mathematics;

/// <summary>
/// Sets formulas by the rules of the TeXbook, appendix G, with the parameters of the OpenType MATH table.
/// </summary>
internal sealed class MathLayout(MathTextMeasure measure)
{
    private readonly record struct Context(MathStyle Style, bool IsCramped, double Base, string? Color)
    {
        public double Size => Base * (Style switch
        {
            MathStyle.Script => MathFont.Constant(MathConstant.ScriptPercentScaleDown) * 10,
            MathStyle.ScriptScript => MathFont.Constant(MathConstant.ScriptScriptPercentScaleDown) * 10,
            _ => 1,
        });

        public Context Cramped => this with { IsCramped = true };
        public Context Superscript => this with { Style = Style < MathStyle.Script ? MathStyle.Script : MathStyle.ScriptScript };
        public Context Subscript => Superscript with { IsCramped = true };
        public Context Numerator => this with { Style = Style == MathStyle.Display ? MathStyle.Text : Style == MathStyle.Text ? MathStyle.Script : MathStyle.ScriptScript };
        public double this[MathConstant constant] => MathFont.Constant(constant) * Size;
    }

    private const double Mu = 1 / 18.0;
    private double _fenceHeight;

    public MathBox Build(MathNode node, MathStyle style) => Layout(node, new Context(style, false, 1, null));

    private MathBox Layout(MathNode node, Context c) => node switch
    {
        SymbolNode symbol => Symbol(symbol, c),
        TextNode text => Text(text.Text, text.Variant, c),
        ReferenceNode reference => Layout(reference.Shown, c),
        ListNode list => List(list.Items, c),
        ScriptsNode scripts => Scripts(scripts, c),
        OperatorNode op => Layout(op.Body, c),
        FractionNode fraction => Fraction(fraction, c),
        RadicalNode radical => Radical(radical, c),
        FencedNode fenced => Fenced(fenced, c),
        DelimiterNode delimiter => delimiter.Text.Length == 0 ? new MathBox() : Delimiter(delimiter.Text, delimiter.Size == 0 ? _fenceHeight : delimiter.Size * c.Base, c),
        AccentNode accent => Accent(accent, c),
        LineNode line => Line(line, c),
        StackNode stack => Stack(Layout(stack.Body, c), stack.Over, stack.Under, c, 0),
        ArrowNode arrow => Arrow(arrow, c),
        SpaceNode space => new MathBox { Width = space.Em * c.Size },
        RuleNode rule => Rule(rule, c),
        StyledNode styled => Layout(styled.Body, c with { Style = styled.Style ?? c.Style, Color = styled.Color ?? c.Color, Base = styled.Scale == 1 ? c.Base : styled.Scale }),
        DecoratedNode decorated => Decorated(decorated, c),
        ArrayNode array => Array(array, c),
        _ => new MathBox(),
    };

    // ---- Characters --------------------------------------------------------------------------------------------

    private static MathBox Glyph(ushort glyph, Context c, double? scale = null)
    {
        var metrics = MathFont.Metrics(glyph);
        double size = scale ?? c.Size, em = size / 1000;
        string? color = c.Color;
        var box = MathBox.Drawing(metrics.Advance * em, Math.Max(0, metrics.Top * em), Math.Max(0, -metrics.Bottom * em), (canvas, x, y) => canvas.Glyph(glyph, x, y, size, color));
        box.Italic = metrics.Italic * em;
        box.Character = glyph;
        return box;
    }

    private MathBox Symbol(SymbolNode symbol, Context c)
    {
        int code = MathSymbols.Map(symbol.Codepoint, symbol.Variant);
        ushort glyph = MathFont.Glyph(code);
        if (glyph == 0) glyph = MathFont.Glyph(symbol.Codepoint);
        if (glyph == 0) return Text(char.ConvertFromUtf32(symbol.Codepoint), symbol.Variant, c);
        if (symbol.IsLargeOperator)
        {
            if (c.Style == MathStyle.Display && MathFont.Vertical(glyph) is { } construction)
            {
                double wanted = MathFont.Constant(MathConstant.DisplayOperatorMinHeight) * 1000;
                foreach (var (variant, size) in construction.Variants)
                {
                    glyph = variant;
                    if (size >= wanted) break;
                }
            }
            var op = Glyph(glyph, c);
            return CenterOnAxis(op, c);
        }
        var box = Glyph(glyph, c);
        if (!symbol.IsNegated) return box;
        var negated = new MathBox { Width = box.Width };
        negated.Add(box, 0, 0);
        double middle = (box.Height - box.Depth) / 2, reach = c.Size * 0.36, lean = c.Size * 0.14;
        AddLine(negated, box.Width / 2 - lean, -(middle - reach), box.Width / 2 + lean, -(middle + reach), 0.04 * c.Size, c.Color);
        return negated;
    }

    private static MathBox CenterOnAxis(MathBox box, Context c)
    {
        double shift = (box.Height - box.Depth) / 2 - c[MathConstant.AxisHeight];
        var centered = new MathBox { Width = box.Width, Italic = box.Italic };
        centered.Add(box, 0, shift);
        return centered;
    }

    private MathBox Text(string text, MathVariant variant, Context c)
    {
        var result = new MathBox();
        var missing = new StringBuilder();
        double x = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is ' ' or 0xA0)
            {
                Flush();
                x += 0.333 * c.Size;
                continue;
            }
            // The mathematical italic is not spaced for words, the text font has a real italic.
            ushort glyph = variant is MathVariant.Italic ? (ushort)0 : MathFont.Glyph(MathSymbols.Map(rune.Value, variant == MathVariant.Default ? MathVariant.Roman : variant));
            if (glyph == 0)
            {
                missing.Append(rune.ToString());
                continue;
            }
            Flush();
            var box = Glyph(glyph, c);
            result.Add(box, x, 0);
            x += box.Width;
        }
        Flush();
        result.Width = x;
        return result;

        void Flush()
        {
            if (missing.Length == 0) return;
            string run = missing.ToString();
            missing.Clear();
            bool isBold = variant is MathVariant.Bold or MathVariant.BoldItalic or MathVariant.SansBold, isItalic = variant is MathVariant.Italic or MathVariant.BoldItalic;
            var (width, height, depth) = measure(run, isBold, isItalic);
            double size = c.Size;
            string? color = c.Color;
            result.Add(MathBox.Drawing(width * size, height * size, depth * size, (canvas, left, y) => canvas.Text(run, left, y, size, isBold, isItalic, color)), x, 0);
            x += width * size;
        }
    }

    // ---- Lists -------------------------------------------------------------------------------------------------

    private static MathClass ClassOf(MathNode node) => node is StyledNode { Class: MathClass.Ord, Body: ListNode { Items: [var only] } } ? ClassOf(only) : node.Class;

    /// <summary>Space between two atoms in mu, negative if it disappears in scripts. Rows are left atoms.</summary>
    private static readonly int[,] s_spacing =
    {
        // Ord Op Bin Rel Open Close Punct Inner
        { 0, 3, -4, -5, 0, 0, 0, -3 },
        { 3, 3, 0, -5, 0, 0, 0, -3 },
        { -4, -4, 0, 0, -4, 0, 0, -4 },
        { -5, -5, 0, 0, -5, 0, 0, -5 },
        { 0, 0, 0, 0, 0, 0, 0, 0 },
        { 0, 3, -4, -5, 0, 0, 0, -3 },
        { -3, -3, 0, -3, -3, -3, -3, -3 },
        { -3, 3, -4, -5, -3, 0, -3, -3 },
    };

    private MathBox List(List<MathNode> items, Context c)
    {
        if (items.Count == 1) return Layout(items[0], c);
        Span<MathClass> classes = items.Count <= 256 ? stackalloc MathClass[items.Count] : new MathClass[items.Count];
        int previous = -1;
        for (int i = 0; i < items.Count; i++)
        {
            classes[i] = ClassOf(items[i]);
            if (items[i] is SpaceNode) continue;
            if (classes[i] == MathClass.Bin && (previous < 0 || classes[previous] is MathClass.Bin or MathClass.Op or MathClass.Rel or MathClass.Open or MathClass.Punct)) classes[i] = MathClass.Ord;
            else if (previous >= 0 && classes[previous] == MathClass.Bin && classes[i] is MathClass.Rel or MathClass.Close or MathClass.Punct) classes[previous] = MathClass.Ord;
            previous = i;
        }
        if (previous >= 0 && classes[previous] == MathClass.Bin) classes[previous] = MathClass.Ord;

        var row = new MathBox();
        double x = 0, italic = 0;
        previous = -1;
        for (int i = 0; i < items.Count; i++)
        {
            var box = Layout(items[i], c);
            if (items[i] is not SpaceNode)
            {
                if (previous >= 0)
                {
                    int space = s_spacing[(int)classes[previous], (int)classes[i]];
                    if (space > 0 || c.Style < MathStyle.Script) x += Math.Abs(space) * Mu * c.Size;
                }
                // Slanted letters fit to each other, before anything upright the slant needs room.
                if (box.Italic == 0) x += italic;
                previous = i;
                italic = box.Character is null ? 0 : box.Italic;
            }
            row.Add(box, x, 0);
            x += box.Width;
        }
        row.Width = x + italic;
        return row;
    }

    // ---- Scripts -----------------------------------------------------------------------------------------------

    private MathBox Scripts(ScriptsNode node, Context c)
    {
        var body = node.Body is null ? new MathBox() : Layout(node.Body, c);
        bool? limits = node.Body switch { SymbolNode { IsLargeOperator: true } s => s.Limits ?? c.Style == MathStyle.Display, OperatorNode op => op.AlwaysLimits || (op.Limits ?? c.Style == MathStyle.Display), _ => false };
        if (limits == true && node.Primes == 0) return Stack(body, node.Super, node.Sub, c, body.Italic);

        var super = Superscript(node, c);
        var sub = node.Sub is null ? null : Layout(node.Sub, c.Subscript);
        bool isCharacter = body.Character is not null;
        double up = 0, down = 0;
        if (super is not null)
        {
            up = c[c.IsCramped ? MathConstant.SuperscriptShiftUpCramped : MathConstant.SuperscriptShiftUp];
            if (!isCharacter) up = Math.Max(up, body.Height - c[MathConstant.SuperscriptBaselineDropMax]);
            up = Math.Max(up, super.Depth + c[MathConstant.SuperscriptBottomMin]);
        }
        if (sub is not null)
        {
            down = c[MathConstant.SubscriptShiftDown];
            if (!isCharacter) down = Math.Max(down, body.Depth + c[MathConstant.SubscriptBaselineDropMin]);
            down = Math.Max(down, sub.Height - c[MathConstant.SubscriptTopMax]);
        }
        if (super is not null && sub is not null)
        {
            double missing = c[MathConstant.SubSuperscriptGapMin] - (up - super.Depth - (sub.Height - down));
            if (missing > 0)
            {
                double raise = Math.Clamp(c[MathConstant.SuperscriptBottomMaxWithSubscript] - (up - super.Depth), 0, missing);
                up += raise;
                down += missing - raise;
            }
        }
        var result = new MathBox();
        result.Add(body, 0, 0);
        double width = body.Width;
        // The width of an integral already contains its slant.
        bool isLarge = node.Body is SymbolNode { IsLargeOperator: true };
        if (super is not null)
        {
            double left = body.Width + (isLarge ? 0 : body.Italic);
            result.Add(super, left, -up);
            width = Math.Max(width, left + super.Width);
        }
        if (sub is not null)
        {
            double left = body.Width - (isLarge ? body.Italic : 0);
            result.Add(sub, left, down);
            width = Math.Max(width, left + sub.Width);
        }
        result.Width = width + c[MathConstant.SpaceAfterScript];
        return result;
    }

    private MathBox? Superscript(ScriptsNode node, Context c)
    {
        if (node.Primes == 0) return node.Super is null ? null : Layout(node.Super, c.Superscript);
        var row = new MathBox();
        double x = 0;
        ushort glyph = MathFont.Glyph('′');
        for (int i = 0; i < node.Primes; i++)
        {
            // The prime of the font is already raised, as a character of the line would be.
            var prime = Glyph(glyph, c);
            row.Add(prime, x, c[MathConstant.SuperscriptShiftUp]);
            x += prime.Width * 0.8;
        }
        if (node.Super is not null)
        {
            var super = Layout(node.Super, c.Superscript);
            row.Add(super, x, 0);
            x += super.Width;
        }
        row.Width = x;
        row.Depth = 0;
        return row;
    }

    /// <summary>Puts labels above and below something, as for the limits of a sum.</summary>
    private MathBox Stack(MathBox body, MathNode? over, MathNode? under, Context c, double slant)
    {
        var top = over is null ? null : Layout(over, c.Superscript);
        var bottom = under is null ? null : Layout(under, c.Subscript);
        double width = Math.Max(body.Width, Math.Max(top?.Width ?? 0, bottom?.Width ?? 0));
        var result = new MathBox { Width = width };
        result.Add(body, (width - body.Width) / 2, 0);
        if (top is not null) result.Add(top, (width - top.Width + slant) / 2, -(body.Height + Math.Max(c[MathConstant.UpperLimitGapMin] + top.Depth, c[MathConstant.UpperLimitBaselineRiseMin])));
        if (bottom is not null) result.Add(bottom, (width - bottom.Width - slant) / 2, body.Depth + Math.Max(c[MathConstant.LowerLimitGapMin] + bottom.Height, c[MathConstant.LowerLimitBaselineDropMin]));
        return result;
    }

    // ---- Fractions and roots -----------------------------------------------------------------------------------

    private MathBox Fraction(FractionNode node, Context c)
    {
        if (node.Style is { } style) c = c with { Style = style };
        bool isDisplay = c.Style == MathStyle.Display;
        var inner = node.IsContinued ? c : c.Numerator;
        MathBox top = Layout(node.Numerator, inner), bottom = Layout(node.Denominator, inner with { IsCramped = true });
        double thickness = node.Thickness is { } given ? given * c.Size : c[MathConstant.FractionRuleThickness], up, down;
        double axis = c[MathConstant.AxisHeight];
        if (thickness > 0)
        {
            up = c[isDisplay ? MathConstant.FractionNumeratorDisplayStyleShiftUp : MathConstant.FractionNumeratorShiftUp];
            down = c[isDisplay ? MathConstant.FractionDenominatorDisplayStyleShiftDown : MathConstant.FractionDenominatorShiftDown];
            up = Math.Max(up, axis + thickness / 2 + c[isDisplay ? MathConstant.FractionNumDisplayStyleGapMin : MathConstant.FractionNumeratorGapMin] + top.Depth);
            down = Math.Max(down, thickness / 2 - axis + c[isDisplay ? MathConstant.FractionDenomDisplayStyleGapMin : MathConstant.FractionDenominatorGapMin] + bottom.Height);
        }
        else
        {
            up = c[isDisplay ? MathConstant.StackTopDisplayStyleShiftUp : MathConstant.StackTopShiftUp];
            down = c[isDisplay ? MathConstant.StackBottomDisplayStyleShiftDown : MathConstant.StackBottomShiftDown];
            double missing = c[isDisplay ? MathConstant.StackDisplayStyleGapMin : MathConstant.StackGapMin] - (up - top.Depth - (bottom.Height - down));
            if (missing > 0) (up, down) = (up + missing / 2, down + missing / 2);
        }
        double width = Math.Max(top.Width, bottom.Width), margin = node.Left.Length + node.Right.Length > 0 ? 0 : 0.12 * c.Base;
        var fraction = new MathBox { Width = width + margin * 2 };
        fraction.Add(top, margin + (width - top.Width) / 2, -up);
        fraction.Add(bottom, margin + (width - bottom.Width) / 2, down);
        if (thickness > 0) AddRectangle(fraction, margin, -axis - thickness / 2, width, thickness, c.Color);
        return node.Left.Length + node.Right.Length == 0 ? fraction : Surround(fraction, node.Left, node.Right, c);
    }

    private MathBox Radical(RadicalNode node, Context c)
    {
        var body = Layout(node.Body, c.Cramped);
        double thickness = c[MathConstant.RadicalRuleThickness], gap = c[c.Style == MathStyle.Display ? MathConstant.RadicalDisplayStyleVerticalGap : MathConstant.RadicalVerticalGap];
        // Bodies without height still get a sign of the usual size.
        double inside = Math.Max(body.Height + body.Depth, 0.5 * c.Size);
        var sign = Stretch(MathFont.Glyph('√'), inside + gap + thickness, true, c);
        double signHeight = sign.Height + sign.Depth;
        double extra = Math.Max(0, signHeight - (inside + gap + thickness)) / 2;
        gap += extra;
        double top = body.Height + gap + thickness;
        var result = new MathBox();
        double x = 0;
        if (node.Index is not null)
        {
            var index = Layout(node.Index, c with { Style = MathStyle.ScriptScript });
            double raise = MathFont.Constant(MathConstant.RadicalDegreeBottomRaisePercent) * 10 * signHeight - (signHeight - top);
            x = Math.Max(0, c[MathConstant.RadicalKernBeforeDegree] + index.Width + c[MathConstant.RadicalKernAfterDegree]);
            result.Add(index, Math.Max(0, x - index.Width - c[MathConstant.RadicalKernAfterDegree]), -raise);
        }
        result.Add(sign, x, sign.Height - top);
        x += sign.Width;
        result.Add(body, x, 0);
        AddRectangle(result, x - 0.002, -top, body.Width + 0.002, thickness, c.Color);
        result.Width = x + body.Width;
        result.Height = Math.Max(result.Height, top + c[MathConstant.RadicalExtraAscender]);
        return result;
    }

    // ---- Delimiters --------------------------------------------------------------------------------------------

    private MathBox Fenced(FencedNode node, Context c)
    {
        var content = List([.. node.Items.Select(static i => i is DelimiterNode { Size: 0 } ? new ListNode([]) : i)], c);
        double height = FenceHeight(content, c);
        if (node.Items.Exists(static i => i is DelimiterNode { Size: 0 }))
        {
            double outer = _fenceHeight;
            _fenceHeight = height;
            content = List(node.Items, c);
            _fenceHeight = outer;
        }
        return Surround(content, node.Left, node.Right, c, height);
    }

    private static double FenceHeight(MathBox content, Context c)
    {
        double axis = c[MathConstant.AxisHeight], full = Math.Max(content.Height - axis, content.Depth + axis) * 2;
        return Math.Max(full * 0.901, full - 0.5 * c.Base);
    }

    private MathBox Surround(MathBox content, string left, string right, Context c, double? height = null)
    {
        double wanted = height ?? FenceHeight(content, c), nothing = 0.12 * c.Base;
        var result = new MathBox();
        double x = nothing;
        if (left.Length > 0)
        {
            var open = Delimiter(left, wanted, c);
            result.Add(open, 0, 0);
            x = open.Width;
        }
        result.Add(content, x, 0);
        x += content.Width;
        if (right.Length > 0)
        {
            var close = Delimiter(right, wanted, c);
            result.Add(close, x, 0);
            x += close.Width;
        }
        else x += nothing;
        result.Width = x;
        return result;
    }

    private MathBox Delimiter(string text, double height, Context c)
    {
        ushort glyph = MathFont.Glyph(char.ConvertToUtf32(text, 0));
        return glyph == 0 ? Text(text, MathVariant.Roman, c) : CenterOnAxis(Stretch(glyph, height, true, c), c);
    }

    /// <summary>A glyph of at least the given size, from the larger variants or put together from parts.</summary>
    private static MathBox Stretch(ushort glyph, double size, bool isVertical, Context c, bool takeSmaller = false)
    {
        double em = c.Size / 1000;
        if ((isVertical ? MathFont.Vertical(glyph) : MathFont.Horizontal(glyph)) is not { } construction) return Glyph(glyph, c);
        ushort best = glyph;
        foreach (var (variant, advance) in construction.Variants)
        {
            if (takeSmaller && advance * em > size && best != glyph) break;
            best = variant;
            if (!takeSmaller && advance * em >= size) return Glyph(variant, c);
        }
        if (construction.Parts.Length == 0 || takeSmaller) return Glyph(best, c);

        double overlap = MathFont.MinConnectorOverlap, wanted = size / em;
        int repeats = 0;
        while (Length(repeats, overlap) < wanted && repeats < 2000 && construction.Parts.Any(static p => p.IsExtender)) repeats++;
        var parts = new List<GlyphPart>();
        foreach (var part in construction.Parts)
            for (int i = part.IsExtender ? repeats : 1; i > 0; i--) parts.Add(part);
        // The parts may overlap more than they must, which gives the exact size.
        double most = double.MaxValue;
        for (int i = 1; i < parts.Count; i++) most = Math.Min(most, Math.Min(parts[i - 1].EndConnector, parts[i].StartConnector));
        if (parts.Count > 1) overlap = Math.Clamp(overlap + (Length(repeats, overlap) - wanted) / (parts.Count - 1), overlap, Math.Max(overlap, most));

        var result = new MathBox();
        double position = 0, breadth = 0;
        foreach (var part in parts)
        {
            var box = Glyph(part.Glyph, c);
            var metrics = MathFont.Metrics(part.Glyph);
            if (isVertical) result.Add(box, 0, -position * em + metrics.Bottom * em);
            else result.Add(box, (position - metrics.Left) * em, 0);
            breadth = Math.Max(breadth, box.Width);
            position += part.Advance - overlap;
        }
        double total = (position + overlap) * em;
        if (isVertical) (result.Width, result.Height, result.Depth) = (breadth, total, 0);
        else result.Width = total;
        return result;

        double Length(int count, double shared)
        {
            double sum = 0;
            int number = 0;
            foreach (var part in construction.Parts)
            {
                int times = part.IsExtender ? count : 1;
                sum += part.Advance * times;
                number += times;
            }
            return sum - shared * Math.Max(0, number - 1);
        }
    }

    // ---- Accents and lines -------------------------------------------------------------------------------------

    private MathBox Accent(AccentNode node, Context c)
    {
        var body = Layout(node.Body, c.Cramped);
        ushort glyph = MathFont.Glyph(node.Accent);
        if (glyph == 0) return body;
        var result = new MathBox { Width = body.Width, Italic = body.Italic };
        result.Add(body, 0, 0);
        if (node.IsBrace)
        {
            var brace = Stretch(glyph, Math.Max(body.Width, 0.5 * c.Size), false, c);
            var (top, bottom) = Extent(brace);
            double gap = 0.1 * c.Size, x = (body.Width - brace.Width) / 2;
            result.Add(brace, x, node.IsUnder ? body.Depth + gap + top : -(body.Height + gap) + bottom);
            return result;
        }
        var accent = node.Stretches ? Stretch(glyph, body.Width, false, c, true) : Glyph(glyph, c);
        var metrics = MathFont.Metrics(accent.Character ?? glyph);
        double em = c.Size / 1000, attachment = (metrics.Accent ?? (metrics.Left + metrics.Right) / 2.0) * em;
        double target = body.Character is { } character && MathFont.Metrics(character).Accent is { } own ? own * em : (body.Width + body.Italic) / 2;
        if (node.IsUnder) result.Add(accent, target - attachment, body.Depth + 0.1 * c.Size + metrics.Top * em);
        else
        {
            result.Add(accent, target - attachment, -(body.Height - Math.Min(body.Height, c[MathConstant.AccentBaseHeight])));
            // Accents hang over their own baseline, so nothing of them reaches below it.
            result.Depth = body.Depth;
        }
        return result;
    }

    /// <summary>Real top and bottom of a horizontal glyph or assembly relative to its baseline.</summary>
    private static (double Top, double Bottom) Extent(MathBox box)
    {
        var bounds = new BoundsCanvas();
        box.Draw(bounds);
        return bounds.HasContent ? (bounds.Top, bounds.Bottom) : (box.Height, -box.Depth);
    }

    private sealed class BoundsCanvas : IMathCanvas
    {
        public double Top { get; private set; } = double.MinValue;
        public double Bottom { get; private set; } = double.MaxValue;
        public bool HasContent => Top > double.MinValue;

        public void Glyph(ushort glyph, double x, double y, double size, string? color)
        {
            var metrics = MathFont.Metrics(glyph);
            Top = Math.Max(Top, metrics.Top * size / 1000 - y);
            Bottom = Math.Min(Bottom, metrics.Bottom * size / 1000 - y);
        }

        public void Text(string text, double x, double y, double size, bool isBold, bool isItalic, string? color) { }
        public void Rectangle(double x, double y, double width, double height, string? color) { }
        public void Line(double x1, double y1, double x2, double y2, double thickness, string? color) { }
    }

    private MathBox Line(LineNode node, Context c)
    {
        var body = Layout(node.Body, node.IsUnder ? c : c.Cramped);
        var result = new MathBox { Width = body.Width };
        result.Add(body, 0, 0);
        double gap = c[node.IsUnder ? MathConstant.UnderbarVerticalGap : MathConstant.OverbarVerticalGap], thickness = c[MathConstant.OverbarRuleThickness];
        AddRectangle(result, 0, node.IsUnder ? body.Depth + gap : -body.Height - gap - thickness, body.Width, thickness, c.Color);
        if (node.IsUnder) result.Depth += c[MathConstant.UnderbarExtraDescender];
        else result.Height += c[MathConstant.OverbarExtraAscender];
        return result;
    }

    private MathBox Arrow(ArrowNode node, Context c)
    {
        MathBox? over = node.Over is null ? null : Layout(node.Over, c.Superscript), under = node.Under is null ? null : Layout(node.Under, c.Subscript);
        double width = Math.Max(1.6 * c.Size, Math.Max(over?.Width ?? 0, under?.Width ?? 0) + 0.8 * c.Size);
        var arrow = Stretch(MathFont.Glyph(node.Codepoint), width, false, c);
        var (top, bottom) = Extent(arrow);
        width = Math.Max(width, arrow.Width);
        var result = new MathBox { Width = width };
        result.Add(arrow, (width - arrow.Width) / 2, 0);
        double gap = c[MathConstant.UpperLimitGapMin] * 0.8;
        if (over is not null) result.Add(over, (width - over.Width) / 2, -(top + gap + over.Depth));
        if (under is not null) result.Add(under, (width - under.Width) / 2, -bottom + gap + under.Height);
        return result;
    }

    private static MathBox Rule(RuleNode node, Context c)
    {
        double width = Math.Max(0, node.Width * c.Size), height = node.Height * c.Size, raise = node.Raise * c.Size;
        var result = new MathBox { Width = width };
        if (height > 0) AddRectangle(result, 0, -raise - height, width, height, c.Color);
        return result;
    }

    private static void AddRectangle(MathBox target, double x, double y, double width, double height, string? color) =>
        target.Add(MathBox.Drawing(width, height, 0, (canvas, left, top) => canvas.Rectangle(left, top - height, width, height, color)), x, y + height);

    private static void AddLine(MathBox target, double x1, double y1, double x2, double y2, double thickness, string? color) =>
        target.Add(MathBox.Drawing(0, 0, 0, (canvas, x, y) => canvas.Line(x + x1, y + y1, x + x2, y + y2, thickness, color)), 0, 0);

    private MathBox Decorated(DecoratedNode node, Context c)
    {
        var body = Layout(node.Body, c);
        var result = new MathBox { Width = body.Width, Italic = body.Italic };
        double thickness = 0.046 * c.Size;
        switch (node.Kind)
        {
            case Decoration.Box or Decoration.Background:
                double padding = 0.3 * c.Base, line = 0.04 * c.Base, width = body.Width + padding * 2, height = body.Height + body.Depth + padding * 2, top = -body.Height - padding;
                var framed = new MathBox { Width = width };
                if (node.Kind == Decoration.Background) AddRectangle(framed, 0, top, width, height, node.Color);
                framed.Add(body, padding, 0);
                if (node.Kind == Decoration.Background) return framed;
                string? color = node.Color ?? c.Color;
                AddRectangle(framed, 0, top, width, line, color);
                AddRectangle(framed, 0, top + height - line, width, line, color);
                AddRectangle(framed, 0, top, line, height, color);
                AddRectangle(framed, width - line, top, line, height, color);
                return framed;
            case Decoration.Cancel or Decoration.BackCancel or Decoration.CrossCancel:
                result.Add(body, 0, 0);
                double left = -0.1 * c.Size, right = body.Width + 0.1 * c.Size, high = -body.Height - 0.08 * c.Size, low = body.Depth + 0.08 * c.Size;
                if (node.Kind != Decoration.BackCancel) AddLine(result, left, low, right, high, thickness, c.Color);
                if (node.Kind != Decoration.Cancel) AddLine(result, left, high, right, low, thickness, c.Color);
                return result;
            case Decoration.Strike:
                result.Add(body, 0, 0);
                AddRectangle(result, 0, -c[MathConstant.AxisHeight], body.Width, thickness, c.Color);
                return result;
            case Decoration.Phantom:
                (result.Height, result.Depth) = (body.Height, body.Depth);
                return result;
            case Decoration.HorizontalPhantom: return result;
            case Decoration.VerticalPhantom:
                (result.Width, result.Height, result.Depth) = (0, body.Height, body.Depth);
                return result;
            case Decoration.Smash:
                result.Add(body, 0, 0);
                (result.Height, result.Depth) = (0, 0);
                return result;
            case Decoration.Raise:
                result.Add(body, 0, -node.Amount * c.Size);
                return result;
            default:
                result.Add(body, node.Kind == Decoration.LeftOverlap ? -body.Width : node.Kind == Decoration.CenterOverlap ? -body.Width / 2 : 0, 0);
                result.Width = 0;
                return result;
        }
    }

    // ---- Tables ------------------------------------------------------------------------------------------------

    private readonly Dictionary<ArrayNode, double[]> _baselines = [];

    /// <summary>Where the rows of a table with tags stand, measured downwards from the baseline of the formula.</summary>
    public double[] BaselinesOf(ArrayNode array) => _baselines[array];

    private MathBox Array(ArrayNode node, Context c)
    {
        var inner = c with { Style = node.Style > c.Style || node.IsAligned || node.Style == MathStyle.Display ? node.Style : c.Style, IsCramped = false };
        if (c.Style >= MathStyle.Script) inner = inner with { Style = c.Style };
        double size = node.Style == MathStyle.Script ? inner.Size / 0.7 : inner.Size, baseline = 1.2 * node.RowStretch * size;
        int columns = node.Rows.Count == 0 ? 0 : node.Rows.Max(static r => r.Count);
        var cells = new MathBox[node.Rows.Count, columns];
        var widths = new double[columns];
        for (int r = 0; r < node.Rows.Count; r++)
            for (int i = 0; i < node.Rows[r].Count; i++)
            {
                var cell = node.Rows[r][i];
                // The relation at the start of an aligned column keeps its distance to the column before.
                if (node.IsAligned && i % 2 == 1 && cell is ListNode list) cell = new ListNode([new ListNode([]), .. list.Items]);
                var box = cells[r, i] = Layout(cell, inner);
                widths[i] = Math.Max(widths[i], box.Width);
            }

        // Columns with the lines between them.
        var alignments = new List<char>();
        var lines = new List<int> { 0 };
        for (int i = 0; i < node.Columns.Length; i++)
        {
            char ch = node.Columns[i];
            if (ch is 'l' or 'c' or 'r')
            {
                alignments.Add(ch);
                lines.Add(0);
            }
            else if (ch is '|' or ':') lines[^1]++;
            else if (ch is '@' or '!' or 'p' or '>' or '<')
            {
                int close = node.Columns.IndexOf('}', i);
                if (close < 0) break;
                if (ch == 'p')
                {
                    alignments.Add('l');
                    lines.Add(0);
                }
                i = close;
            }
        }
        double gap = node.ColumnGap * size, outer = node.HasOuterGap && node.Columns.Contains('|') ? gap / 2 : 0, thickness = 0.04 * size;
        var lefts = new double[columns];
        double x = outer;
        for (int i = 0; i < columns; i++)
        {
            if (i > 0) x += node.IsAligned && i % 2 == 1 ? 0 : gap;
            lefts[i] = x;
            x += widths[i];
        }
        double width = x + outer;

        var tops = new double[node.Rows.Count];
        var bottoms = new double[node.Rows.Count];
        var baselines = new double[node.Rows.Count];
        double y = 0;
        for (int r = 0; r < node.Rows.Count; r++)
        {
            double height = baseline * 0.7, depth = baseline * 0.3;
            for (int i = 0; i < columns; i++)
                if (cells[r, i] is { } box) (height, depth) = (Math.Max(height, box.Height + (node.IsAligned ? 0.05 * size : 0)), Math.Max(depth, box.Depth));
            tops[r] = y;
            baselines[r] = y + height;
            y += height + depth + (r + 1 < node.Rows.Count ? Math.Max(0, node.RowGaps[r] * size) + node.ExtraGap * size : 0);
            bottoms[r] = y;
        }
        double shift = -y / 2 - c[MathConstant.AxisHeight];
        if (node.Tags is not null) _baselines[node] = [.. baselines.Select(b => b + shift)];
        var result = new MathBox { Width = width };
        for (int r = 0; r < node.Rows.Count; r++)
            for (int i = 0; i < columns; i++)
            {
                if (cells[r, i] is not { } box) continue;
                char alignment = node.IsAligned ? i % 2 == 0 ? 'r' : 'l' : i < alignments.Count ? alignments[i] : alignments.Count == 1 ? alignments[0] : 'c';
                double free = widths[i] - box.Width;
                result.Add(box, lefts[i] + (alignment == 'l' ? 0 : alignment == 'r' ? free : free / 2), baselines[r] + shift);
            }
        for (int r = 0; r < node.Lines.Count; r++)
            for (int n = 0; n < node.Lines[r]; n++) AddRectangle(result, 0, (r == 0 ? 0 : bottoms[Math.Min(r, bottoms.Length) - 1]) + shift - thickness / 2 + n * 0.2 * size, width, thickness, c.Color);
        for (int i = 0; i < lines.Count && columns > 0; i++)
            for (int n = 0; n < lines[i]; n++)
            {
                double at = i == 0 ? 0 : i >= columns ? width - thickness : lefts[i] - gap / 2;
                AddRectangle(result, at + (i == 0 ? n : -n) * 0.2 * size, shift, thickness, y, c.Color);
            }
        (result.Height, result.Depth) = (Math.Max(result.Height, -shift), Math.Max(result.Depth, y + shift));
        return node.Left.Length + node.Right.Length == 0 ? result : Surround(result, node.Left, node.Right, c);
    }
}
