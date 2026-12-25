using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Shell;
using MarkText.Revive.Core.Theming;

namespace MarkText.Revive.Shell;

/// <summary>
/// Decides what a window shows before WPF has drawn it. While somebody drags its edge, Windows shows every new size at
/// once and WPF follows a moment later. On its own, WindowChrome throws the picture away at every step and leaves the
/// ground transparent, so black or white flashes up. Here the old picture stays, and what is new has the color of the theme.
/// </summary>
internal sealed partial class WindowSurface
{
    private readonly bool _hasOwnCaption;
    private readonly Func<double>? _sideWidth;
    private nint _brush, _sideBrush;
    private int _drawnWidth, _drawnHeight;

    private WindowSurface(Window window, Func<double>? sideWidth) => (_hasOwnCaption, _sideWidth) = (WindowChrome.GetWindowChrome(window) is not null, sideWidth);

    /// <summary>Call it after the chrome was set. Hooks that come later are asked first.</summary>
    /// <param name="sideWidth">Width of the side bar on the left, which has a color of its own.</param>
    public static void Attach(Window window, AppServices services, Func<double>? sideWidth)
    {
        window.SourceInitialized += (_, _) =>
        {
            var source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)!;
            var surface = new WindowSurface(window, sideWidth);
            source.AddHook(surface.OnMessage);
            Follow();
            services.ThemeChanged += Follow;
            window.Closed += (_, _) =>
            {
                services.ThemeChanged -= Follow;
                surface.Release();
            };

            void Follow() => surface.Paint(source, services.Theme);
        };
    }

    private void Release()
    {
        DeleteObject(_brush);
        DeleteObject(_sideBrush);
        _brush = _sideBrush = 0;
    }

    private void Paint(HwndSource source, Theme theme)
    {
        var color = theme.Background;
        int native = Native(color);
        Release();
        _brush = CreateSolidBrush(native);
        _sideBrush = CreateSolidBrush(Native(theme["sideBarBgColor"].Over(color)));
        if (source.CompositionTarget is { } target) target.BackgroundColor = Color.FromRgb(color.R, color.G, color.B);
        const int CaptionColor = 35;
        // Windows 10 does not know this attribute and ignores it.
        if (_hasOwnCaption) _ = DwmSetWindowAttribute(source.Handle, CaptionColor, native, sizeof(int));

        static int Native(Rgba color) => color.R | color.G << 8 | color.B << 16;
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int Size = 0x0005, EraseBackground = 0x0014, CalculateSize = 0x0083;
        switch (message)
        {
            // The whole window is content. Zero also means that the old picture is still good, starting at the upper left.
            case CalculateSize when _hasOwnCaption && wParam != 0:
                handled = true;
                return 0;
            case Size:
                (_drawnWidth, _drawnHeight) = ((int)(lParam & 0xFFFF), (int)(lParam >> 16 & 0xFFFF));
                break;
            // The system often asks for the whole window. What has a picture keeps it until WPF brings the next one.
            case EraseBackground when _brush != 0 && GetClientRect(window, out var area):
                int state = SaveDC(wParam);
                _ = ExcludeClipRect(wParam, 0, 0, _drawnWidth, _drawnHeight);
                FillRect(wParam, area, _brush);
                if (_sideWidth is not null)
                {
                    area.Right = Math.Min(area.Right, (int)Math.Round(_sideWidth() * GetDpiForWindow(window) / 96));
                    FillRect(wParam, area, _sideBrush);
                }
                _ = RestoreDC(wParam, state);
                handled = true;
                return 1;
        }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Area { public int Left, Top, Right, Bottom; }

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetClientRect(nint window, out Area area);
    [LibraryImport("user32.dll")] private static partial uint GetDpiForWindow(nint window);
    [LibraryImport("user32.dll")] private static partial int FillRect(nint dc, in Area area, nint brush);
    [LibraryImport("gdi32.dll")] private static partial int SaveDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial int RestoreDC(nint dc, int state);
    [LibraryImport("gdi32.dll")] private static partial int ExcludeClipRect(nint dc, int left, int top, int right, int bottom);
    [LibraryImport("gdi32.dll")] private static partial nint CreateSolidBrush(int color);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint item);
    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);
}
