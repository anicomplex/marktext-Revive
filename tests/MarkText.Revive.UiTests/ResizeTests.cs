using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MarkText.Revive.UiTests;

/// <summary>Looks at the screen while the size of the window changes, as a camera in front of it would.</summary>
internal static unsafe partial class ResizeTests
{
    private const int Largest = 960, Height = 680;

    /// <summary>
    /// The content must stay on the screen at every step, and the side bar must keep its color. Black and white, which the
    /// theme does not have, are only counted, next to the numbers for the behavior of WindowChrome: they depend on the driver.
    /// </summary>
    [UiTest]
    private static void NothingFlashesWhileTheSizeChanges()
    {
        var backdrop = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Background = Brushes.Magenta, Left = 0, Top = 0, Width = 1024, Height = 768 };
        backdrop.Show();
        using var desk = new Desk(static s =>
        {
            s.Preferences.Set("theme", "gruvbox-light");
            s.Preferences.Set("sideBarVisible", true);
        });
        try
        {
            desk.Open("a.md", string.Concat(Enumerable.Repeat("# Title\n\nSome words of a paragraph with **bold** text, 还有中文。\n\n- one\n- two\n\n", 30)));
            desk.Window.Activate();
            Desk.Shot("resize");
            var still = Film(desk, moves: false);
            Console.WriteLine($"     still:             {still}");
            var source = HwndSource.FromHwnd(new WindowInteropHelper(desk.Window).Handle)!;
            var color = source.CompositionTarget!.BackgroundColor;
            // One after the other and again, because the pictures depend on chance.
            for (int i = 0; i < 2; i++)
            {
                source.CompositionTarget.BackgroundColor = Colors.Transparent;
                source.AddHook(LikeWindowChrome);
                Console.WriteLine($"     like WindowChrome: {Film(desk, moves: true)}");
                source.RemoveHook(LikeWindowChrome);
                source.CompositionTarget.BackgroundColor = color;
                var now = Film(desk, moves: true);
                Console.WriteLine($"     now:               {now}");
                Check.That(now.Frames > 20, "too few pictures of the screen");
                Check.That(now.Ink > still.Ink / 2, "the content disappears while the size changes");
                Check.That(now.Side < 2000, "the side bar gets the color of the text area");
            }
        }
        finally { backdrop.Close(); }
    }

    private static nint LikeWindowChrome(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        handled = message == 0x0014 || message == 0x0083 && wParam != 0;
        return message == 0x0083 ? 0x0300 : 1;
    }

    private readonly record struct Result(int Frames, int Flashes, int Black, int White, Int32Rect Worst, int Side, int Ink, string Erased, double Step)
    {
        public override string ToString() => $"{Flashes} of {Frames} pictures with a flash, up to {Side} pixels of the side bar in the color of the text area, at least {Ink} pixels of content, the system erased {Erased}, {Step:0.0} ms for a step" + (Flashes > 0 ? $", worst {Black} black and {White} white pixels in {Worst}" : "");
    }

    /// <summary>Changes the size in small steps, as dragging the lower right corner does, and counts wrong pixels on the screen.</summary>
    private static Result Film(Desk desk, bool moves)
    {
        nint handle = new WindowInteropHelper(desk.Window).Handle;
        int side = (int)(desk.Window.SideBar.ActualWidth * VisualTreeHelper.GetDpi(desk.Window).DpiScaleX) - 8;
        var background = desk.Services.Theme.Background;
        var other = desk.Services.Theme["sideBarBgColor"].Over(background);
        uint sideColor = (uint)(other.R << 16 | other.G << 8 | other.B), text = (uint)(background.R << 16 | background.G << 8 | background.B);
        SetWindowPos(handle, 0, 0, 0, 600, 420, 0x0014);
        Desk.Pause(400);
        bool isDone = false;
        int frames = 0, flashes = 0, mostBlack = 0, mostWhite = 0, mostSide = 0, leastInk = int.MaxValue;
        var worst = Int32Rect.Empty;
        var camera = new Thread(() =>
        {
            nint screen = GetDC(0), memory = CreateCompatibleDC(screen);
            var header = new BitmapHeader { Size = sizeof(BitmapHeader), Width = Largest, Height = -Height, Planes = 1, BitCount = 32 };
            nint bitmap = CreateDIBSection(screen, header, 0, out uint* pixels, 0, 0), old = SelectObject(memory, bitmap);
            while (!Volatile.Read(ref isDone))
            {
                BitBlt(memory, 0, 0, Largest, Height, screen, 0, 0, 0x00CC0020);
                GdiFlush();
                int black = 0, white = 0, wrongSide = 0, ink = 0, left = Largest, top = Height, right = 0, bottom = 0;
                for (int y = 0; y < Height; y++)
                {
                    uint* line = pixels + y * Largest;
                    for (int x = 0; x < Largest; x++)
                    {
                        uint pixel = line[x] & 0xFFFFFF;
                        if (pixel == text && x < side) wrongSide++;
                        // This part is there at every size.
                        if (x < 600 && y < 420 && pixel != text && pixel != sideColor) ink++;
                        if (pixel is not (0 or 0xFFFFFF)) continue;
                        if (pixel == 0) black++;
                        else white++;
                        (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y), Math.Max(bottom, y));
                    }
                }
                frames++;
                mostSide = Math.Max(mostSide, wrongSide);
                leastInk = Math.Min(leastInk, ink);
                // A few come from the antialiasing of letters and from the shadow of the window.
                if (black + white <= 400) continue;
                flashes++;
                if (black + white > mostBlack + mostWhite) (mostBlack, mostWhite, worst) = (black, white, new Int32Rect(left, top, right - left + 1, bottom - top + 1));
            }
            SelectObject(memory, old);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        });
        var erased = new List<double>();
        var source = HwndSource.FromHwnd(handle)!;
        source.AddHook(Watch);
        camera.Start();
        // Only between these messages WPF finishes the picture before the next step, as it does for a real mouse.
        const int EnterSizeMove = 0x0231, ExitSizeMove = 0x0232;
        SendMessage(handle, EnterSizeMove, 0, 0);
        var watch = Stopwatch.StartNew();
        var steps = new List<double>();
        for (int round = 0; round < (moves ? 2 : 1); round++)
        {
            for (int i = 0; i < 60; i++)
            {
                int size = round % 2 == 0 ? i : 60 - i;
                long start = Stopwatch.GetTimestamp();
                if (moves) SetWindowPos(handle, 0, 0, 0, 600 + size * 6, 420 + size * 4, 0x0014);
                steps.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.Background);
                Thread.Sleep(5);
            }
        }
        SendMessage(handle, ExitSizeMove, 0, 0);
        Volatile.Write(ref isDone, true);
        camera.Join();
        source.RemoveHook(Watch);
        return new Result(frames, flashes, mostBlack, mostWhite, worst, mostSide, leastInk, $"{erased.Count} times, up to {erased.DefaultIfEmpty().Max():P0} of the window", steps.Average());

        nint Watch(nint window, int message, nint wParam, nint lParam, ref bool handled)
        {
            if (message == 0x0014 && GetClipBox(wParam, out var part) > 1 && GetClientRect(window, out var all) != 0) erased.Add((part.Right - part.Left) * (double)(part.Bottom - part.Top) / (all.Right * all.Bottom));
            return 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Area { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, Used, Important;
    }

    [LibraryImport("user32.dll")] private static partial int SetWindowPos(nint window, nint after, int x, int y, int width, int height, int flags);
    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")] private static partial nint SendMessage(nint window, int message, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] private static partial int GetClientRect(nint window, out Area area);
    [LibraryImport("gdi32.dll")] private static partial int GetClipBox(nint dc, out Area area);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateDIBSection(nint dc, in BitmapHeader header, uint usage, out uint* pixels, nint section, uint offset);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint item);
    [LibraryImport("gdi32.dll")] private static partial int BitBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, int operation);
    [LibraryImport("gdi32.dll")] private static partial int GdiFlush();
    [LibraryImport("gdi32.dll")] private static partial int DeleteObject(nint item);
    [LibraryImport("gdi32.dll")] private static partial int DeleteDC(nint dc);
}
