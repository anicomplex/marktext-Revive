using System.Text;

namespace MarkText.Revive.Core.IO;

/// <summary>Encodings under the identifiers that the original application stores in its preferences.</summary>
public static class Encodings
{
    private static readonly (string Id, string Name, int CodePage)[] s_all =
    [
        ("utf8", "UTF-8", 65001), ("utf16be", "UTF-16 BE", 1201), ("utf16le", "UTF-16 LE", 1200), ("utf32be", "UTF-32 BE", 12001),
        ("utf32le", "UTF-32 LE", 12000), ("ascii", "Western (ISO 8859-1)", 28591), ("latin3", "Western (ISO 8859-3)", 28593),
        ("iso885915", "Western (ISO 8859-15)", 28605), ("cp1252", "Western (Windows 1252)", 1252), ("arabic", "Arabic (ISO 8859-6)", 28596),
        ("cp1256", "Arabic (Windows 1256)", 1256), ("latin4", "Baltic (ISO 8859-4)", 28594), ("cp1257", "Baltic (Windows 1257)", 1257),
        ("iso88592", "Central European (ISO 8859-2)", 28592), ("windows1250", "Central European (Windows 1250)", 1250),
        ("cp866", "Cyrillic (CP 866)", 866), ("iso88595", "Cyrillic (ISO 8859-5)", 28595), ("koi8r", "Cyrillic (KOI8-R)", 20866),
        ("koi8u", "Cyrillic (KOI8-U)", 21866), ("cp1251", "Cyrillic (Windows 1251)", 1251), ("iso885913", "Estonian (ISO 8859-13)", 28603),
        ("greek", "Greek (ISO 8859-7)", 28597), ("cp1253", "Greek (Windows 1253)", 1253), ("hebrew", "Hebrew (ISO 8859-8)", 28598),
        ("cp1255", "Hebrew (Windows 1255)", 1255), ("latin5", "Turkish (ISO 8859-9)", 28599), ("cp1254", "Turkish (Windows 1254)", 1254),
        ("gb2312", "Simplified Chinese (GB2312)", 936), ("gb18030", "Simplified Chinese (GB18030)", 54936), ("gbk", "Simplified Chinese (GBK)", 936),
        ("big5", "Traditional Chinese (Big5)", 950), ("shiftjis", "Japanese (Shift JIS)", 932), ("eucjp", "Japanese (EUC-JP)", 51932),
        ("euckr", "Korean (EUC-KR)", 949),
    ];

    static Encodings() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static IEnumerable<(string Id, string Name)> All => s_all.Select(static e => (e.Id, e.Name));

    public static string NameOf(string id) => s_all.FirstOrDefault(e => e.Id == id).Name ?? id;

    public static bool IsUnicode(string id) => id.StartsWith("utf", StringComparison.Ordinal);

    public static Encoding Get(string id)
    {
        int page = s_all.FirstOrDefault(e => e.Id == id).CodePage;
        return page == 0 ? new UTF8Encoding(false) : page == 65001 ? new UTF8Encoding(false) : Encoding.GetEncoding(page);
    }

    public static byte[] Bom(string id) => id switch
    {
        "utf8" => [0xEF, 0xBB, 0xBF],
        "utf16le" => [0xFF, 0xFE],
        "utf16be" => [0xFE, 0xFF],
        "utf32le" => [0xFF, 0xFE, 0, 0],
        "utf32be" => [0, 0, 0xFE, 0xFF],
        _ => [],
    };

    public static int BomLength(ReadOnlySpan<byte> bytes, string id)
    {
        var bom = Bom(id);
        return bom.Length > 0 && bytes.StartsWith(bom) ? bom.Length : 0;
    }

    public static (string Id, int BomLength) Detect(ReadOnlySpan<byte> bytes, bool guess)
    {
        foreach (string id in (ReadOnlySpan<string>)["utf32le", "utf32be", "utf8", "utf16le", "utf16be"])
            if (BomLength(bytes, id) is > 0 and var length) return (id, length);
        if (!guess || System.Text.Unicode.Utf8.IsValid(bytes)) return (LooksLikeUtf16(bytes) ?? "utf8", 0);
        return (LooksLikeUtf16(bytes) ?? GuessLegacy(bytes.Length > 1 << 20 ? bytes[..(1 << 20)] : bytes), 0);
    }

    private static string? LooksLikeUtf16(ReadOnlySpan<byte> bytes)
    {
        int length = Math.Min(bytes.Length, 4096) & ~1;
        if (length < 4) return null;
        int even = 0, odd = 0;
        for (int i = 0; i < length; i += 2)
        {
            if (bytes[i] == 0) even++;
            if (bytes[i + 1] == 0) odd++;
        }
        if (odd > length / 5 && even <= length / 100) return "utf16le";
        if (even > length / 5 && odd <= length / 100) return "utf16be";
        return null;
    }

    /// <summary>
    /// Scores multi-byte encodings by the share of characters that are frequent in the languages they were made for.
    /// Text that fits none of them is taken for the ANSI code page of the system.
    /// </summary>
    private static string GuessLegacy(ReadOnlySpan<byte> bytes)
    {
        (string Id, double Score) best = ("", 0.35);
        Consider("gb18030", Score(bytes, static b => b is >= 0x81 and <= 0xFE, static b => b is >= 0x40 and <= 0xFE and not 0x7F,
            static (l, t) => l is >= 0xB0 and <= 0xD7 && t >= 0xA1 || l is 0xA1 or 0xA3 && t >= 0xA1));
        Consider("big5", Score(bytes, static b => b is >= 0x81 and <= 0xFE, static b => b is >= 0x40 and <= 0x7E or >= 0xA1 and <= 0xFE,
            static (l, t) => l is >= 0xA4 and <= 0xC6 or 0xA1) * 0.97);
        Consider("shiftjis", Score(bytes, static b => b is >= 0x81 and <= 0x9F or >= 0xE0 and <= 0xFC, static b => b is >= 0x40 and <= 0xFC and not 0x7F,
            static (l, t) => l is 0x82 && t >= 0x9F || l is 0x83 && t <= 0x96 || l is 0x81 or >= 0x88 and <= 0x97, single: static b => b is >= 0xA1 and <= 0xDF));
        Consider("eucjp", Score(bytes, static b => b is >= 0xA1 and <= 0xFE or 0x8E, static b => b >= 0xA1,
            static (l, t) => l is 0xA4 && t <= 0xF3) * 1.9);
        // Hangul uses a part of the range of common Chinese characters, so text that never leaves it is Korean.
        double korean = Score(bytes, static b => b is >= 0xA1 and <= 0xFE, static b => b >= 0xA1, static (l, t) => l is >= 0xB0 and <= 0xC8);
        Consider("euckr", korean > 0.97 ? 1.1 : korean * 0.9);
        if (best.Id.Length > 0) return best.Id;
        int system = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
        return s_all.FirstOrDefault(e => e.CodePage == system && e.CodePage != 65001).Id ?? "cp1252";

        void Consider(string id, double score)
        {
            if (score > best.Score) best = (id, score);
        }
    }

    private static double Score(ReadOnlySpan<byte> bytes, Func<byte, bool> lead, Func<byte, bool> trail, Func<byte, byte, bool> frequent, Func<byte, bool>? single = null)
    {
        int pairs = 0, hits = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] < 0x80) continue;
            if (single?.Invoke(bytes[i]) == true) continue;
            if (!lead(bytes[i])) return 0;
            if (i + 1 >= bytes.Length) break;
            // A four-byte GB18030 character has a digit in second place.
            if (bytes[i + 1] is >= 0x30 and <= 0x39 && i + 3 < bytes.Length && bytes[i + 2] >= 0x81)
            {
                i += 3;
                continue;
            }
            if (!trail(bytes[i + 1])) return 0;
            pairs++;
            if (frequent(bytes[i], bytes[i + 1])) hits++;
            i++;
        }
        return pairs == 0 ? 0 : (double)hits / pairs;
    }
}
