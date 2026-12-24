namespace MarkText.Revive.Core.Highlighting;

/// <param name="Class">Prism token class, for which every theme has a color.</param>
public readonly record struct Token(int Start, int Length, string Class)
{
    public int End => Start + Length;
}

/// <summary>
/// What a line leaves open for the next one: a block comment, a string or a nested language. Equal states mean that the
/// following lines cannot change, so highlighting stops there after an edit.
/// </summary>
public sealed record LineState(string? Close = null, string Class = "", bool Escapes = false, int Depth = 0, string? Open = null, string? Language = null, LineState? Inner = null)
{
    public static readonly LineState Start = new();
}

/// <summary>
/// Hand-written lexer over a table of languages. It works line by line and carries a small state, so a change in a long
/// code block costs only the lines it affects.
/// </summary>
public sealed class Highlighter
{
    private readonly Grammar _grammar;

    private Highlighter(Grammar grammar) => _grammar = grammar;

    public static Highlighter? For(string language) => Languages.Find(language) is { } grammar ? new Highlighter(grammar) : null;

    public LineState Tokenize(ReadOnlySpan<char> line, LineState state, List<Token> tokens)
    {
        int first = tokens.Count;
        var lexer = new Lexer(_grammar, line, tokens);
        state = lexer.Run(state);
        Merge(tokens, first);
        return state;
    }

    private static void Merge(List<Token> tokens, int first)
    {
        int write = first;
        for (int read = first; read < tokens.Count; read++)
        {
            var token = tokens[read];
            if (token.Length <= 0) continue;
            if (write > first && tokens[write - 1].End == token.Start && tokens[write - 1].Class == token.Class)
                tokens[write - 1] = tokens[write - 1] with { Length = tokens[write - 1].Length + token.Length };
            else tokens[write++] = token;
        }
        tokens.RemoveRange(write, tokens.Count - write);
    }

    private ref struct Lexer(Grammar grammar, ReadOnlySpan<char> line, List<Token> tokens)
    {
        private readonly ReadOnlySpan<char> _line = line;
        private int _at;

        private readonly void Add(int start, int end, string type) => tokens.Add(new Token(start, end - start, type));

        private readonly bool Starts(string text, bool ignoreCase = false) =>
            _line[_at..].StartsWith(text, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        public LineState Run(LineState state)
        {
            if (state.Close is not null && !Continue(ref state)) return state;
            return grammar.Kind switch
            {
                GrammarKind.Markup => Markup(state),
                GrammarKind.Css => Css(state),
                GrammarKind.Markdown => Markdown(state),
                GrammarKind.Diff => Diff(),
                GrammarKind.Yaml => Yaml(state),
                GrammarKind.Ini => Ini(),
                GrammarKind.Latex => Latex(),
                GrammarKind.Http => Http(),
                _ => Code(state),
            };
        }

        /// <summary>Reads on in a comment or string from an earlier line. Returns whether it ended.</summary>
        private bool Continue(ref LineState state, int opening = 0)
        {
            int start = _at - opening, depth = state.Depth;
            while (_at < _line.Length)
            {
                if (state.Escapes && _line[_at] == '\\')
                {
                    _at = Math.Min(_line.Length, _at + 2);
                    continue;
                }
                if (Starts(state.Close!))
                {
                    _at += state.Close!.Length;
                    if (--depth > 0) continue;
                    Add(start, _at, state.Class);
                    state = LineState.Start with { Language = state.Language, Inner = state.Inner };
                    return true;
                }
                if (state.Open is not null && Starts(state.Open))
                {
                    depth++;
                    _at += state.Open.Length;
                    continue;
                }
                _at++;
            }
            Add(start, _at, state.Class);
            state = state with { Depth = depth };
            return false;
        }

        private bool TryComment(out LineState? open)
        {
            open = null;
            foreach (var (start, close, nested) in grammar.BlockComments)
            {
                if (!Starts(start)) continue;
                _at += start.Length;
                LineState state = new(close, "comment", false, 1, nested ? start : null);
                if (!Continue(ref state, start.Length)) open = state;
                return true;
            }
            foreach (string start in grammar.LineComments)
            {
                bool isWord = char.IsLetter(start[0]);
                if (!Starts(start, isWord)) continue;
                if (isWord && (_at + start.Length < _line.Length && char.IsLetterOrDigit(_line[_at + start.Length]) || _at > 0 && !char.IsWhiteSpace(_line[_at - 1]))) continue;
                // "$#" and "${#x}" are no comments in a shell.
                if (start == "#" && _at > 0 && grammar.HasVariables && !char.IsWhiteSpace(_line[_at - 1]) && _line[_at - 1] != ';') continue;
                Add(_at, _line.Length, "comment");
                _at = _line.Length;
                return true;
            }
            return false;
        }

        private bool TryString(out LineState? open, out int start, out int end)
        {
            open = null;
            start = end = _at;
            foreach (var rule in grammar.Strings)
            {
                if (!Starts(rule.Open)) continue;
                // A prefix such as r"…" or f"…" is part of the string only when it is not the end of a name.
                if (char.IsLetter(rule.Open[0]) && _at > 0 && (char.IsLetterOrDigit(_line[_at - 1]) || _line[_at - 1] == '_')) continue;
                if (rule.Class == "char" && !IsCharacter(rule)) continue;
                start = _at;
                _at += rule.Open.Length;
                LineState state = new(rule.Close, rule.Class, rule.Escapes, 1);
                bool ended = Continue(ref state, rule.Open.Length);
                end = _at;
                if (!ended && rule.Multiline) open = state;
                return true;
            }
            return false;
        }

        /// <summary>'a' and '\n' are characters, 'a in Rust is a lifetime and ' in Verilog a radix.</summary>
        private readonly bool IsCharacter(StringRule rule)
        {
            int at = _at + 1;
            if (at >= _line.Length) return false;
            if (_line[at] == '\\') return true;
            return _line[at..].IndexOf(rule.Close) is > 0 and <= 4;
        }

        private readonly bool IsIdentifierStart(char c) => char.IsLetter(c) || grammar.IdentifierExtra.Contains(c);

        private int Number(int start)
        {
            int at = start;
            if (_line[at] == '0' && at + 1 < _line.Length && _line[at + 1] is 'x' or 'X' or 'b' or 'B' or 'o' or 'O')
            {
                at += 2;
                while (at < _line.Length && (char.IsAsciiHexDigit(_line[at]) || _line[at] == '_')) at++;
            }
            else
            {
                while (at < _line.Length && (char.IsAsciiDigit(_line[at]) || _line[at] is '_' or '\'' && at + 1 < _line.Length && char.IsAsciiDigit(_line[at + 1]))) at++;
                if (at + 1 < _line.Length && _line[at] == '.' && char.IsAsciiDigit(_line[at + 1])) at++;
                while (at < _line.Length && (char.IsAsciiDigit(_line[at]) || _line[at] == '_')) at++;
                if (at < _line.Length && _line[at] is 'e' or 'E')
                {
                    int exponent = at + 1;
                    if (exponent < _line.Length && _line[exponent] is '+' or '-') exponent++;
                    if (exponent < _line.Length && char.IsAsciiDigit(_line[exponent])) at = exponent;
                    while (at < _line.Length && char.IsAsciiDigit(_line[at])) at++;
                }
            }
            while (at < _line.Length && char.IsAsciiLetter(_line[at])) at++;
            return at;
        }

        private LineState Code(LineState state)
        {
            string previousWord = string.Empty;
            char previous = '\0';
            while (_at < _line.Length)
            {
                char c = _line[_at];
                if (char.IsWhiteSpace(c))
                {
                    _at++;
                    continue;
                }
                if (grammar.HasPreprocessor && c == '#' && previous == '\0')
                {
                    int start = _at++;
                    while (_at < _line.Length && char.IsWhiteSpace(_line[_at])) _at++;
                    while (_at < _line.Length && char.IsLetter(_line[_at])) _at++;
                    Add(start, _at, "property");
                    if (_line[start.._at].EndsWith("include") && _line[_at..].TrimStart().StartsWith("<"))
                    {
                        Add(_at, _line.Length, "string");
                        return LineState.Start;
                    }
                    previous = '#';
                    continue;
                }
                if (TryComment(out var open))
                {
                    if (open is not null) return open;
                    continue;
                }
                if (TryString(out open, out int from, out int to))
                {
                    if (open is not null) return open;
                    if (grammar.HasKeys && _line[to..].TrimStart().StartsWith(":")) Recolor(from, "property");
                    previous = '"';
                    continue;
                }
                if (char.IsAsciiDigit(c))
                {
                    int end = Number(_at);
                    Add(_at, end, "number");
                    _at = end;
                    previous = '0';
                    continue;
                }
                if (grammar.HasVariables && c is '$' or '%' or '@' && _at + 1 < _line.Length && (char.IsLetter(_line[_at + 1]) || _line[_at + 1] is '_' or '{' or '(' && c == '$'))
                {
                    int start = _at++;
                    if (_line[_at] is '{') while (_at < _line.Length && _line[_at++] != '}') { }
                    else if (_line[_at] == '(') _at++;
                    else while (_at < _line.Length && (char.IsLetterOrDigit(_line[_at]) || _line[_at] is '_' or ':')) _at++;
                    Add(start, _at, "variable");
                    previous = 'a';
                    continue;
                }
                if (grammar.HasDecorators && c == '@' && _at + 1 < _line.Length && char.IsLetter(_line[_at + 1]))
                {
                    int start = _at++;
                    while (_at < _line.Length && (char.IsLetterOrDigit(_line[_at]) || _line[_at] is '_' or '.')) _at++;
                    Add(start, _at, "function");
                    previous = 'a';
                    continue;
                }
                if (grammar.HasMarkup && c == '<' && previous is '\0' or '(' or '>' or '{' or '}' or '=' or '?' or ':' or '&' or 'k' && _at + 1 < _line.Length && (char.IsLetter(_line[_at + 1]) || _line[_at + 1] is '/' or '>'))
                {
                    Tag();
                    previous = '>';
                    continue;
                }
                if (IsIdentifierStart(c) || c == '@')
                {
                    int start = _at++;
                    while (_at < _line.Length && (char.IsLetterOrDigit(_line[_at]) || grammar.IdentifierExtra.Contains(_line[_at]))) _at++;
                    var word = _line[start.._at];
                    string text = word.ToString();
                    bool isMember = previous == '.' && !grammar.IdentifierExtra.Contains('.');
                    if (!isMember && grammar.Words.TryGetValue(text, out string? type))
                    {
                        Add(start, _at, type);
                        previousWord = text;
                        previous = type == "keyword" ? 'k' : 'a';
                        continue;
                    }
                    var rest = _line[_at..].TrimStart();
                    if (previousWord is "class" or "struct" or "interface" or "enum" or "trait" or "record" or "extends" or "implements" or "new" or "type" or "impl" or "object" && previous == 'k') Add(start, _at, "class-name");
                    else if (previousWord is "function" or "def" or "fn" or "func" or "fun" or "sub" or "proc" && previous == 'k') Add(start, _at, "function");
                    else if (grammar.HasFunctions && (rest.StartsWith("(") || rest.StartsWith("!(") || rest.StartsWith("!["))) Add(start, _at, "function");
                    else if (grammar.HasClassNames && word.Length > 1 && char.IsUpper(word[0]) && word.ContainsAnyInRange('a', 'z')) Add(start, _at, "class-name");
                    else if (word.Length > 1 && char.IsUpper(word[0]) && !word.ContainsAnyInRange('a', 'z') && grammar.HasFunctions) Add(start, _at, "constant");
                    previousWord = text;
                    previous = 'a';
                    continue;
                }
                if (grammar.HasRegex && c == '/' && previous is '\0' or '(' or ',' or '=' or ':' or '[' or '!' or '&' or '|' or '?' or '{' or '}' or ';' or '~' or 'k' && RegexEnd() is > 0 and var regexEnd)
                {
                    Add(_at, regexEnd, "regex");
                    _at = regexEnd;
                    previous = '/';
                    continue;
                }
                Add(_at, _at + 1, c is '(' or ')' or '{' or '}' or '[' or ']' or ';' or ',' or '.' or ':' ? "punctuation" : "operator");
                previous = c;
                _at++;
            }
            return LineState.Start;
        }

        /// <summary>Gives the tokens written since an offset another class.</summary>
        private readonly void Recolor(int from, string type)
        {
            for (int i = tokens.Count - 1; i >= 0 && tokens[i].Start >= from; i--) tokens[i] = tokens[i] with { Class = type };
        }

        private readonly int RegexEnd()
        {
            bool inClass = false;
            for (int i = _at + 1; i < _line.Length; i++)
            {
                switch (_line[i])
                {
                    case '\\': i++; break;
                    case '[': inClass = true; break;
                    case ']': inClass = false; break;
                    case '/' when !inClass:
                        if (i == _at + 1) return -1;
                        for (i++; i < _line.Length && char.IsAsciiLetter(_line[i]); i++) { }
                        return i;
                }
            }
            return -1;
        }

        /// <summary>One tag with its attributes. An unfinished one continues on the next line.</summary>
        private bool Tag(bool continued = false)
        {
            if (!continued)
            {
                int start = _at++;
                if (_at < _line.Length && _line[_at] is '/' or '!' or '?') _at++;
                Add(start, _at, "punctuation");
                start = _at;
                while (_at < _line.Length && (char.IsLetterOrDigit(_line[_at]) || _line[_at] is '-' or ':' or '.' or '_')) _at++;
                Add(start, _at, "tag");
            }
            while (_at < _line.Length)
            {
                char c = _line[_at];
                if (c == '>' || c is '/' or '?' && _at + 1 < _line.Length && _line[_at + 1] == '>')
                {
                    int start = _at;
                    _at += c == '>' ? 1 : 2;
                    Add(start, _at, "punctuation");
                    return true;
                }
                if (c is '"' or '\'')
                {
                    int close = _line[(_at + 1)..].IndexOf(c), end = close < 0 ? _line.Length : _at + close + 2;
                    Add(_at, end, "attr-value");
                    _at = end;
                }
                else if (c == '{' && grammar.Kind == GrammarKind.Code)
                {
                    int depth = 0, start = _at;
                    do depth += _line[_at] == '{' ? 1 : _line[_at] == '}' ? -1 : 0;
                    while (++_at < _line.Length && depth > 0);
                    Add(start, start + 1, "punctuation");
                }
                else if (c == '=') Add(_at, ++_at, "punctuation");
                else if (char.IsWhiteSpace(c) || c == '<') _at++;
                else
                {
                    int start = _at++;
                    while (_at < _line.Length && !char.IsWhiteSpace(_line[_at]) && _line[_at] is not ('=' or '>' or '/' or '"' or '\'')) _at++;
                    Add(start, _at, "attr-name");
                }
            }
            return false;
        }

        private LineState Markup(LineState state)
        {
            if (state.Language is "tag")
            {
                if (!Tag(continued: true)) return state;
                state = LineState.Start;
            }
            while (_at < _line.Length)
            {
                if (state.Language is { } embedded)
                {
                    int close = _line[_at..].IndexOf(embedded == "css" ? "</style" : "</script", StringComparison.OrdinalIgnoreCase);
                    int end = close < 0 ? _line.Length : _at + close, first = tokens.Count, offset = _at;
                    var inner = new Lexer(Languages.Find(embedded)!, _line[_at..end], tokens).Run(state.Inner ?? LineState.Start);
                    for (int i = first; i < tokens.Count; i++) tokens[i] = tokens[i] with { Start = tokens[i].Start + offset };
                    _at = end;
                    if (close < 0) return state with { Inner = inner };
                    state = LineState.Start;
                    continue;
                }
                char c = _line[_at];
                if (c == '<')
                {
                    if (Starts("<!--"))
                    {
                        _at += 4;
                        LineState comment = new("-->", "comment", false, 1);
                        if (!Continue(ref comment, 4)) return comment;
                        continue;
                    }
                    if (Starts("<![CDATA["))
                    {
                        LineState data = new("]]>", "cdata", false, 1);
                        if (!Continue(ref data)) return data;
                        continue;
                    }
                    if (Starts("<!"))
                    {
                        int end = _line[_at..].IndexOf('>');
                        end = end < 0 ? _line.Length : _at + end + 1;
                        Add(_at, end, "doctype");
                        _at = end;
                        continue;
                    }
                    if (_at + 1 < _line.Length && (char.IsLetter(_line[_at + 1]) || _line[_at + 1] is '/' or '?'))
                    {
                        string? language = Starts("<style", true) ? "css" : Starts("<script", true) ? "javascript" : null;
                        if (!Tag()) return LineState.Start with { Language = "tag" };
                        if (language is not null && _line[_at - 2] != '/') state = LineState.Start with { Language = language };
                        continue;
                    }
                }
                if (c == '&' && _line[_at..].IndexOf(';') is > 1 and < 12 and var length)
                {
                    Add(_at, _at + length + 1, "entity");
                    _at += length + 1;
                    continue;
                }
                _at++;
            }
            return state.Language is null ? LineState.Start : state;
        }

        private LineState Css(LineState state)
        {
            // Depth counts open braces, which tells declarations from selectors.
            int depth = state.Close is null ? state.Depth : 0;
            bool isValue = false;
            while (_at < _line.Length)
            {
                char c = _line[_at];
                if (TryComment(out var open))
                {
                    if (open is not null) return open;
                    continue;
                }
                if (TryString(out open, out _, out _)) continue;
                if (c is '{' or '}' or ';' or ':' or ',' or '(' or ')')
                {
                    Add(_at, _at + 1, "punctuation");
                    if (c == '{') depth++;
                    if (c == '}') depth = Math.Max(0, depth - 1);
                    if (c == ':' && depth > 0) isValue = true;
                    if (c is ';' or '{' or '}') isValue = false;
                    _at++;
                    continue;
                }
                int start = _at;
                if (c == '@')
                {
                    while (++_at < _line.Length && (char.IsLetterOrDigit(_line[_at]) || _line[_at] == '-')) { }
                    Add(start, _at, "atrule");
                    isValue = true;
                    continue;
                }
                if (c == '#' && isValue || char.IsAsciiDigit(c) || c is '.' or '-' && _at + 1 < _line.Length && char.IsAsciiDigit(_line[_at + 1]))
                {
                    while (++_at < _line.Length && (char.IsLetterOrDigit(_line[_at]) || _line[_at] is '.' or '%')) { }
                    Add(start, _at, "number");
                    continue;
                }
                if (Starts("!important"))
                {
                    Add(_at, _at += 10, "important");
                    continue;
                }
                if (char.IsLetter(c) || c is '-' or '_' or '$' or '.' or '#' or '*' or '&' or '[')
                {
                    while (++_at < _line.Length && (char.IsLetterOrDigit(_line[_at]) || _line[_at] is '-' or '_')) { }
                    if (isValue)
                    {
                        if (_at < _line.Length && _line[_at] == '(') Add(start, _at, "function");
                        else if (c is '$' || Peek(start, "--")) Add(start, _at, "variable");
                    }
                    else if (_line[_at..].TrimStart().StartsWith(":") && depth > 0 && !_line[_at..].Contains('{') || c == '$') Add(start, _at, "property");
                    else Add(start, _at, "selector");
                    continue;
                }
                _at++;
            }
            return depth == 0 ? LineState.Start : LineState.Start with { Depth = depth };
        }

        private readonly bool Peek(int at, string text) => _line[at..].StartsWith(text);

        private LineState Markdown(LineState state)
        {
            var trimmed = _line.TrimStart();
            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~"))
            {
                Add(0, _line.Length, "punctuation");
                return new LineState(trimmed[..3].ToString(), "string", false, 1);
            }
            if (trimmed.StartsWith("#"))
            {
                Add(0, _line.Length, "important");
                return LineState.Start;
            }
            if (trimmed.StartsWith(">") || trimmed.StartsWith("- ") || trimmed.StartsWith("* ") || trimmed.StartsWith("+ "))
            {
                _at = _line.Length - trimmed.Length + 1;
                Add(_at - 1, _at, "punctuation");
            }
            while (_at < _line.Length)
            {
                char c = _line[_at];
                int end = -1;
                string type = "bold";
                if (c == '`')
                {
                    end = _line[(_at + 1)..].IndexOf('`') is >= 0 and var close ? _at + close + 2 : -1;
                    type = "string";
                }
                else if (Starts("**") || Starts("__")) end = _line[(_at + 2)..].IndexOf(_line.Slice(_at, 2)) is > 0 and var close ? _at + close + 4 : -1;
                else if (c == '[' && _line[_at..].IndexOf("](") is > 0 and var middle && _line[(_at + middle)..].IndexOf(')') is > 0 and var last)
                {
                    end = _at + middle + last + 1;
                    type = "url";
                }
                if (end < 0)
                {
                    _at++;
                    continue;
                }
                Add(_at, end, type);
                _at = end;
            }
            return LineState.Start;
        }

        private readonly LineState Diff()
        {
            if (_line.Length == 0) return LineState.Start;
            string? type = _line[0] switch
            {
                '+' => _line.StartsWith("+++") ? "keyword" : "inserted",
                '-' => _line.StartsWith("---") ? "keyword" : "deleted",
                '@' => "function",
                'd' when _line.StartsWith("diff ") => "keyword",
                'i' when _line.StartsWith("index ") => "comment",
                '#' => "comment",
                _ => null,
            };
            if (type is not null) Add(0, _line.Length, type);
            return LineState.Start;
        }

        private LineState Yaml(LineState state)
        {
            int indent = _line.Length - _line.TrimStart().Length;
            // A "|" or ">" scalar goes on while lines are indented deeper than its key.
            if (state.Language == "|" && (indent > state.Depth || _line.Trim().IsEmpty))
            {
                Add(0, _line.Length, "string");
                return state;
            }
            while (_at < _line.Length && (char.IsWhiteSpace(_line[_at]) || _line[_at] is '-' && (_at + 1 == _line.Length || _line[_at + 1] == ' ')))
            {
                if (_line[_at] == '-') Add(_at, _at + 1, "punctuation");
                _at++;
            }
            if (Starts("---") || Starts("..."))
            {
                Add(_at, _line.Length, "important");
                return LineState.Start;
            }
            int colon = KeyEnd();
            if (colon > 0)
            {
                Add(_at, colon, "atrule");
                Add(colon, colon + 1, "punctuation");
                _at = colon + 1;
            }
            var value = _line[_at..].Trim();
            if (value.Length > 0 && value[0] is '|' or '>' && value.Length <= 3)
            {
                Add(_at, _line.Length, "punctuation");
                return LineState.Start with { Language = "|", Depth = indent };
            }
            Value();
            return LineState.Start;
        }

        private readonly int KeyEnd()
        {
            if (_at < _line.Length && _line[_at] is '#' or '{' or '[') return -1;
            for (int i = _at; i < _line.Length; i++)
            {
                if (_line[i] is '"' or '\'' && i == _at)
                {
                    int close = _line[(i + 1)..].IndexOf(_line[i]);
                    if (close < 0) return -1;
                    i += close + 1;
                }
                else if (_line[i] == ':' && (i + 1 == _line.Length || char.IsWhiteSpace(_line[i + 1]))) return i;
                else if (_line[i] == '#' && i > 0 && _line[i - 1] == ' ') return -1;
            }
            return -1;
        }

        /// <summary>Scalars of YAML, TOML and INI: strings, numbers, booleans, comments and punctuation.</summary>
        private void Value()
        {
            while (_at < _line.Length)
            {
                char c = _line[_at];
                if (char.IsWhiteSpace(c))
                {
                    _at++;
                    continue;
                }
                int start = _at;
                if (c == '#' && (_at == 0 || char.IsWhiteSpace(_line[_at - 1])))
                {
                    Add(_at, _line.Length, "comment");
                    _at = _line.Length;
                }
                else if (c is '"' or '\'')
                {
                    _at++;
                    while (_at < _line.Length && _line[_at] != c) _at += _line[_at] == '\\' && c == '"' ? 2 : 1;
                    _at = Math.Min(_line.Length, _at + 1);
                    Add(start, _at, "string");
                }
                else if (c is '[' or ']' or '{' or '}' or ',' or ':' or '=') Add(_at, ++_at, "punctuation");
                else if (c is '&' or '*' or '!')
                {
                    while (++_at < _line.Length && !char.IsWhiteSpace(_line[_at])) { }
                    Add(start, _at, "important");
                }
                else
                {
                    while (++_at < _line.Length && !char.IsWhiteSpace(_line[_at]) && _line[_at] is not (',' or ']' or '}' or ':')) { }
                    var word = _line[start.._at];
                    if (grammar.Words.ContainsKey(word.ToString().ToLowerInvariant())) Add(start, _at, "boolean");
                    else if (double.TryParse(word, System.Globalization.CultureInfo.InvariantCulture, out _)) Add(start, _at, "number");
                }
            }
        }

        private LineState Ini()
        {
            var trimmed = _line.TrimStart();
            _at = _line.Length - trimmed.Length;
            if (trimmed.IsEmpty) return LineState.Start;
            if (trimmed[0] is '#' or ';' or '!')
            {
                Add(_at, _line.Length, "comment");
                return LineState.Start;
            }
            if (trimmed[0] == '[' && !trimmed.Contains('=') && trimmed.Contains(']'))
            {
                Add(_at, _line.Length, "class-name");
                return LineState.Start;
            }
            int equals = _line.IndexOf('=');
            if (equals < 0) equals = _line.IndexOf(':');
            if (equals > 0)
            {
                Add(_at, equals, "property");
                Add(equals, equals + 1, "punctuation");
                _at = equals + 1;
            }
            Value();
            return LineState.Start;
        }

        private LineState Latex()
        {
            while (_at < _line.Length)
            {
                char c = _line[_at];
                int start = _at++;
                if (c == '\\')
                {
                    if (_at < _line.Length && char.IsLetter(_line[_at])) while (_at < _line.Length && char.IsLetter(_line[_at])) _at++;
                    else if (_at < _line.Length) _at++;
                    Add(start, _at, "function");
                }
                else if (c == '%')
                {
                    Add(start, _line.Length, "comment");
                    _at = _line.Length;
                }
                else if (char.IsAsciiDigit(c))
                {
                    while (_at < _line.Length && (char.IsAsciiDigit(_line[_at]) || _line[_at] == '.')) _at++;
                    Add(start, _at, "number");
                }
                else if (c is '{' or '}' or '[' or ']' or '&' or '$') Add(start, _at, "punctuation");
                else if (c is '^' or '_' or '=' or '+' or '-' or '<' or '>' or '/' or '|') Add(start, _at, "operator");
            }
            return LineState.Start;
        }

        private readonly LineState Http()
        {
            int space = _line.IndexOf(' '), colon = _line.IndexOf(':');
            if (_line.StartsWith("HTTP/") || space > 0 && _line[..space].IndexOfAnyExceptInRange('A', 'Z') < 0)
            {
                Add(0, Math.Max(space, 0), "keyword");
                Add(space + 1, _line.Length, "url");
            }
            else if (colon > 0)
            {
                Add(0, colon, "property");
                Add(colon, colon + 1, "punctuation");
            }
            return LineState.Start;
        }
    }
}
