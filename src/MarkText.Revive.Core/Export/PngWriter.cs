using System.Buffers.Binary;
using System.IO.Compression;

namespace MarkText.Revive.Core.Export;

/// <summary>
/// Writes an opaque picture row by row. A picture of a long document has hundreds of megabytes before it is packed, so it
/// never exists as a whole in memory.
/// </summary>
public sealed class PngWriter : IDisposable
{
    private static readonly uint[] s_table = Table();

    private readonly Stream _stream;
    private readonly Chunks _chunks;
    private readonly ZLibStream _packed;
    private readonly int _width, _height;
    private byte[] _above;
    private byte[] _row;
    private readonly byte[][] _filtered;
    private int _written;

    /// <param name="scale">Pixels for a unit of 1/96 inch, so that programs show the picture in its intended size.</param>
    public PngWriter(Stream stream, int width, int height, double scale)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        (_stream, _width, _height) = (stream, width, height);
        (_above, _row) = (new byte[3 * width], new byte[3 * width]);
        _filtered = [new byte[3 * width + 1], new byte[3 * width + 1], new byte[3 * width + 1]];
        for (byte i = 0; i < 3; i++) _filtered[i][0] = i;
        stream.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        (header[8], header[9]) = (8, 2);
        Chunk(stream, "IHDR"u8, header);
        Chunk(stream, "sRGB"u8, [0]);
        Span<byte> size = stackalloc byte[9];
        int perMetre = (int)Math.Round(96 * scale / 0.0254);
        BinaryPrimitives.WriteInt32BigEndian(size, perMetre);
        BinaryPrimitives.WriteInt32BigEndian(size[4..], perMetre);
        size[8] = 1;
        Chunk(stream, "pHYs"u8, size);
        _chunks = new Chunks(stream);
        _packed = new ZLibStream(_chunks, CompressionLevel.Optimal, leaveOpen: true);
    }

    /// <param name="pixels">Rows of four bytes for each pixel: blue, green, red and one that is not looked at.</param>
    public void Write(ReadOnlySpan<byte> pixels, int stride, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rows, _height - _written);
        for (int y = 0; y < rows; y++)
        {
            var source = pixels.Slice(y * stride, 4 * _width);
            for (int x = 0, at = 0; at < source.Length; x += 3, at += 4) (_row[x], _row[x + 1], _row[x + 2]) = (source[at + 2], source[at + 1], source[at]);
            _packed.Write(Best());
            (_above, _row) = (_row, _above);
        }
        _written += rows;
    }

    /// <summary>The row as it is, as differences to the pixel before, or to the one above. The smallest numbers pack best.</summary>
    private byte[] Best()
    {
        var (plain, before, above) = (_filtered[0], _filtered[1], _filtered[2]);
        long sumPlain = 0, sumBefore = 0, sumAbove = 0;
        for (int i = 0; i < _row.Length; i++)
        {
            byte value = _row[i], left = (byte)(value - (i < 3 ? 0 : _row[i - 3])), up = (byte)(value - _above[i]);
            (plain[i + 1], before[i + 1], above[i + 1]) = (value, left, up);
            sumPlain += value < 128 ? value : 256 - value;
            sumBefore += left < 128 ? left : 256 - left;
            sumAbove += up < 128 ? up : 256 - up;
        }
        return sumAbove <= sumBefore && sumAbove <= sumPlain ? above : sumBefore <= sumPlain ? before : plain;
    }

    public void Finish()
    {
        if (_written != _height) throw new InvalidOperationException($"{_written} of {_height} rows");
        _packed.Dispose();
        _chunks.Flush();
        Chunk(_stream, "IEND"u8, []);
    }

    public void Dispose() => _packed.Dispose();

    private static void Chunk(Stream stream, ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        stream.Write(number);
        stream.Write(name);
        stream.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Check(Check(uint.MaxValue, name), data));
        stream.Write(number);
    }

    private static uint Check(uint sum, ReadOnlySpan<byte> data)
    {
        foreach (byte value in data) sum = s_table[(byte)(sum ^ value)] ^ sum >> 8;
        return sum;
    }

    private static uint[] Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? 0xEDB88320 ^ value >> 1 : value >> 1;
            table[i] = value;
        }
        return table;
    }

    /// <summary>Puts what is written into chunks of the picture data.</summary>
    private sealed class Chunks(Stream stream) : Stream
    {
        private readonly byte[] _buffer = new byte[1 << 17];
        private int _count;

        public override void Write(ReadOnlySpan<byte> data)
        {
            while (data.Length > 0)
            {
                int part = Math.Min(data.Length, _buffer.Length - _count);
                data[..part].CopyTo(_buffer.AsSpan(_count));
                data = data[part..];
                if ((_count += part) == _buffer.Length) Flush();
            }
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Flush()
        {
            if (_count > 0) Chunk(stream, "IDAT"u8, _buffer.AsSpan(0, _count));
            _count = 0;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
