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

    /// <summary>What the window does. The switches undo one part of <see cref="Shell.WindowSurface"/> each.</summary>
    private readonly record struct Way(string Name, bool KeepsPicture, bool Fills, bool HasGround, bool IsPrepared = false, bool Waits = false, bool FillsAll = false, bool IsDark = false);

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
            Way[] ways =
            [
                new("WindowChrome", false, false, false), new("dark frame", false, false, false, IsDark: true), new("fill everything", true, true, true, FillsAll: true),
                new("surface", true, true, true), new("wait", false, false, false, Waits: true), new("surface, wait", true, true, true, Waits: true),
                new("prepared", true, true, true, IsPrepared: true), new("prepared, wait", true, true, true, IsPrepared: true, Waits: true),
            ];
            var still = Film(desk, ways[^1], moves: false);
            Console.WriteLine($"     {"still",-16} {still}");
            // One after the other and again, because the pictures depend on chance.
            for (int i = 0; i < 2; i++)
                foreach (var way in ways)
                    Console.WriteLine($"     {way.Name,-16} {Film(desk, way, moves: true)}");
        }
        finally
        {
            backdrop.Close();
            foreach (var other in others) other.Show();
        }
    }

    /// <summary>Numbers of pictures: all, with black, with white, with an empty window, with the wrong color in the side bar.</summary>
    private sealed record Result(int All, int Black, int White, int Empty, int Side, int MostWrong, double Step, double Open, double LongestOpen, string Worst)
    {
        public override string ToString() => $"{All} pictures: {Black} with black, {White} with white, {Empty} empty, {Side} with a wrong side bar, {MostWrong} pixels at most, step {Step:0.0} ms, of these behind the frame {Open:0.0}, at most {LongestOpen:0.0}{Worst}";
    }

    /// <summary>Changes the size in small steps, as dragging the lower right corner does, and looks for wrong pixels on the screen.</summary>
    private static Result Film(Desk desk, Way way, bool moves)
    {
        nint handle = new WindowInteropHelper(desk.Window).Handle;
        var background = desk.Services.Theme.Background;
        long changed = 0;
        var source = HwndSource.FromHwnd(handle)!;
        var theme = source.CompositionTarget!.BackgroundColor;
        if (!way.HasGround) source.CompositionTarget.BackgroundColor = Colors.Transparent;
        source.AddHook(Undo);
        if (way.IsDark) Shell.Ui.ApplyFrame(desk.Window, true);
        SetWindowPos(handle, 0, 0, 0, SmallWidth, SmallHeight, 0x0014);
        Desk.Pause(400);

        int side = (int)(desk.Window.SideBar.ActualWidth * VisualTreeHelper.GetDpi(desk.Window).DpiScaleX) - 8;
        uint text = Number(background), sideColor = Number(desk.Services.Theme["sideBarBgColor"].Over(background));
        int all = 0, withBlack = 0, withWhite = 0, empty = 0, withSide = 0, most = 0, steps = 0, width = SmallWidth, height = SmallHeight;
        string worst = "";
        List<double> whole = [], open = [];
        bool isDone = false;
        var camera = new Thread(() =>
        {
            nint screen = GetDC(0), memory = CreateCompatibleDC(screen);
            var header = new BitmapHeader { Size = sizeof(BitmapHeader), Width = ScreenWidth, Height = -ScreenHeight, Planes = 1, BitCount = 32 };
            nint bitmap = CreateDIBSection(screen, header, 0, out uint* pixels, 0, 0), old = SelectObject(memory, bitmap);
            while (!Volatile.Read(ref isDone))
            {
                BitBlt(memory, 0, 0, ScreenWidth, ScreenHeight, screen, 0, 0, 0x00CC0020);
                GdiFlush();
                int black = 0, white = 0, ink = 0, wrongSide = 0;
                for (int y = 0; y < ScreenHeight; y++)
                {
                    uint* line = pixels + y * ScreenWidth;
                    for (int x = 0; x < ScreenWidth; x++)
                    {
                        uint pixel = line[x] & 0xFFFFFF;
                        if (pixel == 0) black++;
                        else if (pixel == 0xFFFFFF) white++;
                        else if (pixel == text && x < side) wrongSide++;
                        // This part of the window is there at every size.
                        else if (x < SmallWidth && y < SmallHeight && pixel != text && pixel != sideColor && pixel != 0xFF00FF) ink++;
                    }
                }
                all++;
                // A few come from the edges of letters and from the shadow of the window.
                if (black > 400) withBlack++;
                if (white > 400) withWhite++;
                if (wrongSide > 400) withSide++;
                if (ink < 5000) empty++;
                int wrong = black + white + wrongSide + (ink < 5000 ? SmallWidth * SmallHeight : 0);
                if (wrong <= Math.Max(400, most)) continue;
                most = wrong;
                worst = $"\n        at step {Volatile.Read(ref steps)}, {Volatile.Read(ref width)} × {Volatile.Read(ref height)}, black {black}, white {white}, content {ink}\n" + Sketch(pixels, text, sideColor);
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
                whole.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                open.Add(Stopwatch.GetElapsedTime(changed).TotalMilliseconds);
            }
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.Background);
            Thread.Sleep(5);
        }
        SendMessage(handle, ExitSizeMove, 0, 0);
        Volatile.Write(ref isDone, true);
        camera.Join();
        source.RemoveHook(Undo);
        if (way.IsDark) Shell.Ui.ApplyFrame(desk.Window, desk.Services.Theme.IsDark);
        source.CompositionTarget.BackgroundColor = theme;
        return new Result(all, withBlack, withWhite, empty, withSide, most, moves ? whole.Average() : 0, moves ? open.Average() : 0, moves ? open.Max() : 0, worst);

        static uint Number(Core.Theming.Rgba color) => (uint)(color.R << 16 | color.G << 8 | color.B);

        nint Undo(nint window, int message, nint wParam, nint lParam, ref bool handled)
        {
            switch (message)
            {
                case CalculateSize when wParam != 0:
                    var area = *(Area*)lParam;
                    if (way.IsPrepared && moves)
                    {
                        double scale = VisualTreeHelper.GetDpi(desk.Window).DpiScaleX;
                        var size = new Size((area.Right - area.Left) / scale, (area.Bottom - area.Top) / scale);
                        desk.Window.Measure(size);
                        desk.Window.Arrange(new Rect(size));
                        desk.Window.UpdateLayout();
                    }
                    if (way.Waits) _ = DwmFlush();
                    changed = Stopwatch.GetTimestamp();
                    if (way.KeepsPicture) break;
                    handled = true;
                    return 0x0300;
                case EraseBackground when way.FillsAll:
                    _ = GetClientRect(window, out var all);
                    nint brush = CreateSolidBrush(background.R | background.G << 8 | background.B << 16);
                    _ = FillRect(wParam, all, brush);
                    _ = DeleteObject(brush);
                    handled = true;
                    return 1;
                case EraseBackground when !way.Fills:
                    handled = true;
                    return 1;
            }
            return 0;
        }
    }

    /// <summary>The picture in letters, for the log: # black, W white, . text area, s side bar, m what is behind the window, x other.</summary>
    private static string Sketch(uint* pixels, uint text, uint sideColor)
    {
        const int Cell = 20;
        var sketch = new StringBuilder();
        for (int y = Cell / 2; y < ScreenHeight; y += Cell)
        {
            sketch.Append("        ");
            for (int x = Cell / 2; x < ScreenWidth; x += Cell)
            {
                uint pixel = pixels[y * ScreenWidth + x] & 0xFFFFFF;
                sketch.Append(pixel switch { 0 => '#', 0xFFFFFF => 'W', 0xFF00FF => 'm', _ => pixel == text ? '.' : pixel == sideColor ? 's' : 'x' });
            }
            sketch.Append('\n');
        }
        return sketch.ToString().TrimEnd('\n');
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
    [LibraryImport("dwmapi.dll")] private static partial int DwmFlush();
    [LibraryImport("user32.dll")] private static partial int GetClientRect(nint window, out Area area);
    [LibraryImport("user32.dll")] private static partial int FillRect(nint dc, in Area area, nint brush);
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
