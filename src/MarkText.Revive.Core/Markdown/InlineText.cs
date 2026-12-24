using System.Globalization;
using System.Text;

namespace MarkText.Revive.Core.Markdown;

public readonly record struct EmojiInfo(string Emoji, string[] Aliases, string Description, string Category, string[] Tags);

/// <summary>Character references, backslash escapes and the emoji table.</summary>
public static class InlineText
{
    private static readonly Lazy<Dictionary<string, string>> s_entities = new(LoadEntities);
    private static readonly Lazy<EmojiInfo[]> s_emoji = new(LoadEmoji);
    private static readonly Lazy<Dictionary<string, string>> s_emojiByAlias = new(() =>
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var info in s_emoji.Value) foreach (string alias in info.Aliases) map.TryAdd(alias, info.Emoji);
        return map;
    });

    public static IReadOnlyList<EmojiInfo> Emoji => s_emoji.Value;

    public static string? EmojiFor(ReadOnlySpan<char> alias) =>
        s_emojiByAlias.Value.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(alias, out string? emoji) ? emoji : null;

    internal static Stream Resource(string name) =>
        typeof(InlineText).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"Missing resource {name}");

    private static Dictionary<string, string> LoadEntities()
    {
        var map = new Dictionary<string, string>(2200, StringComparer.Ordinal);
        using var reader = new StreamReader(Resource("entities.txt"));
        while (reader.ReadLine() is { } line)
        {
            string[] parts = line.Split(' ');
            var value = new StringBuilder();
            for (int i = 1; i < parts.Length; i++) value.Append(char.ConvertFromUtf32(int.Parse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
            map[parts[0]] = value.ToString();
        }
        return map;
    }

    private static EmojiInfo[] LoadEmoji()
    {
        var list = new List<EmojiInfo>(1900);
        using var reader = new StreamReader(Resource("emoji.tsv"));
        while (reader.ReadLine() is { } line)
        {
            string[] f = line.Split('\t');
            list.Add(new EmojiInfo(f[0], f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries), f[2], f[3], f[4].Split(',', StringSplitOptions.RemoveEmptyEntries)));
        }
        return [.. list];
    }

    /// <summary>Decodes a character reference at <paramref name="start"/>. Returns its source length, or 0.</summary>
    public static int DecodeEntity(ReadOnlySpan<char> s, int start, out string decoded)
    {
        decoded = string.Empty;
        if (start + 2 >= s.Length || s[start] != '&') return 0;
        int i = start + 1;
        if (s[i] == '#')
        {
            i++;
            bool hex = i < s.Length && s[i] is 'x' or 'X';
            if (hex) i++;
            int digits = i, value = 0;
            while (i < s.Length && i - digits < 8 && (hex ? char.IsAsciiHexDigit(s[i]) : char.IsAsciiDigit(s[i])))
            {
                value = value * (hex ? 16 : 10) + (char.IsAsciiDigit(s[i]) ? s[i] - '0' : (s[i] | 32) - 'a' + 10);
                i++;
            }
            int count = i - digits;
            if (count == 0 || count > (hex ? 6 : 7) || i >= s.Length || s[i] != ';') return 0;
            decoded = value == 0 || value > 0x10FFFF || value is >= 0xD800 and <= 0xDFFF ? "\uFFFD" : char.ConvertFromUtf32(value);
            return i + 1 - start;
        }
        int nameStart = i;
        while (i < s.Length && i - nameStart < 40 && char.IsAsciiLetterOrDigit(s[i])) i++;
        if (i == nameStart || i >= s.Length || s[i] != ';') return 0;
        if (!s_entities.Value.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(s[nameStart..i], out string? found)) return 0;
        decoded = found;
        return i + 1 - start;
    }

    public static string Unescape(string text)
    {
        if (text.AsSpan().IndexOfAny('\\', '&') < 0) return text;
        var builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && LinkSyntax.IsEscapable(text[i + 1])) builder.Append(text[++i]);
            else if (text[i] == '&' && DecodeEntity(text, i, out string decoded) is > 0 and var length)
            {
                builder.Append(decoded);
                i += length - 1;
            }
            else builder.Append(text[i]);
        }
        return builder.ToString();
    }
}
