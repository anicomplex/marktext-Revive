using System.Buffers.Binary;

namespace MarkText.Revive.Core.Export;

/// <summary>Cuts a font down to the glyphs that a document uses. Glyph numbers stay the same.</summary>
public static class TrueTypeSubset
{
    private static readonly string[] s_copied = ["cvt ", "fpgm", "prep"];

    /// <param name="font">A font file or a collection of fonts.</param>
    /// <returns>Null when the font has no TrueType outlines, or is damaged.</returns>
    public static byte[]? Create(byte[] font, int face, IEnumerable<ushort> glyphs)
    {
        try { return Build(font, face, glyphs); }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException or ArgumentException) { return null; }
    }

    private static byte[]? Build(byte[] font, int face, IEnumerable<ushort> glyphs)
    {
        ushort U16(long at) => BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(checked((int)at)));
        uint U32(long at) => BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(checked((int)at)));
        long directory = U32(0) == 0x74746366 ? U32(12 + 4L * face) : 0;
        var tables = new Dictionary<string, (long Offset, long Length)>();
        for (int i = 0, count = U16(directory + 4); i < count; i++)
        {
            long at = directory + 12 + 16L * i;
            tables[System.Text.Encoding.Latin1.GetString(font, checked((int)at), 4)] = (U32(at + 8), U32(at + 12));
        }
        if (!tables.TryGetValue("glyf", out var outlines) || !tables.TryGetValue("loca", out var locations)) return null;
        var (head, _) = tables["head"];
        var (maxp, _) = tables["maxp"];
        var (hhea, _) = tables["hhea"];
        var (hmtx, _) = tables["hmtx"];
        int total = U16(maxp + 4), wide = U16(hhea + 34);
        bool isLong = U16(head + 50) == 1;
        long Location(int glyph) => isLong ? U32(locations.Offset + 4L * glyph) : 2L * U16(locations.Offset + 2L * glyph);

        // Accented letters are often put together from others, which have to come along.
        var used = new SortedSet<int>();
        var open = new Stack<int>(glyphs.Select(static g => (int)g).Append(0));
        while (open.TryPop(out int glyph))
        {
            if (glyph >= total || !used.Add(glyph)) continue;
            long start = outlines.Offset + Location(glyph), end = outlines.Offset + Location(glyph + 1);
            if (end - start < 10 || (short)U16(start) >= 0) continue;
            for (long at = start + 10; ;)
            {
                int flags = U16(at);
                open.Push(U16(at + 2));
                at += 4 + ((flags & 1) != 0 ? 4 : 2) + ((flags & 8) != 0 ? 2 : (flags & 0x40) != 0 ? 4 : (flags & 0x80) != 0 ? 8 : 0);
                if ((flags & 0x20) == 0) break;
            }
        }

        var glyf = new MemoryStream();
        byte[] loca = new byte[4 * (total + 1)], widths = new byte[4 * total];
        for (int glyph = 0; glyph < total; glyph++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(4 * glyph), (uint)glyf.Length);
            if (!used.Contains(glyph)) continue;
            long start = Location(glyph), end = Location(glyph + 1);
            glyf.Write(font, checked((int)(outlines.Offset + start)), checked((int)(end - start)));
            while (glyf.Length % 4 != 0) glyf.WriteByte(0);
            BinaryPrimitives.WriteUInt16BigEndian(widths.AsSpan(4 * glyph), U16(hmtx + 4L * Math.Min(glyph, wide - 1)));
            BinaryPrimitives.WriteUInt16BigEndian(widths.AsSpan(4 * glyph + 2), U16(glyph < wide ? hmtx + 4L * glyph + 2 : hmtx + 4L * wide + 2L * (glyph - wide)));
        }
        BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(4 * total), (uint)glyf.Length);

        byte[] newHead = font.AsSpan(checked((int)head), 54).ToArray(), newHhea = font.AsSpan(checked((int)hhea), 36).ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(newHead.AsSpan(8), 0);
        BinaryPrimitives.WriteUInt16BigEndian(newHead.AsSpan(50), 1);
        BinaryPrimitives.WriteUInt16BigEndian(newHhea.AsSpan(34), (ushort)total);
        var result = new List<(string Tag, byte[] Data)> { ("glyf", glyf.ToArray()), ("head", newHead), ("hhea", newHhea), ("hmtx", widths), ("loca", loca), ("maxp", Copy("maxp")) };
        foreach (string tag in s_copied) if (tables.ContainsKey(tag)) result.Add((tag, Copy(tag)));
        result.Sort(static (a, b) => string.CompareOrdinal(a.Tag, b.Tag));
        return Assemble(result);

        byte[] Copy(string tag) => font.AsSpan(checked((int)tables[tag].Offset), checked((int)tables[tag].Length)).ToArray();
    }

    private static byte[] Assemble(List<(string Tag, byte[] Data)> tables)
    {
        int power = (int)Math.Log2(tables.Count), offset = 12 + 16 * tables.Count;
        byte[] file = new byte[offset + tables.Sum(static t => (t.Data.Length + 3) & ~3)];
        BinaryPrimitives.WriteUInt32BigEndian(file, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(4), (ushort)tables.Count);
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(6), (ushort)(16 << power));
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(8), (ushort)power);
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(10), (ushort)(16 * tables.Count - (16 << power)));
        int headAt = 0;
        for (int i = 0; i < tables.Count; i++)
        {
            var (tag, data) = tables[i];
            if (tag == "head") headAt = offset;
            data.CopyTo(file, offset);
            var entry = file.AsSpan(12 + 16 * i);
            for (int c = 0; c < 4; c++) entry[c] = (byte)tag[c];
            BinaryPrimitives.WriteUInt32BigEndian(entry[4..], Checksum(file.AsSpan(offset, (data.Length + 3) & ~3)));
            BinaryPrimitives.WriteUInt32BigEndian(entry[8..], (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(entry[12..], (uint)data.Length);
            offset += (data.Length + 3) & ~3;
        }
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(headAt + 8), unchecked(0xB1B0AFBA - Checksum(file)));
        return file;
    }

    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        for (int i = 0; i + 4 <= data.Length; i += 4) sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(data[i..]));
        return sum;
    }
}
