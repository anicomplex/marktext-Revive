using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace MarkText.Revive.Core.Mathematics;

public sealed class MathException(string message, int position) : Exception(message)
{
    public int Position { get; } = position;
}

/// <summary>Reads the LaTeX that KaTeX understands. Macros live only as long as the formula that defines them.</summary>
internal sealed class MathParser
{
    private const int DeepestNesting = 150, MostExpansions = 1000, LongestInput = 200_000;

    private readonly record struct Token(string Text, int Position)
    {
        public bool IsCommand => Text.Length > 1 && Text[0] == '\\';
        public bool IsEnd => Text.Length == 0;
    }

    private sealed record Macro(int Arguments, List<Token> Body, List<Token>? Default = null);

    private static readonly FrozenDictionary<string, string> s_aliases = new Dictionary<string, string>
    {
        [@"\bmod"] = @"\mathbin{\rm mod}", [@"\argmax"] = @"\operatorname*{arg\,max}", [@"\argmin"] = @"\operatorname*{arg\,min}", [@"\plim"] = @"\operatorname*{plim}",
        [@"\varlimsup"] = @"\operatorname*{\overline{lim}}", [@"\varliminf"] = @"\operatorname*{\underline{lim}}", [@"\injlim"] = @"\operatorname*{inj\,lim}", [@"\projlim"] = @"\operatorname*{proj\,lim}",
        [@"\TeX"] = @"\text{T}\kern{-0.17em}\raisebox{-0.22em}{\text{E}}\kern{-0.13em}\text{X}", [@"\LaTeX"] = @"\text{L}\kern{-0.36em}\raisebox{0.2em}{\scriptsize\text{A}}\kern{-0.15em}\TeX", [@"\KaTeX"] = @"\text{K}\kern{-0.17em}\raisebox{0.2em}{\scriptsize\text{A}}\kern{-0.15em}\TeX",
        [@"\bra"] = @"\bra@", [@"\set"] = @"\set@", [@"\bmatrix"] = @"\begin{bmatrix}", [@"\coloneq"] = @"\coloneqq", [@"\Coloneqq"] = @"\mathrel{::\mkern{-1mu}=}", [@"\dblcolon"] = @"\mathrel{::}",
        [@"\lq"] = "‘", [@"\rq"] = "’", [@"\minuso"] = @"\mathbin{\rlap{-}\kern{0.2em}\circ}", [@"\nobreakspace"] = @"\ ", [@"\limsup"] = @"\operatorname*{lim\,sup}", [@"\liminf"] = @"\operatorname*{lim\,inf}",
    }.ToFrozenDictionary();

    private static readonly FrozenSet<string> s_functions = new[]
    {
        "arcsin", "arccos", "arctan", "arctg", "arcctg", "arg", "ch", "cos", "cosec", "cosh", "cot", "cotg", "coth", "csc", "ctg", "cth", "deg", "dim", "exp", "hom", "ker", "lg", "ln", "log",
        "sec", "sin", "sinh", "sh", "tan", "tanh", "tg", "th",
    }.ToFrozenSet();

    private static readonly FrozenSet<string> s_limitFunctions = new[] { "det", "gcd", "inf", "lim", "max", "min", "Pr", "sup" }.ToFrozenSet();

    private static readonly FrozenDictionary<string, MathVariant> s_fonts = new Dictionary<string, MathVariant>
    {
        ["mathrm"] = MathVariant.Roman, ["mathnormal"] = MathVariant.Default, ["mathit"] = MathVariant.Italic, ["mathbf"] = MathVariant.Bold, ["boldsymbol"] = MathVariant.BoldItalic, ["bm"] = MathVariant.BoldItalic,
        ["bold"] = MathVariant.Bold, ["pmb"] = MathVariant.BoldItalic, ["mathbb"] = MathVariant.DoubleStruck, ["Bbb"] = MathVariant.DoubleStruck, ["mathcal"] = MathVariant.Script, ["mathscr"] = MathVariant.Script,
        ["mathfrak"] = MathVariant.Fraktur, ["frak"] = MathVariant.Fraktur, ["mathsf"] = MathVariant.Sans, ["mathtt"] = MathVariant.Mono, ["mathsfit"] = MathVariant.SansItalic, ["mathup"] = MathVariant.Roman,
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, MathVariant> s_switches = new Dictionary<string, MathVariant>
    {
        ["rm"] = MathVariant.Roman, ["bf"] = MathVariant.Bold, ["it"] = MathVariant.Italic, ["sf"] = MathVariant.Sans, ["tt"] = MathVariant.Mono, ["cal"] = MathVariant.Script,
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, MathVariant> s_textFonts = new Dictionary<string, MathVariant>
    {
        ["text"] = MathVariant.Roman, ["textrm"] = MathVariant.Roman, ["textnormal"] = MathVariant.Roman, ["textup"] = MathVariant.Roman, ["textmd"] = MathVariant.Roman, ["mbox"] = MathVariant.Roman, ["hbox"] = MathVariant.Roman,
        ["textbf"] = MathVariant.Bold, ["textit"] = MathVariant.Italic, ["textsl"] = MathVariant.Italic, ["emph"] = MathVariant.Italic, ["textsf"] = MathVariant.Sans, ["texttt"] = MathVariant.Mono,
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, double> s_spaces = new Dictionary<string, double>
    {
        [","] = 3 / 18.0, [":"] = 4 / 18.0, [">"] = 4 / 18.0, [";"] = 5 / 18.0, ["!"] = -3 / 18.0, ["quad"] = 1, ["qquad"] = 2, [" "] = 0.25, ["thinspace"] = 3 / 18.0, ["medspace"] = 4 / 18.0,
        ["thickspace"] = 5 / 18.0, ["negthinspace"] = -3 / 18.0, ["negmedspace"] = -4 / 18.0, ["negthickspace"] = -5 / 18.0, ["enspace"] = 0.5, ["enskip"] = 0.5, ["space"] = 0.25, ["/"] = 0,
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, double> s_sizes = new Dictionary<string, double>
    {
        ["tiny"] = 0.5, ["sixptsize"] = 0.6, ["scriptsize"] = 0.7, ["footnotesize"] = 0.8, ["small"] = 0.9, ["normalsize"] = 1, ["large"] = 1.2, ["Large"] = 1.44, ["LARGE"] = 1.728, ["huge"] = 2.074, ["Huge"] = 2.488,
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, (int Accent, bool Stretches, bool IsUnder, bool IsBrace)> s_accents = new Dictionary<string, (int, bool, bool, bool)>
    {
        ["hat"] = (0x302, false, false, false), ["widehat"] = (0x302, true, false, false), ["check"] = (0x30C, false, false, false), ["widecheck"] = (0x30C, true, false, false), ["tilde"] = (0x303, false, false, false),
        ["widetilde"] = (0x303, true, false, false), ["acute"] = (0x301, false, false, false), ["grave"] = (0x300, false, false, false), ["dot"] = (0x307, false, false, false), ["ddot"] = (0x308, false, false, false),
        ["dddot"] = (0x20DB, false, false, false), ["ddddot"] = (0x20DC, false, false, false), ["breve"] = (0x306, false, false, false), ["bar"] = (0x304, false, false, false), ["vec"] = (0x20D7, false, false, false), ["mathring"] = (0x30A, false, false, false),
        ["overrightarrow"] = (0x2192, true, false, true), ["overleftarrow"] = (0x2190, true, false, true), ["overleftrightarrow"] = (0x2194, true, false, true), ["underrightarrow"] = (0x2192, true, true, true),
        ["underleftarrow"] = (0x2190, true, true, true), ["underleftrightarrow"] = (0x2194, true, true, true), ["overbrace"] = (0x23DE, true, false, true), ["underbrace"] = (0x23DF, true, true, true),
        ["overparen"] = (0x23DC, true, false, true), ["underparen"] = (0x23DD, true, true, true), ["overbracket"] = (0x23B4, true, false, true), ["underbracket"] = (0x23B5, true, true, true),
        ["overgroup"] = (0x23DC, true, false, true), ["undergroup"] = (0x23DD, true, true, true), ["Overrightarrow"] = (0x21D2, true, false, true), ["overrightharpoon"] = (0x21C0, true, false, true), ["overleftharpoon"] = (0x21BC, true, false, true),
        ["utilde"] = (0x303, true, true, false),
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, int> s_arrows = new Dictionary<string, int>
    {
        ["xrightarrow"] = '→', ["xleftarrow"] = '←', ["xleftrightarrow"] = '↔', ["xRightarrow"] = '⇒', ["xLeftarrow"] = '⇐', ["xLeftrightarrow"] = '⇔', ["xhookrightarrow"] = '↪', ["xhookleftarrow"] = '↩',
        ["xmapsto"] = '↦', ["xrightharpoonup"] = '⇀', ["xrightharpoondown"] = '⇁', ["xleftharpoonup"] = '↼', ["xleftharpoondown"] = '↽', ["xrightleftharpoons"] = '⇌', ["xleftrightharpoons"] = '⇋',
        ["xtwoheadrightarrow"] = '↠', ["xtwoheadleftarrow"] = '↞', ["xlongequal"] = '=', ["xtofrom"] = '⇄', ["xrightleftarrows"] = '⇄', ["xrightequilibrium"] = '⇌', ["xleftequilibrium"] = '⇌',
    }.ToFrozenDictionary();

    private readonly string _source;
    private readonly bool _isDisplay;
    private readonly Stack<Token> _pushed = new();
    private readonly Dictionary<string, Macro> _macros = [];
    private int _at, _expansions, _depth;
    private MathVariant _variant;

    private MathParser(string source, bool isDisplay) => (_source, _isDisplay) = (source, isDisplay);

    /// <summary>What \tag and \notag say about the row of a numbered environment.</summary>
    private sealed class RowTag
    {
        public MathNode? Tag { get; set; }
        public bool HasNone { get; set; }

        /// <summary>The argument of \tag, which references show without its parentheses.</summary>
        public MathNode? Name { get; set; }
        public List<string> Labels { get; } = [];
    }

    private readonly RowTag _whole = new();
    private readonly List<EquationLabel> _labels = [];
    private readonly List<ReferenceNode> _references = [];
    private int _numbers;

    private RowTag? _row;

    /// <param name="Tag">What \tag gives to the formula as a whole, or a number for its label.</param>
    /// <param name="Label">First label of the formula as a whole.</param>
    internal readonly record struct Result(MathNode Node, MathNode? Tag, string? Label, List<EquationLabel> Labels, List<ReferenceNode> References);

    public static Result Parse(string source, bool isDisplay)
    {
        if (source.Length > LongestInput) throw new MathException("The formula is too long.", 0);
        var parser = new MathParser(source, isDisplay);
        var list = parser.List(static t => t.IsEnd);
        var end = parser.Next();
        if (!end.IsEnd) throw Unexpected(end);
        return parser.Finish(list);
    }

    private Result Finish(ListNode list)
    {
        if (_isDisplay && _whole.Labels.Count > 0)
        {
            // Behind an environment with numbers, a label belongs to its last row.
            var last = Formula.Numbered(list).LastOrDefault();
            if (_whole.Tag is null && last?.Tags is [.., { } tag])
            {
                foreach (string label in _whole.Labels) _labels.Add(tag is NumberNode ? new EquationLabel(label, _numbers - 1) : new EquationLabel(label, 0) { Tag = tag, TagText = Join(tag) });
            }
            else
            {
                // A label is only there to be referred to, so the formula gets a number for it.
                if (_whole.Tag is null && !_whole.HasNone && last is null) _whole.Tag = NumberNode.Next;
                Name(_whole);
            }
        }
        return new Result(list, _whole.Tag, _isDisplay ? _whole.Labels.FirstOrDefault() : null, _labels, _references);
    }

    /// <summary>Notes what the labels of a row stand for.</summary>
    private void Name(RowTag row)
    {
        foreach (string label in row.Labels)
        {
            if (row.Name is { } name) _labels.Add(new EquationLabel(label, 0) { Tag = name, TagText = Join(name) });
            else if (row.Tag is NumberNode) _labels.Add(new EquationLabel(label, _numbers));
        }
    }

    private static string Join(MathNode node) => MathMLWriter.Write(node, null, null, false);

    // ---- Tokens ------------------------------------------------------------------------------------------------

    private static MathException Unexpected(Token token) => new(token.IsEnd ? "Unexpected end of input" : $"Unexpected “{token.Text}”", token.Position);

    private Token Read()
    {
        if (_pushed.TryPop(out var pushed)) return pushed;
        if (_at >= _source.Length) return new Token(string.Empty, _source.Length);
        int start = _at;
        char c = _source[_at++];
        if (char.IsWhiteSpace(c))
        {
            while (_at < _source.Length && char.IsWhiteSpace(_source[_at])) _at++;
            return new Token(" ", start);
        }
        if (c == '%')
        {
            while (_at < _source.Length && _source[_at] != '\n') _at++;
            return Read();
        }
        if (c == '\\' && _at < _source.Length)
        {
            if (char.IsAsciiLetter(_source[_at]) || _source[_at] == '@')
            {
                while (_at < _source.Length && (char.IsAsciiLetter(_source[_at]) || _source[_at] == '@')) _at++;
                string name = _source[start.._at];
                // A star is part of the name only for commands that have such a form.
                if (_at < _source.Length && _source[_at] == '*' && name is @"\operatorname" or @"\hspace" or @"\tag") name = _source[start..++_at];
                while (_at < _source.Length && char.IsWhiteSpace(_source[_at])) _at++;
                return new Token(name, start);
            }
            if (char.IsWhiteSpace(_source[_at]))
            {
                _at++;
                return new Token(@"\ ", start);
            }
        }
        if (c == '\\' && _at < _source.Length) _at++;
        if (char.IsHighSurrogate(_source[_at - 1]) && _at < _source.Length) _at++;
        int end = _at;
        // Combining marks belong to the letter before them.
        while (c != '\\' && _at < _source.Length && CharUnicodeInfo.GetUnicodeCategory(_source[_at]) == UnicodeCategory.NonSpacingMark) end = ++_at;
        return new Token(_source[start..end], start);
    }

    private Token Next(bool keepSpaces = false)
    {
        while (true)
        {
            var token = Read();
            if (token.Text == " " && !keepSpaces) continue;
            if (!token.IsCommand) return token;
            if (_macros.TryGetValue(token.Text, out var macro))
            {
                Expand(macro, token);
                continue;
            }
            if (!s_aliases.TryGetValue(token.Text, out var alias) || alias.EndsWith('@')) return token;
            CountExpansion(token);
            Push(alias, token.Position);
        }
    }

    private void CountExpansion(Token token)
    {
        if (++_expansions > MostExpansions) throw new MathException("Too many expansions: infinite loop or need to increase maxExpand setting", token.Position);
    }

    private void Push(string text, int position)
    {
        var inner = new MathParser(text, _isDisplay);
        var tokens = new List<Token>();
        for (var token = inner.Read(); !token.IsEnd; token = inner.Read()) tokens.Add(token with { Position = position });
        Push(tokens);
    }

    private void Push(List<Token> tokens)
    {
        if (_pushed.Count + tokens.Count > LongestInput) throw new MathException("The formula is too long.", 0);
        for (int i = tokens.Count - 1; i >= 0; i--) _pushed.Push(tokens[i]);
    }

    private Token Peek(bool keepSpaces = false)
    {
        var token = Next(keepSpaces);
        _pushed.Push(token);
        return token;
    }

    private void Expand(Macro macro, Token token)
    {
        CountExpansion(token);
        var arguments = new List<Token>[macro.Arguments];
        for (int i = 0; i < arguments.Length; i++)
        {
            if (i == 0 && macro.Default is not null) arguments[0] = OptionalTokens() ?? macro.Default;
            else arguments[i] = ArgumentTokens();
        }
        var body = new List<Token>();
        for (int i = 0; i < macro.Body.Count; i++)
        {
            if (macro.Body[i].Text == "#" && i + 1 < macro.Body.Count && macro.Body[i + 1].Text is [>= '1' and <= '9'] digit && digit[0] - '1' < arguments.Length)
            {
                body.AddRange(arguments[digit[0] - '1']);
                i++;
            }
            else body.Add(macro.Body[i]);
        }
        Push(body);
    }

    private Token ReadPastSpaces()
    {
        Token token;
        do token = Read();
        while (token.Text == " ");
        return token;
    }

    /// <summary>The next argument as it was written, without its braces.</summary>
    private List<Token> ArgumentTokens()
    {
        var token = ReadPastSpaces();
        if (token.IsEnd || token.Text == "}") throw Unexpected(token);
        if (token.Text != "{") return [token];
        var tokens = new List<Token>();
        for (int depth = 1; ;)
        {
            token = Read();
            if (token.IsEnd) throw new MathException("Expected “}”", token.Position);
            if (token.Text == "{") depth++;
            else if (token.Text == "}" && --depth == 0) return tokens;
            tokens.Add(token);
        }
    }

    private List<Token>? OptionalTokens()
    {
        var token = ReadPastSpaces();
        if (token.Text != "[")
        {
            _pushed.Push(token);
            return null;
        }
        var tokens = new List<Token>();
        for (int depth = 0; ;)
        {
            token = Read();
            if (token.IsEnd) throw new MathException("Expected “]”", token.Position);
            if (token.Text == "{") depth++;
            else if (token.Text == "}") depth--;
            else if (token.Text == "]" && depth == 0) return tokens;
            tokens.Add(token);
        }
    }

    private static string Join(List<Token> tokens) => string.Concat(tokens.Select(static t => t.IsCommand && char.IsAsciiLetter(t.Text[^1]) ? t.Text + " " : t.Text)).Trim();
    private string ArgumentText() => Join(ArgumentTokens());

    // ---- Lists -------------------------------------------------------------------------------------------------

    private ListNode List(Func<Token, bool> isEnd)
    {
        Enter();
        var variant = _variant;
        var items = new List<MathNode>();
        while (true)
        {
            var token = Next();
            if (token.IsEnd || token.Text == "}" || isEnd(token))
            {
                _pushed.Push(token);
                break;
            }
            string name = token.IsCommand ? token.Text[1..] : string.Empty;
            if (name is "over" or "atop" or "choose" or "brace" or "brack" or "above")
            {
                double? thickness = name == "over" ? null : name == "above" ? Dimension(ArgumentText(), token) : 0;
                var denominator = List(isEnd);
                var (left, right) = name switch { "choose" => ("(", ")"), "brace" => ("{", "}"), "brack" => ("[", "]"), _ => ("", "") };
                items = [new FractionNode(new ListNode(items), denominator) { Thickness = thickness, Left = left, Right = right, Class = MathClass.Inner }];
                break;
            }
            if (name is "displaystyle" or "textstyle" or "scriptstyle" or "scriptscriptstyle")
            {
                var style = name switch { "displaystyle" => MathStyle.Display, "textstyle" => MathStyle.Text, "scriptstyle" => MathStyle.Script, _ => MathStyle.ScriptScript };
                items.Add(new StyledNode(List(isEnd)) { Style = style });
                break;
            }
            if (name == "color")
            {
                string color = ArgumentText();
                items.Add(new StyledNode(List(isEnd)) { Color = color });
                break;
            }
            if (s_sizes.TryGetValue(name, out double scale))
            {
                items.Add(new StyledNode(List(isEnd)) { Scale = scale });
                break;
            }
            if (s_switches.TryGetValue(name, out var font))
            {
                _variant = font;
                continue;
            }
            if (token.Text is "^" or "_" or "'" or "’")
            {
                // A script without a base hangs on an empty one.
                _pushed.Push(token);
                items.Add(Scripts(null));
                continue;
            }
            if (Atom(token) is { } atom) items.Add(Scripts(atom));
        }
        _variant = variant;
        _depth--;
        return new ListNode(items);
    }

    private MathNode Scripts(MathNode? body)
    {
        ScriptsNode? scripts = null;
        while (true)
        {
            var token = Next();
            switch (token.Text)
            {
                case @"\limits" or @"\nolimits" or @"\displaylimits" when body is SymbolNode { IsLargeOperator: true } or OperatorNode:
                    bool? limits = token.Text == @"\displaylimits" ? null : token.Text == @"\limits";
                    if (body is SymbolNode symbol) symbol.Limits = limits;
                    else ((OperatorNode)body).Limits = limits;
                    continue;
                case "'" or "’":
                    scripts ??= Create();
                    scripts.Primes++;
                    continue;
                case "^":
                    scripts ??= Create();
                    if (scripts.Super is not null) throw new MathException("Double superscript", token.Position);
                    scripts.Super = Argument();
                    continue;
                case "_":
                    scripts ??= Create();
                    if (scripts.Sub is not null) throw new MathException("Double subscript", token.Position);
                    scripts.Sub = Argument();
                    continue;
            }
            _pushed.Push(token);
            return scripts ?? body ?? new ListNode([]);
        }

        ScriptsNode Create() => new(body) { Class = body?.Class ?? MathClass.Ord };
    }

    private MathNode Argument()
    {
        var token = Next();
        if (token.IsEnd || token.Text is "}" or "&" or "^" or "_") throw Unexpected(token);
        Enter();
        MathNode argument = token.Text == "{" ? Group() : Atom(token) ?? new ListNode([]);
        _depth--;
        return argument;
    }

    private void Enter()
    {
        if (++_depth > DeepestNesting) throw new MathException("The formula is nested too deeply.", _at);
    }

    private ListNode Group()
    {
        var list = List(static _ => false);
        Expect("}");
        return list;
    }

    private MathNode? Optional()
    {
        if (OptionalTokens() is not { } tokens) return null;
        _pushed.Push(new Token("}", _at));
        Push(tokens);
        return Group();
    }

    private void Expect(string text)
    {
        var token = Next();
        if (token.Text != text) throw new MathException(token.IsEnd ? $"Expected “{text}”, got end of input" : $"Expected “{text}”, got “{token.Text}”", token.Position);
    }

    private MathNode WithFont(MathVariant variant, Func<MathNode> read)
    {
        var before = _variant;
        _variant = variant;
        var node = read();
        _variant = before;
        return node;
    }

    // ---- Atoms -------------------------------------------------------------------------------------------------

    private SymbolNode Symbol(int codepoint, MathClass type) => new(codepoint, _variant) { Class = type };

    private MathNode? Atom(Token token)
    {
        if (token.Text == "{") return Group();
        if (!token.IsCommand)
        {
            if (token.Text is "&" or "}" or "\\") throw Unexpected(token);
            if (token.Text == "~") return new SpaceNode(0.25);
            int code = Rune.GetRuneAt(token.Text, 0).Value;
            MathNode node = code switch
            {
                '-' or '−' => Symbol('−', MathClass.Bin),
                '*' => Symbol('∗', MathClass.Bin),
                '·' => Symbol('⋅', MathClass.Bin),
                '|' => Symbol('|', MathClass.Ord),
                _ when MathFont.Glyph(code) == 0 => new TextNode(token.Text, _variant),
                _ => Letter(code),
            };
            int length = char.IsSurrogatePair(token.Text, 0) ? 2 : 1;
            for (int i = length; i < token.Text.Length; i++) node = new AccentNode(node, token.Text[i]);
            return node;
        }
        string name = token.Text[1..];
        if (MathSymbols.ByName.TryGetValue(name, out var symbol))
        {
            if (symbol.Class != MathClass.Op) return Symbol(symbol.Codepoint, symbol.Class);
            return new SymbolNode(symbol.Codepoint, MathVariant.Roman) { Class = MathClass.Op, IsLargeOperator = true, Limits = name.Contains("int") && name != "intop" ? false : null };
        }
        if (s_spaces.TryGetValue(name, out double em)) return new SpaceNode(em);
        if (s_functions.Contains(name)) return Function(name, false);
        if (s_limitFunctions.Contains(name)) return Function(name, null);
        if (s_fonts.TryGetValue(name, out var font)) return WithFont(font, Argument);
        if (s_textFonts.TryGetValue(name, out var textFont)) return TextArgument(textFont);
        if (s_accents.TryGetValue(name, out var accent))
        {
            var node = new AccentNode(Argument(), accent.Accent) { Stretches = accent.Stretches, IsUnder = accent.IsUnder, IsBrace = accent.IsBrace };
            return name is "overbrace" or "underbrace" or "overbracket" or "underbracket" ? new OperatorNode(node) { AlwaysLimits = true, Limits = true, Class = MathClass.Op } : node;
        }
        if (s_arrows.TryGetValue(name, out int arrow))
        {
            var under = Optional();
            return new ArrowNode(arrow, Argument(), under) { Class = MathClass.Rel };
        }
        return Command(name, token);
    }

    private MathNode Letter(int code)
    {
        var type = MathSymbols.ByCodepoint.GetValueOrDefault(code, MathClass.Ord);
        return type == MathClass.Op ? new SymbolNode(code, MathVariant.Roman) { Class = type, IsLargeOperator = true, Limits = code is >= 0x222B and <= 0x2233 ? false : null } : Symbol(code, type);
    }

    private static OperatorNode Function(string name, bool? limits) => new(new TextNode(name, MathVariant.Roman)) { Class = MathClass.Op, Limits = limits };

    private MathNode? Command(string name, Token token)
    {
        switch (name)
        {
            case "frac": return Fraction(null);
            case "dfrac": return Fraction(MathStyle.Display);
            case "tfrac": return Fraction(MathStyle.Text);
            case "cfrac":
                _ = OptionalTokens();
                return new FractionNode(Argument(), Argument()) { Style = MathStyle.Display, IsContinued = true, Class = MathClass.Inner };
            case "binom": return Binomial(null);
            case "dbinom": return Binomial(MathStyle.Display);
            case "tbinom": return Binomial(MathStyle.Text);
            case "genfrac":
                string left = Delimiter(ArgumentText(), token), right = Delimiter(ArgumentText(), token), thickness = ArgumentText(), style = ArgumentText();
                return new FractionNode(Argument(), Argument())
                {
                    Left = left, Right = right, Thickness = thickness.Length == 0 ? null : Dimension(thickness, token), Class = MathClass.Inner,
                    Style = style is ['0' or '1' or '2' or '3'] ? (MathStyle)(style[0] - '0') : null,
                };
            case "sqrt":
                var index = Optional();
                return new RadicalNode(Argument(), index);
            case "left": return Fenced(token);
            case "right" or "middle" or "end" or @"\" or "cr" or "newline":
                // Line breaks outside of a table are accepted and end nothing, as in KaTeX.
                if (name is @"\" or "newline" or "cr")
                {
                    _ = OptionalTokens();
                    return null;
                }
                throw Unexpected(token);
            case "big" or "bigl" or "bigr" or "bigm" or "Big" or "Bigl" or "Bigr" or "Bigm" or "bigg" or "biggl" or "biggr" or "biggm" or "Bigg" or "Biggl" or "Biggr" or "Biggm":
                double height = name.TrimEnd('l', 'r', 'm') switch { "big" => 1.2, "Big" => 1.8, "bigg" => 2.4, _ => 3 };
                return new DelimiterNode(ReadDelimiter(), height) { Class = name[^1] switch { 'l' => MathClass.Open, 'r' => MathClass.Close, 'm' => MathClass.Rel, _ => MathClass.Ord } };
            case "operatorname" or "operatorname*":
                return new OperatorNode(WithFont(MathVariant.Roman, Argument)) { Class = MathClass.Op, Limits = name[^1] == '*' ? null : false };
            case "mathop": return new OperatorNode(Argument()) { Class = MathClass.Op };
            case "mathord": return Classed(MathClass.Ord);
            case "mathbin": return Classed(MathClass.Bin);
            case "mathrel": return Classed(MathClass.Rel);
            case "mathopen": return Classed(MathClass.Open);
            case "mathclose": return Classed(MathClass.Close);
            case "mathpunct": return Classed(MathClass.Punct);
            case "mathinner": return Classed(MathClass.Inner);
            case "overline": return new LineNode(Argument(), false);
            case "underline": return new LineNode(Argument(), true);
            case "stackrel" or "overset":
                var over = Argument();
                var body = Argument();
                return new StackNode(body, over, null) { Class = name == "stackrel" ? MathClass.Rel : ClassOf(body) };
            case "underset":
                var under = Argument();
                body = Argument();
                return new StackNode(body, null, under) { Class = ClassOf(body) };
            case "textcolor":
                string color = ArgumentText();
                return new StyledNode(Argument()) { Color = color };
            case "colorbox":
                color = ArgumentText();
                return new DecoratedNode(TextArgument(MathVariant.Roman), Decoration.Background) { Color = color };
            case "fcolorbox":
                color = ArgumentText();
                string background = ArgumentText();
                return new DecoratedNode(new DecoratedNode(TextArgument(MathVariant.Roman), Decoration.Background) { Color = background }, Decoration.Box) { Color = color };
            case "boxed" or "fbox":
                return new DecoratedNode(name == "fbox" ? TextArgument(MathVariant.Roman) : new StyledNode(Argument()) { Style = MathStyle.Display }, Decoration.Box);
            case "cancel": return new DecoratedNode(Argument(), Decoration.Cancel);
            case "bcancel": return new DecoratedNode(Argument(), Decoration.BackCancel);
            case "xcancel": return new DecoratedNode(Argument(), Decoration.CrossCancel);
            case "sout": return new DecoratedNode(Argument(), Decoration.Strike);
            case "phantom": return new DecoratedNode(Argument(), Decoration.Phantom);
            case "hphantom": return new DecoratedNode(Argument(), Decoration.HorizontalPhantom);
            case "vphantom": return new DecoratedNode(Argument(), Decoration.VerticalPhantom);
            case "mathstrut": return new DecoratedNode(Symbol('(', MathClass.Ord), Decoration.VerticalPhantom);
            case "smash":
                _ = OptionalTokens();
                return new DecoratedNode(Argument(), Decoration.Smash);
            case "mathllap" or "llap": return new DecoratedNode(name == "llap" ? TextArgument(MathVariant.Roman) : Argument(), Decoration.LeftOverlap);
            case "mathrlap" or "rlap": return new DecoratedNode(name == "rlap" ? TextArgument(MathVariant.Roman) : Argument(), Decoration.RightOverlap);
            case "mathclap" or "clap": return new DecoratedNode(name == "clap" ? TextArgument(MathVariant.Roman) : Argument(), Decoration.CenterOverlap);
            case "raisebox":
                double amount = Dimension(ArgumentText(), token);
                return new DecoratedNode(TextArgument(MathVariant.Roman), Decoration.Raise) { Amount = amount };
            case "kern" or "mkern" or "hskip" or "mskip" or "hspace" or "hspace*": return new SpaceNode(ReadDimension(token));
            case "rule":
                double raise = OptionalTokens() is { } shift ? Dimension(Join(shift), token) : 0, width = Dimension(ArgumentText(), token);
                return new RuleNode(width, Dimension(ArgumentText(), token), raise);
            case "not":
                var negated = Next();
                if (negated.IsEnd) throw Unexpected(negated);
                Enter();
                var target = negated.Text == "{" ? Group() : Atom(negated) ?? new ListNode([]);
                _depth--;
                if (target is SymbolNode plain)
                    return MathSymbols.Negate(plain.Codepoint) is { } single ? Symbol(single, MathClass.Rel) : new SymbolNode(plain.Codepoint, plain.Variant) { Class = plain.Class, IsNegated = true };
                return new DecoratedNode(target, Decoration.Cancel) { Class = MathClass.Rel };
            case "pmod":
                return new ListNode([new SpaceNode(_isDisplay ? 1 : 8 / 18.0), Symbol('(', MathClass.Open), new TextNode("mod", MathVariant.Roman), new SpaceNode(6 / 18.0), Argument(), Symbol(')', MathClass.Close)]);
            case "mod":
                return new ListNode([new SpaceNode(_isDisplay ? 1 : 12 / 18.0), new TextNode("mod", MathVariant.Roman), new SpaceNode(6 / 18.0)]);
            case "pod":
                return new ListNode([new SpaceNode(_isDisplay ? 1 : 8 / 18.0), Symbol('(', MathClass.Open), Argument(), Symbol(')', MathClass.Close)]);
            case "substack":
                var array = Table(static t => t.Text == "}", new ArrayNode { Columns = "c", Style = MathStyle.Script, ColumnGap = 0, RowStretch = 0.75 }, true);
                Expect("}");
                return array;
            case "prescript":
                var upper = Argument();
                var lower = Argument();
                return new ListNode([new ScriptsNode(null) { Super = upper, Sub = lower }, new SpaceNode(-0.05), Argument()]);
            case "bra@": return new ListNode([Symbol('⟨', MathClass.Open), Argument(), Symbol('|', MathClass.Close)]);
            case "ket": return new ListNode([Symbol('|', MathClass.Open), Argument(), Symbol('⟩', MathClass.Close)]);
            case "braket": return new ListNode([Symbol('⟨', MathClass.Open), Argument(), Symbol('⟩', MathClass.Close)]);
            case "Bra": return new FencedNode("⟨", [Argument()], "|") { Class = MathClass.Inner };
            case "Ket": return new FencedNode("|", [Argument()], "⟩") { Class = MathClass.Inner };
            case "Braket": return new FencedNode("⟨", [Argument()], "⟩") { Class = MathClass.Inner };
            case "set@": return new ListNode([Symbol('{', MathClass.Open), new SpaceNode(3 / 18.0), Argument(), new SpaceNode(3 / 18.0), Symbol('}', MathClass.Close)]);
            case "Set": return new FencedNode("{", [new SpaceNode(3 / 18.0), Argument(), new SpaceNode(3 / 18.0)], "}") { Class = MathClass.Inner };
            case "tag" or "tag*":
                if (!_isDisplay) throw new MathException(@"\tag works only in display equations", token.Position);
                var row = _row ?? _whole;
                if (row.Tag is not null) throw new MathException(@"Multiple \tag", token.Position);
                var tag = row.Name = TextArgument(MathVariant.Roman);
                if (name == "tag") tag = new ListNode([new TextNode("(", MathVariant.Roman), tag, new TextNode(")", MathVariant.Roman)]);
                row.Tag = tag;
                return null;
            case "notag" or "nonumber":
                (_row ?? _whole).HasNone = true;
                return null;
            case "relax" or "allowbreak" or "nobreak" or "displaylimits" or "hfill" or "hfil":
                return null;
            case "label":
                (_row ?? _whole).Labels.Add(ArgumentText().Trim());
                return null;
            case "ref" or "eqref":
                var reference = new ReferenceNode(ArgumentText().Trim(), name == "eqref");
                _references.Add(reference);
                return reference;
            case "href":
                ArgumentTokens();
                return Argument();
            case "url": return new TextNode(ArgumentText(), MathVariant.Mono);
            case "verb":
                return Verbatim(token);
            case "ce" or "pu":
                string converted = name == "ce" ? Chemistry.Formula(RawArgument()) : Chemistry.Quantity(RawArgument());
                _pushed.Push(new Token("}", token.Position));
                Push(converted, token.Position);
                return Group();
            case "begin": return Environment(token);
            case "def" or "gdef" or "edef" or "xdef" or "newcommand" or "renewcommand" or "providecommand" or "global" or "long" or "let":
                Define(name, token);
                return null;
            case "DeclareMathOperator":
                string operatorName = ArgumentText();
                _macros[operatorName] = new Macro(0, [new Token(@"\operatorname", token.Position), new Token("{", token.Position), .. ArgumentTokens(), new Token("}", token.Position)]);
                return null;
            case "char":
                string number = ArgumentText();
                return int.TryParse(number.TrimStart('"', '\''), number.StartsWith('"') ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out int c) && Rune.IsValid(c) ? Letter(c) : throw Unexpected(token);
            case "mathchoice":
                var display = Argument();
                var text = Argument();
                _ = Argument();
                _ = Argument();
                return _isDisplay ? display : text;
            case "ensuremath": return Argument();
            case "(" or ")" or "[" or "]": throw Unexpected(token);
        }
        throw new MathException($"Undefined control sequence: \\{name}", token.Position);
    }

    private StyledNode Classed(MathClass type) => new(Argument()) { Class = type };
    private static MathClass ClassOf(MathNode node) => node is ListNode { Items: [var only] } ? ClassOf(only) : node.Class;
    private FractionNode Fraction(MathStyle? style) => new(Argument(), Argument()) { Style = style, Class = MathClass.Inner };
    private FractionNode Binomial(MathStyle? style) => new(Argument(), Argument()) { Style = style, Thickness = 0, Left = "(", Right = ")", Class = MathClass.Ord };

    private string Delimiter(string text, Token token)
    {
        text = text.Trim();
        if (text is "" or ".") return string.Empty;
        if (text == "<") return "⟨";
        if (text == ">") return "⟩";
        if (text == "|" || text == @"\vert" || text == @"\lvert" || text == @"\rvert") return "|";
        if (text is @"\|" or @"\Vert" or @"\lVert" or @"\rVert") return "‖";
        if (text is "(" or ")" or "[" or "]" or "/" or "⟨" or "⟩" or "‖" or "⌊" or "⌋" or "⌈" or "⌉" or "↑" or "↓") return text;
        if (text is @"\{" or @"\}") return text[1..];
        if (text == @"\backslash") return @"\";
        if (text.StartsWith('\\') && MathSymbols.ByName.TryGetValue(text[1..], out var symbol)) return char.ConvertFromUtf32(symbol.Codepoint);
        throw new MathException($"Invalid delimiter “{text}”", token.Position);
    }

    private string ReadDelimiter()
    {
        var token = Next();
        if (token.IsEnd) throw Unexpected(token);
        if (token.Text != "{") return Delimiter(token.Text, token);
        _pushed.Push(token);
        return Delimiter(ArgumentText(), token);
    }

    private FencedNode Fenced(Token token)
    {
        string left = ReadDelimiter();
        var items = new List<MathNode>();
        while (true)
        {
            items.AddRange(List(static t => t.Text is @"\right" or @"\middle").Items);
            var end = Next();
            if (end.Text == @"\right") return new FencedNode(left, items, ReadDelimiter()) { Class = MathClass.Inner };
            if (end.Text != @"\middle") throw new MathException($"Missing \\right for \\left at position {token.Position + 1}", end.Position);
            items.Add(new DelimiterNode(ReadDelimiter(), 0) { Class = MathClass.Rel });
        }
    }

    // ---- Text --------------------------------------------------------------------------------------------------

    private MathNode TextArgument(MathVariant variant)
    {
        var token = Next();
        if (token.IsEnd) throw Unexpected(token);
        if (token.Text == "{") return TextGroup(variant);
        if (!token.IsCommand) return new TextNode(token.Text, variant);
        Enter();
        var atom = Atom(token) ?? new ListNode([]);
        _depth--;
        return atom;
    }

    private ListNode TextGroup(MathVariant variant)
    {
        Enter();
        var items = new List<MathNode>();
        var text = new StringBuilder();
        while (true)
        {
            var token = Next(true);
            if (token.IsEnd) throw new MathException("Expected “}”", token.Position);
            if (token.Text == "}") break;
            if (token.Text == "{")
            {
                Flush();
                items.Add(TextGroup(variant));
            }
            else if (token.Text is "$" or @"\(")
            {
                Flush();
                string end = token.Text == "$" ? "$" : @"\)";
                var before = _variant;
                _variant = MathVariant.Default;
                items.Add(new StyledNode(List(t => t.Text == end)) { Style = MathStyle.Text });
                _variant = before;
                Expect(end);
            }
            else if (!token.IsCommand) text.Append(token.Text == "~" ? "\u00A0" : token.Text);
            else if (token.Text[1..] is [var c] && "#$%&_{}".Contains(c)) text.Append(c);
            else if (token.Text == @"\ ") text.Append(' ');
            else if (s_switches.TryGetValue(token.Text[1..], out var font))
            {
                Flush();
                variant = font;
            }
            else if (s_sizes.TryGetValue(token.Text[1..], out double scale))
            {
                Flush();
                items.Add(new StyledNode(TextGroup(variant)) { Scale = scale });
                _depth--;
                return new ListNode(items);
            }
            else
            {
                Flush();
                var before = _variant;
                _variant = variant;
                if (Atom(token) is { } atom) items.Add(atom);
                _variant = before;
            }
        }
        Flush();
        _depth--;
        return new ListNode(items);

        void Flush()
        {
            if (text.Length > 0) items.Add(new TextNode(text.ToString(), variant));
            text.Clear();
        }
    }

    private TextNode Verbatim(Token token)
    {
        if (_pushed.Count > 0 || _at >= _source.Length) throw new MathException(@"\verb is not allowed here", token.Position);
        int end = _source.IndexOf(_source[_at], _at + 1);
        if (end < 0) throw new MathException(@"\verb ended by end of line instead of matching delimiter", token.Position);
        string text = _source[(_at + 1)..end];
        _at = end + 1;
        return new TextNode(text, MathVariant.Mono);
    }

    /// <summary>Text between braces with all its spaces, for the chemistry syntax.</summary>
    private string RawArgument()
    {
        var token = ReadPastSpaces();
        if (token.Text != "{") return token.Text;
        var text = new StringBuilder();
        for (int depth = 1; ;)
        {
            token = Read();
            if (token.IsEnd) throw new MathException("Expected “}”", token.Position);
            if (token.Text == "{") depth++;
            else if (token.Text == "}" && --depth == 0) return text.ToString();
            text.Append(token.Text);
            if (token.IsCommand && char.IsAsciiLetter(token.Text[^1])) text.Append(' ');
        }
    }

    // ---- Dimensions --------------------------------------------------------------------------------------------

    private double ReadDimension(Token token)
    {
        var next = ReadPastSpaces();
        _pushed.Push(next);
        if (next.Text == "{") return Dimension(ArgumentText(), token);
        var text = new StringBuilder();
        while (text.Length < 24)
        {
            next = Read();
            if (next.Text.Length != 1 || !(char.IsAsciiDigit(next.Text[0]) || char.IsAsciiLetterLower(next.Text[0]) || next.Text[0] is '.' or '-' or '+' or ' ')) break;
            text.Append(next.Text);
            if (text.Length >= 3 && char.IsAsciiLetter(text[^1]) && char.IsAsciiLetter(text[^2])) return Dimension(text.ToString(), token);
        }
        throw new MathException("Invalid size", token.Position);
    }

    private static double Dimension(string text, Token token)
    {
        text = text.Replace(" ", "", StringComparison.Ordinal);
        if (text.Length < 3 || !double.TryParse(text.AsSpan(0, text.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) throw new MathException($"Invalid size: “{text}”", token.Position);
        double unit = text[^2..] switch
        {
            "em" => 1, "ex" => 0.43, "mu" => 1 / 18.0, "pt" => 0.1, "pc" => 1.2, "bp" => 0.1004, "px" => 0.0826, "mm" => 0.2845, "cm" => 2.845, "in" => 7.227, "sp" => 0.1 / 65536, "dd" => 0.107, "cc" => 1.284,
            _ => throw new MathException($"Invalid unit: “{text[^2..]}”", token.Position),
        };
        // A larger one cannot be meant, and would make a page of any size.
        return Math.Clamp(value * unit, -100, 100);
    }

    // ---- Macros ------------------------------------------------------------------------------------------------

    private void Define(string kind, Token token)
    {
        if (kind is "global" or "long") return;
        var name = ReadPastSpaces();
        if (kind is "def" or "gdef" or "edef" or "xdef" or "let")
        {
            if (!name.IsCommand) throw new MathException("Expected a control sequence", name.Position);
            if (kind == "let")
            {
                var value = ReadPastSpaces();
                if (value.Text == "=") value = ReadPastSpaces();
                _macros[name.Text] = _macros.TryGetValue(value.Text, out var existing) ? existing : new Macro(0, [value]);
                return;
            }
            int count = 0;
            for (var next = Read(); ; next = Read())
            {
                if (next.IsEnd) throw Unexpected(next);
                if (next.Text == "{")
                {
                    _pushed.Push(next);
                    break;
                }
                if (next.Text is [>= '1' and <= '9']) count = next.Text[0] - '0';
            }
            _macros[name.Text] = new Macro(count, ArgumentTokens());
            return;
        }
        if (name.Text == "{")
        {
            name = ReadPastSpaces();
            if (ReadPastSpaces().Text != "}") throw new MathException("Expected “}”", name.Position);
        }
        if (!name.IsCommand) throw new MathException("Expected a control sequence", name.Position);
        int arguments = OptionalTokens() is { } number && int.TryParse(Join(number), out int parsed) ? Math.Clamp(parsed, 0, 9) : 0;
        var initial = OptionalTokens();
        var body = ArgumentTokens();
        if (kind != "providecommand" || !_macros.ContainsKey(name.Text)) _macros[name.Text] = new Macro(arguments, body, initial);
    }

    // ---- Tables ------------------------------------------------------------------------------------------------

    private MathNode Environment(Token token)
    {
        string name = ArgumentText(), plain = name.TrimEnd('*');
        // KaTeX puts numbers only next to formulas on lines of their own.
        List<MathNode?>? tags = _isDisplay && plain is "equation" or "align" or "alignat" or "gather" ? [] : null;
        ArrayNode array;
        switch (plain)
        {
            case "matrix" or "pmatrix" or "bmatrix" or "Bmatrix" or "vmatrix" or "Vmatrix":
                string columns = name[^1] == '*' && OptionalTokens() is { } alignment ? Join(alignment) : "c";
                var (left, right) = plain[0] switch { 'p' => ("(", ")"), 'b' => ("[", "]"), 'B' => ("{", "}"), 'v' => ("|", "|"), 'V' => ("‖", "‖"), _ => ("", "") };
                array = new ArrayNode { Columns = columns, Left = left, Right = right };
                break;
            case "smallmatrix": array = new ArrayNode { Columns = "c", Style = MathStyle.Script, ColumnGap = 0.5, RowStretch = 0.6 }; break;
            case "array" or "darray" or "subarray":
                array = new ArrayNode { Columns = ArgumentText().Replace(" ", "", StringComparison.Ordinal), Style = plain == "darray" ? MathStyle.Display : plain == "subarray" ? MathStyle.Script : MathStyle.Text, HasOuterGap = plain != "subarray" };
                break;
            case "cases" or "dcases": array = new ArrayNode { Columns = "l", Left = "{", Style = plain == "dcases" ? MathStyle.Display : MathStyle.Text, RowStretch = 1.2 }; break;
            case "rcases" or "drcases": array = new ArrayNode { Columns = "l", Right = "}", Style = plain == "drcases" ? MathStyle.Display : MathStyle.Text, RowStretch = 1.2 }; break;
            case "aligned" or "align" or "split" or "alignat" or "alignedat" or "eqnarray":
                if (plain is "aligned" or "alignedat" or "split") _ = OptionalTokens();
                if (plain is "alignat" or "alignedat") ArgumentTokens();
                array = new ArrayNode { Tags = tags, IsAligned = true, Style = MathStyle.Display, ColumnGap = plain is "alignat" or "alignedat" ? 0 : 1, ExtraGap = 0.3 };
                break;
            case "gather" or "gathered" or "multline": array = new ArrayNode { Tags = tags, Columns = "c", Style = MathStyle.Display, ExtraGap = 0.3 }; break;
            case "equation" when tags is not null: array = new ArrayNode { Tags = tags, Columns = "c", Style = MathStyle.Display }; break;
            case "equation" or "displaymath" or "math":
                var body = List(static t => t.Text == @"\end");
                End(name);
                return new StyledNode(body) { Style = MathStyle.Display };
            case "CD": return Diagram();
            default: throw new MathException($"No such environment: {name}", token.Position);
        }
        Table(static t => t.Text == @"\end", array, false, name == plain);
        End(name);
        array.Class = MathClass.Inner;
        return array;
    }

    private void End(string name)
    {
        Expect(@"\end");
        int position = _at;
        string actual = ArgumentText();
        if (actual != name) throw new MathException($"Mismatch: \\begin{{{name}}} matched by \\end{{{actual}}}", position);
    }

    /// <param name="hasNumbers">Whether the rows of an environment with tags get numbers when they have no tag.</param>
    private ArrayNode Table(Func<Token, bool> isEnd, ArrayNode array, bool opens, bool hasNumbers = false)
    {
        if (opens) Expect("{");
        var row = new List<MathNode>();
        var outer = _row;
        if (array.Tags is not null) _row = new RowTag();
        ReadLines();
        while (true)
        {
            var cell = List(t => t.Text is "&" or @"\\" or @"\cr" or @"\newline" || isEnd(t));
            row.Add(cell);
            var token = Next();
            if (token.Text == "&") continue;
            if (token.Text is @"\\" or @"\cr" or @"\newline")
            {
                double gap = token.Text == @"\\" && OptionalTokens() is { } size ? Dimension(Join(size), token) : 0;
                array.Rows.Add(row);
                AddTag();
                array.RowGaps.Add(gap);
                array.Lines.Add(0);
                row = [];
                ReadLines();
                if (array.Rows.Count > 5000) throw new MathException("The table is too long.", token.Position);
                continue;
            }
            _pushed.Push(token);
            if (row.Count > 1 || cell.Items.Count > 0)
            {
                array.Rows.Add(row);
                AddTag();
                array.RowGaps.Add(0);
                array.Lines.Add(0);
            }
            _row = outer;
            return array;
        }

        void AddTag()
        {
            if (array.Tags is null) return;
            _row!.Tag ??= hasNumbers && !_row.HasNone ? NumberNode.Next : null;
            array.Tags.Add(_row.Tag);
            array.Labels.Add(_row.Labels.FirstOrDefault());
            Name(_row);
            if (_row.Tag is NumberNode) _numbers++;
            _row = new RowTag();
        }

        void ReadLines()
        {
            while (Peek().Text is @"\hline" or @"\hdashline")
            {
                Next();
                array.Lines[^1]++;
            }
        }
    }

    /// <summary>Commutative diagrams of amscd: @>a>b> and so on between the objects.</summary>
    private ArrayNode Diagram()
    {
        var array = new ArrayNode { Columns = "c", ColumnGap = 0.5, ExtraGap = 0.3, Style = MathStyle.Display };
        var row = new List<MathNode>();
        while (true)
        {
            var cell = List(static t => t.Text is "@" or @"\\" or @"\end");
            var token = Next();
            if (token.Text != "@")
            {
                if (cell.Items.Count > 0 || row.Count > 0) row.Add(cell);
                if (row.Count > 0)
                {
                    array.Rows.Add(row);
                    array.RowGaps.Add(0);
                    array.Lines.Add(0);
                }
                row = [];
                if (token.Text == @"\\") continue;
                _pushed.Push(token);
                if (token.IsEnd) throw Unexpected(token);
                End("CD");
                return array;
            }
            string kind = Read().Text;
            // Objects and arrows alternate. In a row of vertical arrows the places between them stay empty.
            if (cell.Items.Count > 0 || row.Count % 2 == 0 && kind is ">" or "<" or "=") row.Add(cell);
            else if (kind is "A" or "V" or "|" or "." && row.Count % 2 == 1) row.Add(new ListNode([]));
            if (kind == ".") row.Add(new ListNode([]));
            else if (kind == "=") row.Add(new ArrowNode('=', null, null) { Class = MathClass.Rel });
            else if (kind == "|") row.Add(new DelimiterNode("‖", 1.8));
            else if (kind is ">" or "<" or "A" or "V")
            {
                var first = List(t => t.Text == kind);
                Expect(kind);
                var second = List(t => t.Text == kind);
                Expect(kind);
                if (kind is ">" or "<") row.Add(new ArrowNode(kind == ">" ? '→' : '←', first, second) { Class = MathClass.Rel });
                else row.Add(new ListNode([new StyledNode(first) { Style = MathStyle.Script }, new DelimiterNode(kind == "A" ? "↑" : "↓", 1.8), new StyledNode(second) { Style = MathStyle.Script }]));
            }
            else throw new MathException("Expected one of “<>AV=|.” after @", token.Position);
        }
    }
}
