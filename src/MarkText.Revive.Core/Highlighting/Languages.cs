using System.Collections.Frozen;
using System.Reflection;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Highlighting;

internal enum GrammarKind { Code, Markup, Css, Markdown, Diff, Yaml, Ini, Latex, Http }

internal readonly record struct StringRule(string Open, string Close, bool Multiline, bool Escapes, string Class = "string", bool LineStartOnly = false);

/// <summary>What the lexer needs to know about a language. Read from the table in Resources/languages.txt.</summary>
internal sealed class Grammar
{
    public required string Name { get; init; }
    public GrammarKind Kind { get; init; }
    public FrozenDictionary<string, string> Words { get; init; } = FrozenDictionary<string, string>.Empty;
    public string[] LineComments { get; init; } = [];
    public (string Open, string Close, bool Nested)[] BlockComments { get; init; } = [];
    public StringRule[] Strings { get; init; } = [];
    public string IdentifierExtra { get; init; } = "_";
    public bool IgnoreCase { get; init; }
    public bool HasRegex { get; init; }
    public bool HasPreprocessor { get; init; }
    public bool HasDecorators { get; init; }
    public bool HasVariables { get; init; }
    public bool HasFunctions { get; init; } = true;
    public bool HasClassNames { get; init; }
    public bool HasKeys { get; init; }
    public bool HasMarkup { get; init; }
}

/// <summary>Languages with syntax highlighting.</summary>
public static class Languages
{
    private static readonly Dictionary<string, Grammar> s_grammars = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> s_aliases = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<(string Id, string Title)> s_all = [];

    static Languages()
    {
        using var reader = new StreamReader(InlineText.Resource("languages.txt"));
        var words = new Dictionary<string, Dictionary<string, string>>();
        Dictionary<string, string>? fields = null;
        while (true)
        {
            string? line = reader.ReadLine();
            if (line is null || line.StartsWith('['))
            {
                if (fields is not null) Add(fields, words);
                if (line is null) break;
                var names = line.Trim('[', ']').Split(' ', 2);
                fields = new Dictionary<string, string> { ["id"] = names[0], ["title"] = names[1] };
                continue;
            }
            int equals = line.IndexOf('=');
            if (equals <= 0 || line[0] == '#') continue;
            string key = line[..equals];
            fields![key] = fields.TryGetValue(key, out string? before) ? before + " " + line[(equals + 1)..] : line[(equals + 1)..];
        }
    }

    private static void Add(Dictionary<string, string> fields, Dictionary<string, Dictionary<string, string>> inherited)
    {
        string id = fields["id"];
        s_all.Add((id, fields["title"]));
        foreach (string alias in Split("alias")) s_aliases[alias] = id;
        var words = new Dictionary<string, string>();
        foreach (string parent in Split("base")) foreach (var pair in inherited[parent]) words[pair.Key] = pair.Value;
        foreach (var (field, type) in ((string, string)[])[("keywords", "keyword"), ("builtins", "builtin"), ("types", "class-name"), ("constants", "boolean")])
            foreach (string word in Split(field)) words[word] = type;
        inherited[id] = words;
        bool ignoreCase = Has("ignorecase");
        s_grammars[id] = new Grammar
        {
            Name = id,
            Kind = fields.TryGetValue("kind", out string? kind) ? Enum.Parse<GrammarKind>(kind, true) : GrammarKind.Code,
            Words = words.ToFrozenDictionary(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal),
            LineComments = Split("line"),
            BlockComments = [.. Split("block").Select(static b => b.Split('…')).Select(static b => (b[0], b[1], b.Length > 2))],
            Strings = [.. Split("strings").Select(ParseString).OrderByDescending(static s => s.Open.Length)],
            IdentifierExtra = "_" + fields.GetValueOrDefault("ident", ""),
            IgnoreCase = ignoreCase, HasRegex = Has("regex"), HasPreprocessor = Has("preprocessor"), HasDecorators = Has("decorators"),
            HasVariables = Has("variables"), HasFunctions = !Has("nofunctions"), HasClassNames = Has("classnames"), HasKeys = Has("keys"), HasMarkup = Has("jsx"),
        };

        string[] Split(string field) => fields.TryGetValue(field, out string? value) ? value.Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        bool Has(string flag) => fields.TryGetValue("flags", out string? flags) && flags.Split(' ').Contains(flag);
    }

    /// <summary>"m" spans lines, "r" is raw, "x" is a regular expression, "c" a character, "t" a template, "l" only opens at the start of a line.</summary>
    private static StringRule ParseString(string text)
    {
        var parts = text.Split('…');
        string flags = parts.Length > 2 ? parts[2] : string.Empty;
        return new StringRule(parts[0], parts.Length > 1 && parts[1].Length > 0 ? parts[1] : parts[0], flags.Contains('m'), !flags.Contains('r'),
            flags.Contains('x') ? "regex" : flags.Contains('c') ? "char" : "string", flags.Contains('l'));
    }

    /// <summary>Identifier and display name of every language, for the language selector.</summary>
    public static IReadOnlyList<(string Id, string Title)> All => s_all;

    public static string Canonical(string name) => s_aliases.TryGetValue(name, out string? id) ? id : name.ToLowerInvariant();

    public static bool IsKnown(string name) => s_grammars.ContainsKey(Canonical(name));

    internal static Grammar? Find(string name) => s_grammars.GetValueOrDefault(Canonical(name));

    /// <summary>Languages that match what the user typed, best matches first.</summary>
    public static IEnumerable<(string Id, string Title)> Search(string text)
    {
        if (text.Length == 0) return s_all;
        return s_all.Select(l => (Language: l, Rank: Rank(l.Id, l.Title))).Where(static r => r.Rank < 9).OrderBy(static r => r.Rank).Select(static r => r.Language);

        int Rank(string id, string title)
        {
            if (id.Equals(text, StringComparison.OrdinalIgnoreCase) || Canonical(text) == id) return 0;
            if (id.StartsWith(text, StringComparison.OrdinalIgnoreCase) || title.StartsWith(text, StringComparison.OrdinalIgnoreCase)) return 1;
            foreach (var alias in s_aliases) if (alias.Value == id && alias.Key.StartsWith(text, StringComparison.OrdinalIgnoreCase)) return 2;
            return title.Contains(text, StringComparison.OrdinalIgnoreCase) || id.Contains(text, StringComparison.OrdinalIgnoreCase) ? 3 : 9;
        }
    }
}
