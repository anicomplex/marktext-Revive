using System.Text.Json;
using System.Text.Json.Nodes;
using MarkText.Revive.Core.Editing;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Settings;

/// <summary>
/// Preferences under the keys of the original application, so its file can be taken over as it is. Unknown keys survive,
/// and only values that differ from the defaults are written.
/// </summary>
public sealed class Preferences
{
    private static readonly JsonObject s_defaults = Defaults();
    private static readonly JsonSerializerOptions s_indented = new() { WriteIndented = true };

    private readonly JsonObject _values = [];
    private readonly string? _path;

    public Preferences(string? path = null)
    {
        _path = path;
        if (path is not null && File.Exists(path)) Merge(Read(path));
    }

    /// <summary>Raised with the changed key, or null when many changed at once.</summary>
    public event Action<string?>? Changed;

    private static JsonObject Defaults()
    {
        using var stream = InlineText.Resource("preference.json");
        var defaults = JsonNode.Parse(stream)!.AsObject();
        using var own = InlineText.Resource("preference-revive.json");
        foreach (var pair in JsonNode.Parse(own)!.AsObject()) defaults[pair.Key] = pair.Value?.DeepClone();
        return defaults;
    }

    public static IEnumerable<string> Keys => s_defaults.Select(static p => p.Key);

    private static JsonObject Read(string path)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            // A damaged file must not keep the application from starting. Keep it for the user to look at.
            try { File.Copy(path, path + ".broken", overwrite: true); }
            catch (IOException) { }
            return [];
        }
    }

    private void Merge(JsonObject source)
    {
        foreach (var pair in source)
        {
            if (s_defaults.TryGetPropertyValue(pair.Key, out var fallback) && !SameType(pair.Value, fallback)) continue;
            _values[pair.Key] = pair.Value?.DeepClone();
        }
    }

    private static bool SameType(JsonNode? value, JsonNode? fallback)
    {
        if (value is null || fallback is null) return value is null == fallback is null;
        var (a, b) = (value.GetValueKind(), fallback.GetValueKind());
        return a == b || a is JsonValueKind.True or JsonValueKind.False && b is JsonValueKind.True or JsonValueKind.False;
    }

    private JsonNode? Node(string key) => _values.TryGetPropertyValue(key, out var value) ? value : s_defaults[key];

    /// <summary>Whether the user has another value than the one this comes with.</summary>
    public bool IsChanged(string key) => _values.ContainsKey(key);

    public T Get<T>(string key) => Node(key) is { } node ? node.Deserialize<T>()! : default!;
    public bool Is(string key) => Node(key)?.GetValueKind() == JsonValueKind.True;
    public string String(string key) => Node(key)?.ToString() ?? string.Empty;
    public int Int(string key) => (int)Number(key);
    public double Number(string key) => Node(key) is JsonValue value && value.GetValueKind() == JsonValueKind.Number ? value.GetValue<double>()
        : double.TryParse(Node(key)?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out double parsed) ? parsed : 0;
    public string[] List(string key) => Node(key) is JsonArray array ? [.. array.Select(static n => n?.ToString() ?? string.Empty)] : [];

    public void Set<T>(string key, T value)
    {
        var node = JsonSerializer.SerializeToNode(value);
        if (JsonNode.DeepEquals(Node(key), node)) return;
        if (s_defaults.TryGetPropertyValue(key, out var fallback) && JsonNode.DeepEquals(fallback, node)) _values.Remove(key);
        else _values[key] = node;
        Save();
        Changed?.Invoke(key);
    }

    public void Toggle(string key) => Set(key, !Is(key));

    /// <summary>The values of this moment, for work on another thread.</summary>
    public Preferences Copy()
    {
        var copy = new Preferences();
        copy.Merge(_values);
        return copy;
    }

    public void Reset()
    {
        _values.Clear();
        Save();
        Changed?.Invoke(null);
    }

    public void Save()
    {
        if (_path is null) return;
        try { TextFile.WriteAtomic(_path, JsonSerializer.SerializeToUtf8Bytes(_values, s_indented)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Takes over the preferences of the original application the first time this one starts.</summary>
    /// <param name="only">Takes nothing but these, when there are any.</param>
    public bool ImportFrom(string originalPath, params string[] only)
    {
        if (!File.Exists(originalPath)) return false;
        var values = Read(originalPath);
        if (only.Length > 0) foreach (string key in values.Select(static p => p.Key).Except(only).ToArray()) values.Remove(key);
        Merge(values);
        foreach (string key in _values.Select(static p => p.Key).ToArray())
            if (s_defaults.TryGetPropertyValue(key, out var fallback) && JsonNode.DeepEquals(fallback, _values[key])) _values.Remove(key);
        Save();
        Changed?.Invoke(null);
        return true;
    }

    // ---- Typed views -------------------------------------------------------------------------------------------

    public MarkdownOptions Markdown => new()
    {
        Footnotes = Is("footnote"), TexMathDollars = Is("texMathDollars"), TexMathGfm = Is("texMathGfm"),
        TexMathSingleBackslash = Is("texMathSingleBackslash"), TexMathDoubleBackslash = Is("texMathDoubleBackslash"),
        SuperSubScript = Is("superSubScript"), Highlight = Is("highlightSyntax"), InlineDiff = Is("inlineDiff"), GitHubAlerts = Is("githubAlerts"),
        FancyLists = Is("fancyLists"), MultilineQuotes = Is("multilineBlockquote"),
    };

    public EditorSettings Editor => new()
    {
        TabSize = Math.Clamp(Int("tabSize"), 1, 8),
        BulletMarker = String("bulletListMarker") is [var bullet, ..] ? bullet : '-',
        OrderDelimiter = String("orderListDelimiter") is [var delimiter, ..] ? delimiter : '.',
        PreferLooseListItem = Is("preferLooseListItem"),
        AutoCheck = Is("autoCheck"),
        ListIndentation = String("listIndentation") switch { "dfm" or "tab" => 0, var spaces => int.TryParse(spaces, out int count) ? Math.Clamp(count, 1, 4) : 1 },
        PreferSetextHeadings = String("preferHeadingStyle") == "setext",
        FrontMatterType = String("frontmatterType"),
        AutoPairBracket = Is("autoPairBracket"), AutoPairMarkdown = Is("autoPairMarkdownSyntax"), AutoPairQuote = Is("autoPairQuote"),
        SmartPunctuation = Is("smartPunctuation"),
        SoftBreakAsSpace = Is("softNewlineAsSpace"), RenderHtml = Is("isHtmlEnabled"),
    };

    public FileFormat NewFile => new()
    {
        Encoding = String("defaultEncoding"),
        LineEnding = String("endOfLine") switch { "lf" => LineEnding.Lf, "crlf" => LineEnding.CrLf, _ => OperatingSystem.IsWindows() ? LineEnding.CrLf : LineEnding.Lf },
    };
}
