using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MarkText.Revive.UiTests;

/// <summary>Looks at the screen while the size of the window changes, as a camera in front of it would.</summary>
internal static unsafe partial class ResizeTests
{
    private const int ScreenWidth = 960, ScreenHeight = 680, SmallWidth = 600, SmallHeight = 420;
    private const int EraseBackground = 0x0014, CalculateSize = 0x0083, EnterSizeMove = 0x0231, ExitSizeMove = 0x0232;
    private const uint Behind = 0xFF00FF;

    /// <summary>What the window does, with <see cref="Shell.WindowSurface"/> or without it.</summary>
    private readonly record struct Way(string Name, bool HasSurface = true, bool IsDark = false, bool HasBrush = false, bool IsGlass = false, bool IsSoft = false, bool IsSpoiled = false);

    [UiTest]
    private static void NothingFlashesWhileTheSizeChanges()
    {
        // Windows of other tests must not be in the picture.
        var others = Application.Current.Windows.OfType<Window>().Where(static w => w.IsVisible).ToList();
        foreach (var other in others) other.Hide();
        var backdrop = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, Background = Brushes.Magenta, Left = 0, Top = 0, Width = 1024, Height = 768 };
        backdrop.Show();
        using var desk = new Desk(static s =>
        {
            s.Preferences.Set("theme", "gruvbox-light");
            s.Preferences.Set("sideBarVisible", true);
        });
        try
        {
            desk.Open("a.md", string.Concat(Enumerable.Repeat("# Title\n\nSome words of a paragraph with **bold** text, 还有中文。\n\n- one\n- two\n\n", 30)));
            desk.Window.Topmost = true;
            desk.Window.Activate();
            Desk.Shot("resize");
            Console.WriteLine($"     drawing in tier {RenderCapability.Tier >> 16}");
            Way[] ways = [new("spoiled", IsSpoiled: true), new("WindowChrome", HasSurface: false), new("surface"), new("other frame", IsDark: true), new("class brush", HasBrush: true), new("glass", IsGlass: true), new("software", IsSoft: true)];
            for (int i = 0; i < 2; i++)
            {
                foreach (string theme in (string[])["gruvbox-light", "one-dark"])
                {
                    desk.Services.Preferences.Set("theme", theme);
                    Desk.Pause(300);
                    var usual = new Dictionary<uint, int>();
                    var still = Film(desk, new Way("still"), false, usual);
                    Console.WriteLine($"     {theme}\n     {"still",-16} {still}");
                    foreach (var way in ways) Console.WriteLine($"     {way.Name,-16} {Film(desk, way, true, usual)}");
                }
            }
        }
        finally
        {
            backdrop.Close();
            foreach (var other in others) other.Show();
        }
    }

    /// <summary>Numbers of pictures: all, with a color that belongs to nothing, with an empty window, with the wrong color in the side bar.</summary>
    private sealed record Result(int All, int Strange, int Empty, int Side, int MostWrong, double Step, string Worst)
    {
        public override string ToString() => $"{All} pictures: {Strange} with a strange color, {Empty} empty, {Side} with a wrong side bar, {MostWrong} pixels at most, step {Step:0.0} ms{Worst}";
    }

    /// <summary>Changes the size in small steps, as dragging the lower right corner does, and looks for wrong pixels on the screen.</summary>
    private static Result Film(Desk desk, Way way, bool moves, Dictionary<uint, int> usual)
    {
        nint handle = new WindowInteropHelper(desk.Window).Handle;
        var background = desk.Services.Theme.Background;
        var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(desk.Window);
        var glass = chrome.GlassFrameThickness;
        nint brush = 0, oldBrush = 0;
        var source = HwndSource.FromHwnd(handle)!;
        var theme = source.CompositionTarget!.BackgroundColor;
        if (way.IsGlass)
        {
            chrome.GlassFrameThickness = new Thickness(-1);
            source.CompositionTarget.BackgroundColor = theme;
        }
        if (way.HasBrush) oldBrush = SetClassLongPtr(handle, -10, brush = CreateSolidBrush(background.R | background.G << 8 | background.B << 16));
        if (!way.HasSurface) source.CompositionTarget.BackgroundColor = Colors.Transparent;
        source.AddHook(Undo);
        if (way.IsDark) Shell.Ui.ApplyFrame(desk.Window, !desk.Services.Theme.IsDark);
        // At the largest size every part of the window shows as much of its color as it ever will.
        SetWindowPos(handle, 0, 0, 0, moves ? SmallWidth : SmallWidth + 360, moves ? SmallHeight : SmallHeight + 240, 0x0014);
        Desk.Pause(400);

        int side = (int)(desk.Window.SideBar.ActualWidth * VisualTreeHelper.GetDpi(desk.Window).DpiScaleX) - 8;
        uint text = Number(background), sideColor = Number(desk.Services.Theme["sideBarBgColor"].Over(background));
        int all = 0, strange = 0, empty = 0, withSide = 0, most = 0, steps = 0, width = SmallWidth, height = SmallHeight;
        string worst = "";
        List<double> whole = [];
        bool isDone = false;
        var camera = new Thread(() =>
        {
            nint screen = GetDC(0), memory = CreateCompatibleDC(screen);
            var header = new BitmapHeader { Size = sizeof(BitmapHeader), Width = ScreenWidth, Height = -ScreenHeight, Planes = 1, BitCount = 32 };
            nint bitmap = CreateDIBSection(screen, header, 0, out uint* pixels, 0, 0), old = SelectObject(memory, bitmap);
            var colors = new Dictionary<uint, int>();
            while (!Volatile.Read(ref isDone))
            {
                BitBlt(memory, 0, 0, ScreenWidth, ScreenHeight, screen, 0, 0, 0x00CC0020);
                GdiFlush();
                int ink = 0, wrongSide = 0;
                colors.Clear();
                for (int y = 0; y < ScreenHeight; y++)
                {
                    uint* line = pixels + y * ScreenWidth;
                    uint last = 0xFF000000;
                    int run = 0;
                    for (int x = 0; x <= ScreenWidth; x++)
                    {
                        uint pixel = x == ScreenWidth ? 0xFF000000 : line[x] & 0xFFFFFF;
                        if (pixel == last) run++;
                        else
                        {
                            // Letters and lines have no runs of one color, a flash has nothing else.
                            if (run >= 5 && last != text && last != sideColor && last != Behind) CollectionsMarshal.GetValueRefOrAddDefault(colors, last, out _) += run;
                            (last, run) = (pixel, 1);
                        }
                        if (pixel == text && x < side) wrongSide++;
                        // This part of the window is there at every size.
                        else if (x < SmallWidth && y < SmallHeight && pixel != text && pixel != sideColor && pixel != Behind) ink++;
                    }
                }
                all++;
                uint color = 0;
                int count = 0;
                foreach (var (found, times) in colors)
                {
                    // Some parts of the window have colors of their own.
                    if (!moves) usual[found] = Math.Max(times, usual.GetValueOrDefault(found));
                    else if (times - usual.GetValueOrDefault(found) is var more && more > count) (color, count) = (found, more);
                }
                if (count > 1200) strange++;
                if (wrongSide > 400) withSide++;
                if (ink < 3000) empty++;
                int wrong = (count > 1200 ? count : 0) + wrongSide + (ink < 3000 ? SmallWidth * SmallHeight : 0);
                if (!moves || wrong <= Math.Max(400, most)) continue;
                most = wrong;
                worst = $"\n        at step {Volatile.Read(ref steps)}, {Volatile.Read(ref width)} × {Volatile.Read(ref height)}, {count} pixels of {color:X6}, content {ink}\n" + Sketch(pixels, text, sideColor, color);
            }
            SelectObject(memory, old);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        });
        camera.Start();
        // Only between these messages WPF finishes the picture before the next step, as it does for a real mouse.
        SendMessage(handle, EnterSizeMove, 0, 0);
        for (int step = 1; step <= 120; step++)
        {
            int size = step <= 60 ? step : 120 - step;
            Volatile.Write(ref steps, step);
            if (moves)
            {
                Volatile.Write(ref width, SmallWidth + size * 6);
                Volatile.Write(ref height, SmallHeight + size * 4);
                long start = Stopwatch.GetTimestamp();
                SetWindowPos(handle, 0, 0, 0, width, height, 0x0014);
                // The test has to see a strip as wide as one step.
                if (way.IsSpoiled && step % 40 == 0)
                {
                    var strip = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true, Background = Brushes.White, Left = 500, Top = 0, Width = 6, Height = 400, MinWidth = 0 };
                    strip.Show();
                    Desk.Pause(40);
                    strip.Close();
                }
                whole.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.Background);
            Thread.Sleep(5);
        }
        SendMessage(handle, ExitSizeMove, 0, 0);
        Desk.Pause(150);
        Volatile.Write(ref isDone, true);
        camera.Join();
        source.RemoveHook(Undo);
        if (way.IsDark) Shell.Ui.ApplyFrame(desk.Window, desk.Services.Theme.IsDark);
        if (way.IsGlass) chrome.GlassFrameThickness = glass;
        if (way.HasBrush)
        {
            SetClassLongPtr(handle, -10, oldBrush);
            _ = DeleteObject(brush);
        }
        source.CompositionTarget.BackgroundColor = theme;
        return new Result(all, strange, empty, withSide, most, moves ? whole.Average() : 0, worst);

        static uint Number(Core.Theming.Rgba color) => (uint)(color.R << 16 | color.G << 8 | color.B);

        nint Undo(nint window, int message, nint wParam, nint lParam, ref bool handled)
        {
            switch (message)
            {
                case EnterSizeMove when way.IsSoft:
                    source.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
                    break;
                case ExitSizeMove when way.IsSoft:
                    source.CompositionTarget.RenderMode = RenderMode.Default;
                    break;
                case CalculateSize when wParam != 0 && !way.HasSurface:
                    handled = true;
                    return 0x0300;
                case EraseBackground when !way.HasSurface:
                    handled = true;
                    return 1;
            }
            return 0;
        }
    }

    /// <summary>The picture in letters, for the log: . text area, s side bar, m what is behind the window, W white, # the worst color, x other.</summary>
    private static string Sketch(uint* pixels, uint text, uint sideColor, uint color)
    {
        const int Cell = 20;
        var sketch = new StringBuilder();
        for (int y = Cell / 2; y < ScreenHeight; y += Cell)
        {
            sketch.Append("        ");
            for (int x = Cell / 2; x < ScreenWidth; x += Cell)
            {
                uint pixel = pixels[y * ScreenWidth + x] & 0xFFFFFF;
                sketch.Append(pixel switch { Behind => 'm', 0xFFFFFF => 'W', _ => pixel == text ? '.' : pixel == sideColor ? 's' : pixel == color ? '#' : 'x' });
            }
            sketch.Append('\n');
        }
        return sketch.ToString().TrimEnd('\n');
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, Used, Important;
    }

    [LibraryImport("user32.dll")] private static partial int SetWindowPos(nint window, nint after, int x, int y, int width, int height, int flags);
    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")] private static partial nint SendMessage(nint window, int message, nint wParam, nint lParam);
    [LibraryImport("user32.dll", EntryPoint = "SetClassLongPtrW")] private static partial nint SetClassLongPtr(nint window, int index, nint value);
    [LibraryImport("gdi32.dll")] private static partial nint CreateSolidBrush(int color);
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
