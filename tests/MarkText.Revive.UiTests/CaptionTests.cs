using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MarkText.Revive.Shell;

namespace MarkText.Revive.UiTests;

/// <summary>The caption that the program draws itself, and what the system still has to do with it.</summary>
internal static partial class CaptionTests
{
    private const int Style = -16, ExtendedStyle = -20, SystemMenuStyle = 0x00080000, TopmostStyle = 0x00000008;
    private const int SystemCommand = 0x0112;

    private static nint Handle(Desk desk) => new WindowInteropHelper(desk.Window).Handle;
    private static TitleBar Bar(Desk desk) => Desk.Find<TitleBar>(desk.Window).Single();
    private static ButtonBase Named(Desk desk, string key) => Desk.Find<ButtonBase>(Bar(desk)).Single(b => AutomationProperties.GetName(b) == desk.Services[key]);
    private static bool HasStyle(Desk desk, int index, int style) => (GetWindowLongPtr(Handle(desk), index) & style) != 0;

    /// <summary>
    /// The system paints window buttons into its frame, and Mica lets them through. With the style that brings them back the
    /// test shows that it can see them.
    /// </summary>
    [UiTest]
    private static void NoButtonsOfTheSystemShowThroughMica()
    {
        using var desk = new Desk(static s => s.Preferences.Set("mica", true));
        desk.Open("a.md", "# Title\n");
        desk.Window.Width = 900;
        desk.Window.Topmost = true;
        desk.Window.Activate();
        var panel = (UIElement)VisualTreeHelper.GetParent(Named(desk, "titleBar.close"));
        foreach (string theme in (string[])["light", "one-dark"])
        {
            desk.Services.Preferences.Set("theme", theme);
            var whole = Picture(desk, "caption-" + theme);
            Check.That(Ink(whole) > 60, "our own buttons are not in the picture");
            panel.Opacity = 0;
            int now = Ink(Picture(desk, "caption-hidden-" + theme));
            var style = GetWindowLongPtr(Handle(desk), Style);
            SetStyle(desk, style | SystemMenuStyle);
            int before = Ink(Picture(desk, "caption-before-" + theme));
            SetStyle(desk, style);
            panel.Opacity = 1;
            Console.WriteLine($"     {theme}, Mica {(Backdrop.IsSupported ? "on" : "is not supported")}: {before} pixels of other buttons before, {now} now");
            Check.That(now == 0, "something else is drawn where our buttons are");
            Check.That(before > 60 || !Backdrop.IsSupported, "the test does not see the buttons of the system");
        }
    }

    [UiTest]
    private static void TheWindowPinHasAButton()
    {
        using var desk = new Desk(static s => s.Preferences.Set("language", "zh-CN"));
        desk.Open("a.md", "# Title\n");
        desk.Window.Activate();
        desk.Window.FocusEditor();
        Desk.Wait(() => desk.Window.View!.IsKeyboardFocusWithin, "the focus");
        var pin = (ToggleButton)Named(desk, "menu.window.alwaysOnTop");
        Check.Equal("总是在最前面", AutomationProperties.GetName(pin), "name");
        Check.That(pin.IsChecked == false && !HasStyle(desk, ExtendedStyle, TopmostStyle), "pinned from the start");
        Input.Click(pin);
        Check.That(pin.IsChecked == true && desk.Window.Topmost && HasStyle(desk, ExtendedStyle, TopmostStyle), "not pinned by a click");
        Check.That(desk.Window.View!.IsKeyboardFocusWithin, "the text lost the keyboard");
        Check.That(desk.Window.Commands["window.toggle-always-on-top"].IsChecked?.Invoke() == true, "the menu does not know");
        Desk.Shot("caption-pinned", 1200, 200);
        PreferencesWindow.Open(desk.Window);
        var preferences = Application.Current.Windows.OfType<PreferencesWindow>().Single();
        Desk.Pause(100);
        Check.That(IsAbove(new WindowInteropHelper(preferences).Handle, Handle(desk)), "the preferences are behind the pinned window");
        preferences.Close();
        desk.Run("window.toggle-always-on-top");
        Check.That(pin.IsChecked == false && !desk.Window.Topmost && !HasStyle(desk, ExtendedStyle, TopmostStyle), "the command does not reach the button");
        desk.Services.Preferences.Set("language", "en");
        Desk.Pause(100);
        Check.Equal("Always on Top", AutomationProperties.GetName(pin), "name in English");
        Check.Equal("Minimize", (string)Named(desk, "titleBar.minimize").ToolTip, "tooltip in English");
    }

    [UiTest]
    private static void TheTitleShowsThePathAsWished()
    {
        // The screen of a build server is only 1024 pixels wide, so the whole path must be short enough for that.
        using var desk = new Desk(folder: Path.Combine(Path.GetTempPath(), "revive-test-" + Environment.ProcessId));
        const string Name = "notes of a day.md";
        desk.Open(Name, "# Title\n");
        var bar = Bar(desk);
        var path = Desk.Find<TextBlock>(bar).Single(static t => t.TextTrimming == TextTrimming.CharacterEllipsis);
        var clip = Desk.Find<Border>(bar).Single(b => b.ClipToBounds && b.IsAncestorOf(path));
        string all = Path.Combine(desk.Folder, Name).Replace("\\", "/", StringComparison.Ordinal);
        Check.Equal("full", desk.Services.Preferences.String("titleBarPath"), "mode of a new installation");
        foreach (string mode in (string[])["full", "name", "auto"])
        {
            desk.Services.Preferences.Set("titleBarPath", mode);
            List<string> shown = [];
            foreach (int width in (int[])[1020, 740, 550, 1020])
            {
                desk.Window.Width = width;
                Desk.Pause(60);
                shown.Add(string.Concat(path.Inlines.OfType<Run>().Select(static r => r.Text)).Replace("  ›  ", "/", StringComparison.Ordinal).Replace("\u2068", "", StringComparison.Ordinal).Replace("\u2069", "", StringComparison.Ordinal));
                var bounds = path.TransformToAncestor(clip).TransformBounds(new Rect(path.RenderSize));
                Check.That(bounds.Left >= 0 && bounds.Right <= clip.ActualWidth + 0.5, $"the path is cut at {width}: {bounds} in {clip.ActualWidth}");
                double buttons = Named(desk, "menu.window.alwaysOnTop").TransformToAncestor(bar).Transform(default).X;
                Check.That(clip.TransformToAncestor(bar).Transform(new Point(clip.ActualWidth, 0)).X <= buttons, $"the path is under the buttons at {width}");
                Desk.Shot($"caption-{mode}-{width}", 1020, 60);
            }
            Console.WriteLine($"     {mode}: {string.Join(" | ", shown)}");
            Check.That(shown[0] == (mode == "name" ? Name : all) && shown[3] == shown[0], $"{mode} in a wide window");
            Check.That(mode == "full" ? shown[1].StartsWith("…/", StringComparison.Ordinal) && all.EndsWith(shown[1][1..], StringComparison.Ordinal) : shown[1] == Name, $"{mode} in a narrow window");
            Check.Equal(Name, shown[2], $"{mode} in the smallest window");
        }
        desk.Run("file.new-tab");
        Desk.Pause(60);
        Check.That(path.Inlines.OfType<Run>().Single().Text == desk.Window.ActiveTab!.Title, "a new tab keeps the old title");
    }

    /// <summary>All this is work of the system, which must not depend on the buttons that it lost.</summary>
    [UiTest]
    private static void TheCaptionStillMovesMaximizesAndCloses()
    {
        using var desk = new Desk();
        desk.Open("a.md", "# Title\n");
        var window = desk.Window;
        (window.Width, window.Height) = (700, 450);
        window.Activate();
        Desk.Pause(100);
        var bar = Bar(desk);
        var empty = new Point(bar.ActualWidth - 215, 16);
        Input.DragWindow(bar, empty, new Vector(60, 40));
        Check.That(Math.Abs(window.Left - 60) < 30 && Math.Abs(window.Top - 40) < 30, $"moved to {window.Left}, {window.Top}");
        Input.DragWindow(bar, new Point(bar.ActualWidth - 2, 200), new Vector(50, 0));
        Check.That(Math.Abs(window.Width - 750) < 30, $"the edge gives a width of {window.Width}");
        Input.Click(bar, empty, times: 2);
        Desk.Wait(() => window.WindowState == WindowState.Maximized, "a double click to maximize", 3000);
        Input.Click(bar, new Point(bar.ActualWidth - 215, 16), times: 2);
        Desk.Wait(() => window.WindowState == WindowState.Normal, "a double click to restore", 3000);
        Desk.Pause(300);

        foreach (var (command, state) in ((int, WindowState)[])[(0xF030, WindowState.Maximized), (0xF020, WindowState.Minimized), (0xF120, WindowState.Maximized), (0xF120, WindowState.Normal)])
        {
            PostMessage(Handle(desk), SystemCommand, command, 0);
            Desk.Wait(() => window.WindowState == state, $"{state} after {command:X}", 3000);
        }
        window.ToggleFullScreen();
        Desk.Pause(100);
        Check.That(!Named(desk, "menu.window.alwaysOnTop").IsVisible, "the pin is there in full screen");
        window.ToggleFullScreen();
        Desk.Pause(100);
        Check.That(Named(desk, "menu.window.alwaysOnTop").IsVisible && Named(desk, "titleBar.close").IsVisible, "the buttons did not come back");
        Check.That(!HasStyle(desk, Style, SystemMenuStyle), "the buttons of the system came back");

        Input.Click(Named(desk, "titleBar.minimize"));
        Desk.Wait(() => window.WindowState == WindowState.Minimized, "the button to minimize", 3000);
        window.WindowState = WindowState.Normal;
        window.Activate();
        Desk.Pause(300);
        bool isClosed = false;
        window.Closed += (_, _) => isClosed = true;
        Input.Press(Key.F4, Key.LeftAlt);
        Desk.Wait(() => isClosed, "Alt+F4", 3000);
    }

    [UiTest]
    private static void TheSystemMenuStillOpens()
    {
        using var desk = new Desk();
        desk.Open("a.md", "# Title\n");
        desk.Window.Activate();
        desk.Window.FocusEditor();
        Desk.Pause(100);
        var bar = Bar(desk);
        Look("Alt+Space", () => Input.Press(Key.Space, Key.LeftAlt));
        Look("a right click", () => Input.Click(bar, new Point(bar.ActualWidth - 240, 16), isRight: true));
        Look("the task bar", () => SendMessage(Handle(desk), 0x0313, 0, 200 << 16 | 300));

        // The menu has a loop of its own that does not return until it is closed.
        void Look(string way, Action open)
        {
            int items = -1;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (_, _) =>
            {
                nint menu = FindWindow("#32768", 0);
                if (menu == 0 || IsWindowVisible(menu) == 0) return;
                timer.Stop();
                items = GetMenuItemCount(SendMessage(menu, 0x01E1, 0, 0));
                Desk.Shot("caption-menu", 1200, 300);
                EndMenu();
            };
            timer.Start();
            open();
            long start = Environment.TickCount64;
            while (items < 0 && Environment.TickCount64 - start < 3000) Desk.Pause(50);
            timer.Stop();
            Check.That(items >= 6, $"{way} opens a menu with {items} items");
        }
    }

    private static bool IsAbove(nint upper, nint lower)
    {
        for (nint window = GetWindow(lower, 3); window != 0; window = GetWindow(window, 3)) if (window == upper) return true;
        return false;
    }

    private static void SetStyle(Desk desk, nint style)
    {
        _ = SetWindowLongPtr(Handle(desk), Style, style);
        _ = SetWindowPos(Handle(desk), 0, 0, 0, 0, 0, 0x0037);
    }

    /// <summary>The buttons of the caption as they are on the screen, without the path before them and the thin line around the window.</summary>
    private static BitmapSource Picture(Desk desk, string name)
    {
        Desk.Pause(500);
        var bar = Bar(desk);
        const int Width = 180;
        var corner = bar.PointToScreen(new Point(bar.ActualWidth - Width - 2, 2));
        nint screen = GetDC(0), memory = CreateCompatibleDC(screen), bitmap = CreateCompatibleBitmap(screen, Width, 29), old = SelectObject(memory, bitmap);
        BitBlt(memory, 0, 0, Width, 29, screen, (int)corner.X, (int)corner.Y, 0x00CC0020);
        SelectObject(memory, old);
        var source = new FormatConvertedBitmap(Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()), PixelFormats.Bgr24, null, 0);
        DeleteObject(bitmap);
        DeleteDC(memory);
        _ = ReleaseDC(0, screen);
        // Not everybody who reads the log of a build server can get at its pictures.
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        Console.WriteLine($"     {name}.png: {Convert.ToBase64String(stream.ToArray())}");
        return source;
    }

    /// <summary>Number of pixels that differ clearly from the ground, which has only a slow change of color with Mica.</summary>
    private static int Ink(BitmapSource picture)
    {
        int stride = picture.PixelWidth * 3, count = 0;
        var pixels = new byte[stride * picture.PixelHeight];
        picture.CopyPixels(pixels, stride, 0);
        for (int i = 0; i < pixels.Length; i++) if (i % 3 == 1 && Math.Abs(pixels[i] - pixels[1]) > 24) count++;
        return count;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetWindowLongPtr(nint window, int index);
    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static partial nint SetWindowLongPtr(nint window, int index, nint value);
    [LibraryImport("user32.dll")] private static partial int SetWindowPos(nint window, nint after, int x, int y, int width, int height, int flags);
    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")] private static partial nint SendMessage(nint window, int message, nint wParam, nint lParam);
    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")] private static partial int PostMessage(nint window, int message, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] private static partial nint GetWindow(nint window, int command);
    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindow(string kind, nint title);
    [LibraryImport("user32.dll")] private static partial int IsWindowVisible(nint window);
    [LibraryImport("user32.dll")] private static partial int GetMenuItemCount(nint menu);
    [LibraryImport("user32.dll")] private static partial int EndMenu();
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleBitmap(nint dc, int width, int height);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint item);
    [LibraryImport("gdi32.dll")] private static partial int BitBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, int operation);
    [LibraryImport("gdi32.dll")] private static partial int DeleteObject(nint item);
    [LibraryImport("gdi32.dll")] private static partial int DeleteDC(nint dc);
}
