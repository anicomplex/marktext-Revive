using System.Globalization;
using System.Text;

namespace MarkText.Revive.Core.Mathematics;

/// <summary>Writes formulas as MathML Core, for HTML export and for pasting into other programs.</summary>
internal static class MathMLWriter
{
    /// <summary>Where the link of a reference leads.</summary>
    public static string IdOf(string label) => "eq-" + string.Join('-', label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static string Write(MathNode node, MathNode? tag, string? label, bool isDisplay, int firstNumber = 1)
    {
        var w = new StringBuilder("<math xmlns=\"http://www.w3.org/1998/Math/MathML\"");
        if (label is not null) w.Append($" id=\"{Attribute(IdOf(label))}\"");
        w.Append(isDisplay ? " display=\"block\">" : ">");
        if (tag is not null)
        {
            w.Append("<mtable style=\"width:100%\"><mtr><mtd style=\"width:50%\"></mtd><mtd>");
            Node(w, node);
            w.Append("</mtd><mtd style=\"width:50%;text-align:right\">");
            Node(w, tag is NumberNode ? NumberNode.Of(firstNumber) : tag);
            w.Append("</mtd></mtr></mtable>");
        }
        else if (Formula.Numbered(node).Any())
        {
            w.Append("<mrow>");
            foreach (var part in node is ListNode list ? list.Items : [node])
            {
                if (part is ArrayNode { Tags: { } tags } array) Array(w, array, [.. tags.Select(t => t is NumberNode ? NumberNode.Of(firstNumber++) : t)]);
                else Node(w, part);
            }
            w.Append("</mrow>");
        }
        else Node(w, node);
        return w.Append("</math>").ToString();
    }

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Escape(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);
    private static string Attribute(string text) => Escape(text).Replace("\"", "&quot;", StringComparison.Ordinal);

    /// <summary>Colours end up in a style attribute, so nothing but a colour may pass.</summary>
    private static string Color(string? color) => color is not null && color.All(static c => char.IsAsciiLetterOrDigit(c) || c is '#' or '(' or ')' or ',' or '.' or '%' or ' ') ? color : "inherit";

    private static void Node(StringBuilder w, MathNode? node)
    {
        switch (node)
        {
            case null:
                w.Append("<mrow></mrow>");
                break;
            case SymbolNode symbol:
                Symbol(w, symbol);
                break;
            case ReferenceNode reference:
                Node(w, reference.Shown);
                break;
            case TextNode text:
                string style = text.Variant switch { MathVariant.Bold => " style=\"font-weight:bold\"", MathVariant.Italic => " style=\"font-style:italic\"", MathVariant.Mono => " style=\"font-family:monospace\"", MathVariant.Sans => " style=\"font-family:sans-serif\"", _ => "" };
                w.Append("<mtext").Append(style).Append('>').Append(Escape(text.Text.Replace(' ', '\u00A0'))).Append("</mtext>");
                break;
            case ListNode list:
                w.Append("<mrow>");
                foreach (var item in list.Items) Node(w, item);
                w.Append("</mrow>");
                break;
            case OperatorNode { Body: TextNode name }:
                w.Append("<mi mathvariant=\"normal\">").Append(Escape(name.Text)).Append("</mi>");
                break;
            case OperatorNode op:
                Node(w, op.Body);
                break;
            case ScriptsNode scripts:
                Scripts(w, scripts);
                break;
            case FractionNode fraction:
                bool isFenced = fraction.Left.Length + fraction.Right.Length > 0;
                if (isFenced) w.Append("<mrow>");
                Fence(w, fraction.Left);
                w.Append("<mfrac");
                if (fraction.Thickness is { } thickness) w.Append($" linethickness=\"{Number(thickness)}em\"");
                if (fraction.Style is { } fractionStyle) w.Append(fractionStyle == MathStyle.Display ? " displaystyle=\"true\"" : " displaystyle=\"false\"");
                w.Append('>');
                Node(w, fraction.Numerator);
                Node(w, fraction.Denominator);
                w.Append("</mfrac>");
                Fence(w, fraction.Right);
                if (isFenced) w.Append("</mrow>");
                break;
            case RadicalNode radical:
                w.Append(radical.Index is null ? "<msqrt>" : "<mroot>");
                Node(w, radical.Body);
                if (radical.Index is not null) Node(w, radical.Index);
                w.Append(radical.Index is null ? "</msqrt>" : "</mroot>");
                break;
            case FencedNode fenced:
                w.Append("<mrow>");
                Fence(w, fenced.Left);
                foreach (var item in fenced.Items)
                    if (item is DelimiterNode { Size: 0 } middle) Fence(w, middle.Text);
                    else Node(w, item);
                Fence(w, fenced.Right);
                w.Append("</mrow>");
                break;
            case DelimiterNode delimiter:
                w.Append($"<mo stretchy=\"true\" symmetric=\"true\" minsize=\"{Number(delimiter.Size)}em\" maxsize=\"{Number(delimiter.Size)}em\">").Append(Escape(delimiter.Text)).Append("</mo>");
                break;
            case AccentNode accent:
                string tag = accent.IsUnder ? "munder" : "mover";
                w.Append('<').Append(tag).Append(accent.IsBrace ? ">" : accent.IsUnder ? " accentunder=\"true\">" : " accent=\"true\">");
                Node(w, accent.Body);
                w.Append("<mo stretchy=\"").Append(accent.Stretches ? "true" : "false").Append("\">").Append(Spacing(accent.Accent)).Append("</mo></").Append(tag).Append('>');
                break;
            case LineNode line:
                w.Append(line.IsUnder ? "<munder>" : "<mover>");
                Node(w, line.Body);
                w.Append("<mo stretchy=\"true\">").Append(line.IsUnder ? "_" : "‾").Append(line.IsUnder ? "</mo></munder>" : "</mo></mover>");
                break;
            case StackNode stack:
                UnderOver(w, () => Node(w, stack.Body), stack.Under, stack.Over);
                break;
            case ArrowNode arrow:
                UnderOver(w, () => w.Append("<mo stretchy=\"true\">").Append(char.ConvertFromUtf32(arrow.Codepoint)).Append("</mo>"), arrow.Under, arrow.Over);
                break;
            case SpaceNode space:
                w.Append($"<mspace width=\"{Number(space.Em)}em\"></mspace>");
                break;
            case RuleNode rule:
                w.Append($"<mspace style=\"background:currentColor\" width=\"{Number(rule.Width)}em\" height=\"{Number(rule.Height)}em\"></mspace>");
                break;
            case StyledNode styled:
                w.Append("<mstyle");
                if (styled.Style is { } s) w.Append(s == MathStyle.Display ? " displaystyle=\"true\" scriptlevel=\"0\"" : $" displaystyle=\"false\" scriptlevel=\"{(int)s - 1}\"");
                if (styled.Color is not null || styled.Scale != 1) w.Append(" style=\"").Append(styled.Color is null ? "" : $"color:{Color(styled.Color)};").Append(styled.Scale == 1 ? "" : $"font-size:{Number(styled.Scale)}em").Append('"');
                w.Append('>');
                Node(w, styled.Body);
                w.Append("</mstyle>");
                break;
            case DecoratedNode decorated:
                Decorated(w, decorated);
                break;
            case ArrayNode array:
                Array(w, array);
                break;
        }
    }

    private static string Spacing(int accent) => accent switch
    {
        0x302 => "^", 0x30C => "ˇ", 0x303 => "~", 0x301 => "´", 0x300 => "`", 0x307 => "˙", 0x308 => "¨", 0x306 => "˘", 0x304 => "¯", 0x20D7 => "→", 0x30A => "˚", _ => char.ConvertFromUtf32(accent),
    };

    private static void Symbol(StringBuilder w, SymbolNode symbol)
    {
        string text = Escape(char.ConvertFromUtf32(MathSymbols.Map(symbol.Codepoint, symbol.Variant == MathVariant.Default ? MathVariant.Roman : symbol.Variant)));
        if (symbol.IsNegated) text += "\u0338";
        if (symbol.Codepoint is >= '0' and <= '9') w.Append("<mn>").Append(text).Append("</mn>");
        else if (symbol.Class == MathClass.Ord && Rune.IsLetter(new Rune(symbol.Codepoint))) w.Append(symbol.Variant == MathVariant.Roman ? "<mi mathvariant=\"normal\">" : "<mi>").Append(text).Append("</mi>");
        else if (symbol.Class is MathClass.Open or MathClass.Close or MathClass.Ord) w.Append("<mo stretchy=\"false\">").Append(text).Append("</mo>");
        else w.Append("<mo>").Append(text).Append("</mo>");
    }

    private static void Fence(StringBuilder w, string text)
    {
        if (text.Length > 0) w.Append("<mo fence=\"true\" stretchy=\"true\" symmetric=\"true\">").Append(Escape(text)).Append("</mo>");
    }

    private static void UnderOver(StringBuilder w, Action body, MathNode? under, MathNode? over)
    {
        string tag = under is null ? "mover" : over is null ? "munder" : "munderover";
        if (under is null && over is null)
        {
            body();
            return;
        }
        w.Append('<').Append(tag).Append('>');
        body();
        if (under is not null) Node(w, under);
        if (over is not null) Node(w, over);
        w.Append("</").Append(tag).Append('>');
    }

    private static void Scripts(StringBuilder w, ScriptsNode node)
    {
        bool isOperator = node.Body is SymbolNode { IsLargeOperator: true, Limits: not false } or OperatorNode { Limits: not false };
        var (under, over) = isOperator ? ("munder", "mover") : ("msub", "msup");
        bool hasSuper = node.Super is not null || node.Primes > 0;
        string tag = node.Sub is null ? over : !hasSuper ? under : isOperator ? "munderover" : "msubsup";
        w.Append('<').Append(tag).Append('>');
        Node(w, node.Body);
        if (node.Sub is not null) Node(w, node.Sub);
        if (hasSuper)
        {
            w.Append("<mrow>");
            for (int i = 0; i < node.Primes; i++) w.Append("<mo>′</mo>");
            if (node.Super is not null) Node(w, node.Super);
            w.Append("</mrow>");
        }
        w.Append("</").Append(tag).Append('>');
    }

    private static void Decorated(StringBuilder w, DecoratedNode node)
    {
        const string Diagonal = "transparent 47%,currentColor 47%,currentColor 53%,transparent 53%";
        var (tag, attributes) = node.Kind switch
        {
            Decoration.Box => ("mrow", $"style=\"border:1px solid {(node.Color is null ? "currentColor" : Color(node.Color))};padding:.3em\""),
            Decoration.Background => ("mrow", $"style=\"background:{Color(node.Color)};padding:.3em\""),
            Decoration.Cancel => ("mrow", $"style=\"background:linear-gradient(to bottom right,{Diagonal})\""),
            Decoration.BackCancel => ("mrow", $"style=\"background:linear-gradient(to top right,{Diagonal})\""),
            Decoration.CrossCancel => ("mrow", $"style=\"background:linear-gradient(to bottom right,{Diagonal}),linear-gradient(to top right,{Diagonal})\""),
            Decoration.Strike => ("mrow", "style=\"text-decoration:line-through\""),
            Decoration.Phantom => ("mphantom", ""),
            Decoration.HorizontalPhantom => ("mphantom", "style=\"height:0\""),
            Decoration.VerticalPhantom => ("mpadded", "width=\"0\" style=\"visibility:hidden\""),
            Decoration.Smash => ("mpadded", "height=\"0\" depth=\"0\""),
            Decoration.Raise => ("mpadded", $"voffset=\"{Number(node.Amount)}em\""),
            Decoration.LeftOverlap => ("mpadded", "width=\"0\" lspace=\"-1width\""),
            _ => ("mpadded", "width=\"0\""),
        };
        w.Append('<').Append(tag).Append(attributes.Length > 0 ? " " : "").Append(attributes).Append('>');
        Node(w, node.Body);
        w.Append("</").Append(tag).Append('>');
    }

    private static void Array(StringBuilder w, ArrayNode node, List<MathNode?>? tags = null)
    {
        w.Append("<mrow>");
        Fence(w, node.Left);
        // Empty space on both sides keeps the formula in the middle and its number at the margin.
        bool hasTags = tags?.Exists(static t => t is not null) == true;
        w.Append("<mtable").Append(hasTags ? " style=\"width:100%\"" : "").Append(node.Style == MathStyle.Display ? " displaystyle=\"true\"" : "").Append('>');
        string alignments = new([.. node.Columns.Where(static c => c is 'l' or 'c' or 'r')]);
        for (int r = 0; r < node.Rows.Count; r++)
        {
            w.Append(node.Labels.ElementAtOrDefault(r) is { } label ? $"<mtr id=\"{Attribute(IdOf(label))}\">" : "<mtr>");
            if (hasTags) w.Append("<mtd style=\"width:50%\"></mtd>");
            for (int i = 0; i < (hasTags ? node.Rows.Max(static row => row.Count) : node.Rows[r].Count); i++)
            {
                char alignment = node.IsAligned ? i % 2 == 0 ? 'r' : 'l' : i < alignments.Length ? alignments[i] : alignments.Length == 1 ? alignments[0] : 'c';
                var style = new StringBuilder(alignment == 'c' ? "" : $"text-align:{(alignment == 'l' ? "left" : "right")};");
                if (node.IsAligned) style.Append(i % 2 == 0 ? "padding-right:0;" : "padding-left:0;");
                if (node.Lines[r] > 0) style.Append("border-top:1px solid;");
                if (r == node.Rows.Count - 1 && node.Lines[^1] > 0) style.Append("border-bottom:1px solid;");
                w.Append("<mtd").Append(style.Length > 0 ? $" style=\"{Attribute(style.ToString())}\"" : "").Append('>');
                if (i < node.Rows[r].Count) Node(w, node.Rows[r][i]);
                w.Append("</mtd>");
            }
            if (hasTags)
            {
                w.Append("<mtd style=\"width:50%;text-align:right\">");
                if (tags![r] is { } tag) Node(w, tag);
                w.Append("</mtd>");
            }
            w.Append("</mtr>");
        }
        w.Append("</mtable>");
        Fence(w, node.Right);
        w.Append("</mrow>");
    }
}
