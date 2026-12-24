using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace MarkText.Revive.Core.Export;

/// <summary>Writes the objects of a PDF file one after the other, so a long document never has to be in memory at once.</summary>
public sealed class PdfFile
{
    private readonly Stream _stream;
    private readonly List<long> _offsets = [0];
    private long _position;

    public PdfFile(Stream stream)
    {
        _stream = stream;
        Raw("%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n");
    }

    public int Reserve()
    {
        _offsets.Add(-1);
        return _offsets.Count - 1;
    }

    private void Raw(string text) => Raw(Encoding.Latin1.GetBytes(text));

    private void Raw(ReadOnlySpan<byte> bytes)
    {
        _stream.Write(bytes);
        _position += bytes.Length;
    }

    public int Write(string content, int id = 0)
    {
        if (id == 0) id = Reserve();
        _offsets[id] = _position;
        Raw($"{id} 0 obj\n{content}\nendobj\n");
        return id;
    }

    /// <param name="entries">Entries of the dictionary besides length and filter.</param>
    /// <param name="filter">Names the format of data that is already compressed.</param>
    public int WriteStream(string entries, ReadOnlySpan<byte> data, int id = 0, string? filter = null)
    {
        if (id == 0) id = Reserve();
        if (filter is null)
        {
            filter = "FlateDecode";
            data = Compress(data);
        }
        _offsets[id] = _position;
        Raw($"{id} 0 obj\n<<{entries}/Filter/{filter}/Length {data.Length}>>\nstream\n");
        Raw(data);
        Raw("\nendstream\nendobj\n");
        return id;
    }

    public static byte[] Compress(ReadOnlySpan<byte> data)
    {
        var buffer = new MemoryStream();
        using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(data);
        return buffer.ToArray();
    }

    public void Finish(int catalog, int info)
    {
        long start = _position;
        var table = new StringBuilder();
        table.Append(CultureInfo.InvariantCulture, $"xref\n0 {_offsets.Count}\n0000000000 65535 f \n");
        for (int i = 1; i < _offsets.Count; i++) table.Append(_offsets[i] < 0 ? "0000000000 00000 f \n" : string.Create(CultureInfo.InvariantCulture, $"{_offsets[i]:D10} 00000 n \n"));
        table.Append(CultureInfo.InvariantCulture, $"trailer\n<</Size {_offsets.Count}/Root {catalog} 0 R/Info {info} 0 R>>\nstartxref\n{start}\n%%EOF\n");
        Raw(table.ToString());
        _stream.Flush();
    }

    /// <summary>A number the way PDF reads it: no exponent, no culture, no needless digits.</summary>
    public static string Number(double value)
    {
        if (!double.IsFinite(value)) return "0";
        value = Math.Round(value, 4);
        return value == 0 ? "0" : value.ToString("0.####", CultureInfo.InvariantCulture);
    }

    /// <summary>A text string for titles and addresses, in UTF-16 when it needs to be.</summary>
    public static string Text(string text)
    {
        var builder = new StringBuilder();
        if (text.All(static c => c is >= ' ' and < (char)127))
        {
            builder.Append('(');
            foreach (char c in text)
            {
                if (c is '(' or ')' or '\\') builder.Append('\\');
                builder.Append(c);
            }
            return builder.Append(')').ToString();
        }
        builder.Append("<FEFF");
        foreach (char c in text) builder.Append(CultureInfo.InvariantCulture, $"{(int)c:X4}");
        return builder.Append('>').ToString();
    }

    /// <summary>The table that turns glyphs back into text, for search and copy.</summary>
    public static byte[] ToUnicode(IEnumerable<KeyValuePair<ushort, string>> glyphs, int digits = 4)
    {
        string last = digits == 4 ? "FFFF" : "FF";
        var map = new StringBuilder($"/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo<</Registry(Adobe)/Ordering(UCS)/Supplement 0>>def\n/CMapName/Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<{last.Replace('F', '0')}><{last}>\nendcodespacerange\n");
        foreach (var part in glyphs.OrderBy(static g => g.Key).Chunk(100))
        {
            map.Append(CultureInfo.InvariantCulture, $"{part.Length} beginbfchar\n");
            foreach (var (glyph, text) in part)
            {
                map.Append('<').Append(glyph.ToString("X" + digits, CultureInfo.InvariantCulture)).Append("><");
                foreach (char c in text) map.Append(CultureInfo.InvariantCulture, $"{(int)c:X4}");
                map.Append(">\n");
            }
            map.Append("endbfchar\n");
        }
        map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return Encoding.Latin1.GetBytes(map.ToString());
    }
}
