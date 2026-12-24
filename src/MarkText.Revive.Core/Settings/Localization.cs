using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Settings;

/// <summary>Texts of the user interface, from the translation files of the original application.</summary>
public sealed partial class Localization
{
    /// <summary>Language codes with their own names.</summary>
    public static readonly (string Code, string Name)[] Languages =
    [
        ("en", "English"), ("zh-CN", "简体中文"), ("zh-TW", "繁體中文"), ("es", "Español"), ("fr", "Français"), ("de", "Deutsch"),
        ("it", "Italiano"), ("ja", "日本語"), ("ko", "한국어"), ("nl", "Nederlands"), ("pl", "Polski"), ("pt", "Português"), ("ru", "Русский"), ("tr", "Türkçe"),
    ];

    private readonly Dictionary<string, string> _texts;
    private readonly Dictionary<string, string> _fallback;

    public Localization(string language)
    {
        Language = Array.Exists(Languages, l => l.Code == language) ? language : "en";
        _fallback = Load("en");
        _texts = Language == "en" ? _fallback : Load(Language);
    }

    public string Language { get; }

    /// <summary>The language of the system if there is a translation for it.</summary>
    public static string SystemLanguage()
    {
        var culture = CultureInfo.CurrentUICulture;
        if (culture.TwoLetterISOLanguageName == "zh") return culture.Name.Contains("TW") || culture.Name.Contains("HK") || culture.Name.Contains("Hant") ? "zh-TW" : "zh-CN";
        return Array.Exists(Languages, l => l.Code == culture.TwoLetterISOLanguageName) ? culture.TwoLetterISOLanguageName : "en";
    }

    private static Dictionary<string, string> Load(string language)
    {
        var texts = new Dictionary<string, string>();
        using (var stream = InlineText.Resource($"locale.{language}.json")) Flatten(JsonDocument.Parse(stream).RootElement, string.Empty, texts);
        using (var reader = new StreamReader(InlineText.Resource($"editor.{language}.ts")))
            while (reader.ReadLine() is { } line)
                if (EditorText().Match(line) is { Success: true } match) texts.TryAdd(match.Groups[2].Value, Clean(match.Groups[4].Value.Replace(@"\'", "'", StringComparison.Ordinal)));
        using (var stream = InlineText.Resource("locale-revive.json"))
        {
            var root = JsonDocument.Parse(stream).RootElement;
            if (root.TryGetProperty(language, out var own)) Flatten(own, string.Empty, texts);
        }
        return texts;
    }

    /// <summary>Entries of the language files of the editor component, whose keys are the English texts.</summary>
    [GeneratedRegex("""^\s+(['"])(.+?)\1:\s*(['"])(.*)\3,?\s*$""")]
    private static partial Regex EditorText();

    private static void Flatten(JsonElement element, string prefix, Dictionary<string, string> into)
    {
        foreach (var property in element.EnumerateObject())
        {
            string key = prefix + property.Name;
            if (property.Value.ValueKind == JsonValueKind.Object) Flatten(property.Value, key + ".", into);
            else if (property.Value.ValueKind == JsonValueKind.String) into[key] = Clean(property.Value.GetString()!);
        }
    }

    private static string Clean(string text) => text.Replace("MarkText", "MarkText Revive", StringComparison.Ordinal).Replace("MarkText Revive Revive", "MarkText Revive", StringComparison.Ordinal);

    public string this[string key] => _texts.TryGetValue(key, out string? text) || _fallback.TryGetValue(key, out text) ? text : key;

    public bool Has(string key) => _texts.ContainsKey(key) || _fallback.ContainsKey(key);

    /// <summary>Fills placeholders such as "{name}".</summary>
    public string Format(string key, params ReadOnlySpan<(string Name, object? Value)> values)
    {
        string text = this[key];
        foreach (var (name, value) in values) text = text.Replace("{" + name + "}", value?.ToString(), StringComparison.Ordinal);
        return text;
    }
}
