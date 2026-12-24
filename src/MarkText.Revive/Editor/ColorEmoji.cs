using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace MarkText.Revive.Editor;

/// <summary>
/// Emoji in color. WPF only draws the outlines of color fonts, so Direct2D paints each emoji once into a small picture,
/// which the text then shows like any other character.
/// </summary>
internal static unsafe partial class ColorEmoji
{
    internal sealed record Glyph(BitmapSource Picture, double Advance, double Ascent, double Left, double Width, double Height);

    private readonly record struct Key(string Text, float Pixels, uint Color);

    private const string Font = "Segoe UI Emoji";
    private const int Most = 3000;

    // Characters outside of the emoji planes that are pictures unless they say otherwise.
    private const string Pictures = "⌚⌛⏩⏪⏫⏬⏰⏳◽◾☔☕♈♉♊♋♌♍♎♏♐♑♒♓♿⚓⚡⚪⚫⚽⚾⛄⛅⛎⛔⛪⛲⛳⛵⛺⛽✅✊✋✨❌❎❓❔❕❗➕➖➗➰➿⬛⬜⭐⭕";
    private static readonly SearchValues<char> s_hints = SearchValues.Create(Pictures + "\uD83C\uD83D\uD83E\uFE0F");

    private static readonly Lock s_lock = new();
    private static readonly Dictionary<Key, Glyph?> s_glyphs = [];
    private static nint s_direct2D, s_directWrite;
    private static bool s_isBroken;

    /// <summary>Next emoji of a text at or behind an index, as it is typed: with its variation, skin tone and joined parts.</summary>
    public static bool Find(string text, int from, int to, out int start, out int length)
    {
        start = length = 0;
        while (from < to)
        {
            int hit = text.AsSpan(from, to - from).IndexOfAny(s_hints);
            if (hit < 0) return false;
            start = from + hit;
            if (text[start] == '\uFE0F')
            {
                // The sign before asks for its picture: "❤️" or "1️⃣".
                if (start == from)
                {
                    from++;
                    continue;
                }
                start -= start - 2 >= from && char.IsLowSurrogate(text[start - 1]) ? 2 : 1;
            }
            length = Math.Min(StringInfo.GetNextTextElementLength(text.AsSpan(start, to - start)), 64);
            if (length > 0 && !text.AsSpan(start, length).Contains('\uFE0E')) return true;
            from = start + Math.Max(length, 1);
        }
        return false;
    }

    /// <summary>The picture of an emoji, or null where only plain text can show it.</summary>
    /// <param name="size">Font size in units of WPF.</param>
    public static Glyph? Get(string emoji, double size, double pixelsPerDip, Color color)
    {
        var key = new Key(emoji, MathF.Round((float)(size * pixelsPerDip), 1), (uint)(color.R << 16 | color.G << 8 | color.B));
        lock (s_lock)
        {
            if (s_glyphs.TryGetValue(key, out var known)) return known;
            if (s_glyphs.Count >= Most) s_glyphs.Clear();
            Glyph? glyph = null;
            if (!s_isBroken && key.Pixels is > 1 and < 1000)
            {
                try { glyph = Paint(key, pixelsPerDip); }
                catch (Exception e) when (e is COMException or DllNotFoundException or EntryPointNotFoundException or OutOfMemoryException) { s_isBroken = true; }
            }
            return s_glyphs[key] = glyph;
        }
    }

    // ---- Direct2D ----------------------------------------------------------------------------------------------

    [LibraryImport("d2d1.dll")] private static partial int D2D1CreateFactory(int type, in Guid id, nint options, out nint factory);
    [LibraryImport("dwrite.dll")] private static partial int DWriteCreateFactory(int type, in Guid id, out nint factory);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateDIBSection(nint dc, in BitmapHeader header, uint usage, out nint bits, nint section, uint offset);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint item);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint item);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, Used, Important, Palette;
    }

    [StructLayout(LayoutKind.Sequential)] private struct TargetProperties { public int Type, Format, AlphaMode; public float DpiX, DpiY; public int Usage, MinLevel; }
    [StructLayout(LayoutKind.Sequential)] private struct TextMetrics { public float Left, Top, Width, FullWidth, Height, LayoutWidth, LayoutHeight; public int BidiDepth, Lines; }
    [StructLayout(LayoutKind.Sequential)] private struct LineMetrics { public int Length, Trailing, Newline; public float Height, Baseline; public int IsTrimmed; }
    [StructLayout(LayoutKind.Sequential)] private struct Overhang { public float Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct PointF { public float X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct ColorF { public float R, G, B, A; }
    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    /// <summary>A method of a COM object by its place in the interface.</summary>
    private static void* Method(nint item, int index) => (*(void***)item)[index];

    private static void Release(nint item)
    {
        if (item != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Method(item, 2))(item);
    }

    private static Glyph? Paint(Key key, double pixelsPerDip)
    {
        if (s_direct2D == 0)
        {
            Check(D2D1CreateFactory(1, new Guid("06152247-6f50-465a-9245-118bfd3b6007"), 0, out s_direct2D));
            Check(DWriteCreateFactory(0, new Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48"), out s_directWrite));
        }
        nint format = 0, layout = 0, target = 0, brush = 0, dc = 0, bitmap = 0, before = 0;
        try
        {
            fixed (char* font = Font, locale = "en-us", text = key.Text)
            {
                // IDWriteFactory: CreateTextFormat, CreateTextLayout
                Check(((delegate* unmanaged[Stdcall]<nint, char*, nint, int, int, int, float, char*, nint*, int>)Method(s_directWrite, 15))(s_directWrite, font, 0, 400, 0, 5, key.Pixels, locale, &format));
                Check(((delegate* unmanaged[Stdcall]<nint, char*, int, nint, float, float, nint*, int>)Method(s_directWrite, 18))(s_directWrite, text, key.Text.Length, format, 10_000, 10_000, &layout));
            }
            TextMetrics metrics;
            LineMetrics line;
            Overhang overhang;
            int lines;
            // IDWriteTextLayout: GetLineMetrics, GetMetrics, GetOverhangMetrics
            Check(((delegate* unmanaged[Stdcall]<nint, LineMetrics*, int, int*, int>)Method(layout, 59))(layout, &line, 1, &lines));
            Check(((delegate* unmanaged[Stdcall]<nint, TextMetrics*, int>)Method(layout, 60))(layout, &metrics));
            Check(((delegate* unmanaged[Stdcall]<nint, Overhang*, int>)Method(layout, 61))(layout, &overhang));
            int left = Overhanging(overhang.Left), top = Overhanging(overhang.Top);
            int width = (int)MathF.Ceiling(metrics.FullWidth) + left + Overhanging(overhang.Right + 10_000 - metrics.FullWidth), height = (int)MathF.Ceiling(metrics.Height) + top + 1;
            if (metrics.FullWidth <= 0 || width > 8000 || height > 8000) return null;

            dc = CreateCompatibleDC(0);
            var header = new BitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
            bitmap = CreateDIBSection(dc, header, 0, out nint bits, 0, 0);
            if (bitmap == 0) return null;
            before = SelectObject(dc, bitmap);

            var properties = new TargetProperties { Format = 87, AlphaMode = 1, DpiX = 96, DpiY = 96 };
            // ID2D1Factory: CreateDCRenderTarget, ID2D1DCRenderTarget: BindDC
            Check(((delegate* unmanaged[Stdcall]<nint, TargetProperties*, nint*, int>)Method(s_direct2D, 16))(s_direct2D, &properties, &target));
            var bounds = new Bounds { Right = width, Bottom = height };
            Check(((delegate* unmanaged[Stdcall]<nint, nint, Bounds*, int>)Method(target, 57))(target, dc, &bounds));
            var color = new ColorF { R = (key.Color >> 16) / 255f, G = (key.Color >> 8 & 255) / 255f, B = (key.Color & 255) / 255f, A = 1 };
            var clear = new ColorF();
            // ID2D1RenderTarget: CreateSolidColorBrush, SetTextAntialiasMode, BeginDraw, Clear, DrawTextLayout, EndDraw
            Check(((delegate* unmanaged[Stdcall]<nint, ColorF*, nint, nint*, int>)Method(target, 8))(target, &color, 0, &brush));
            ((delegate* unmanaged[Stdcall]<nint, int, void>)Method(target, 34))(target, 2);
            ((delegate* unmanaged[Stdcall]<nint, void>)Method(target, 48))(target);
            ((delegate* unmanaged[Stdcall]<nint, ColorF*, void>)Method(target, 47))(target, &clear);
            const int EnableColorFont = 4;
            ((delegate* unmanaged[Stdcall]<nint, PointF, nint, nint, int, void>)Method(target, 28))(target, new PointF { X = left, Y = top }, layout, brush, EnableColorFont);
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)Method(target, 49))(target, 0, 0));

            var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, bits, width * height * 4, width * 4);
            picture.Freeze();
            return new Glyph(picture, metrics.FullWidth / pixelsPerDip, (line.Baseline + top) / pixelsPerDip, left / pixelsPerDip, width / pixelsPerDip, height / pixelsPerDip);
        }
        finally
        {
            Release(brush);
            Release(target);
            Release(layout);
            Release(format);
            if (before != 0) SelectObject(dc, before);
            if (bitmap != 0) DeleteObject(bitmap);
            if (dc != 0) DeleteDC(dc);
        }

        static int Overhanging(float value) => (int)MathF.Ceiling(Math.Clamp(value, 0, 200)) + 1;
    }
}
