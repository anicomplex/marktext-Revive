using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace MarkText.Revive.Shell;

/// <summary>
/// Takes the window buttons of the system away from a window that draws its own. The system paints them into its frame,
/// which fills the whole window here, so they would show through Mica beside ours. They come with the same style as the
/// system menu, which is therefore opened here.
/// </summary>
internal static partial class SystemButtons
{
    private const int Style = -16, HasSystemMenu = 0x00080000;

    public static void Remove(Window window)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        // Without the style the system creates no menu, but it keeps the one that is there.
        _ = GetSystemMenu(handle, 0);
        _ = SetWindowLongPtr(handle, Style, GetWindowLongPtr(handle, Style) & ~HasSystemMenu);
        const int OnlyTheFrame = 0x0037;
        _ = SetWindowPos(handle, 0, 0, 0, 0, 0, OnlyTheFrame);
        HwndSource.FromHwnd(handle)!.AddHook(OnMessage);

        nint OnMessage(nint _, int message, nint wParam, nint lParam, ref bool handled)
        {
            // The last one comes from the task bar and has no name in the documentation.
            const int NonClientRightDown = 0x00A4, Caption = 2, SystemCommand = 0x0112, KeyMenu = 0xF100, PopupSystemMenu = 0x0313;
            switch (message)
            {
                case SystemCommand when (wParam & 0xFFF0) == KeyMenu && lParam == ' ':
                    handled = true;
                    var corner = window.PointToScreen(new Point(0, window.WindowStyle == WindowStyle.None ? 0 : TitleBar.BarHeight));
                    Show(corner.X, corner.Y);
                    break;
                // The system would wait for the button to come up and then find no menu. WPF opens it if it sees the button come up.
                case NonClientRightDown when wParam == Caption:
                    handled = true;
                    break;
                case PopupSystemMenu:
                    handled = true;
                    Show((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF));
                    break;
            }
            return 0;

            void Show(double x, double y)
            {
                var dpi = VisualTreeHelper.GetDpi(window);
                SystemCommands.ShowSystemMenu(window, new Point(x / dpi.DpiScaleX, y / dpi.DpiScaleY));
            }
        }
    }

    [LibraryImport("user32.dll")] private static partial nint GetSystemMenu(nint window, int revert);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetWindowLongPtr(nint window, int index);
    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static partial nint SetWindowLongPtr(nint window, int index, nint value);
    [LibraryImport("user32.dll")] private static partial int SetWindowPos(nint window, nint after, int x, int y, int width, int height, int flags);
}
