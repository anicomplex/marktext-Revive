using System.Runtime.InteropServices;
using System.Windows.Interop;
using MarkText.Revive.Core.Theming;

namespace MarkText.Revive.Shell;

/// <summary>
/// The ground of a main window. With Mica the system draws it from the picture of the desktop, and the caption, the tabs
/// and the side bar let it through under a tint of the theme. The text area stays opaque, so letters are as sharp as ever
/// and scrolling costs nothing more. Without Mica the ground has the color of the theme.
/// </summary>
internal sealed partial class Backdrop
{
    private const double Tint = 0.5;
    private readonly Window _window;
    private readonly AppServices _services;
    private readonly FrameworkElement[] _parts;
    private bool _isWanted, _isInSizeMove, _isSizing;

    /// <param name="parts">What lets the ground through.</param>
    public Backdrop(Window window, AppServices services, params FrameworkElement[] parts)
    {
        (_window, _services, _parts) = (window, services, parts);
        window.SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)!.AddHook(OnMessage);
            Update();
        };
        services.ThemeChanged += Update;
        services.Preferences.Changed += OnPreferenceChanged;
        window.Closed += (_, _) =>
        {
            services.ThemeChanged -= Update;
            services.Preferences.Changed -= OnPreferenceChanged;
        };
    }

    /// <summary>Windows 11 22H2 was the first to offer it to all programs.</summary>
    public static bool IsSupported { get; } = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    private void OnPreferenceChanged(string? key)
    {
        if (key is null or "mica") Update();
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int Size = 0x0005, EnterSizeMove = 0x0231, ExitSizeMove = 0x0232;
        switch (message)
        {
            case EnterSizeMove:
                _isInSizeMove = true;
                break;
            // At every new size WPF has no picture for a moment and the whole ground is visible. Mica would flash up in the
            // text area then, so the ground is plain while somebody drags an edge. Moving the window changes nothing.
            case Size when _isWanted && _isInSizeMove && !_isSizing:
                _isSizing = true;
                Update();
                break;
            case ExitSizeMove:
                _isInSizeMove = false;
                if (!_isSizing) break;
                _isSizing = false;
                Update();
                break;
        }
        return 0;
    }

    public void Update()
    {
        nint handle = new WindowInteropHelper(_window).Handle;
        if (handle == 0 || HwndSource.FromHwnd(handle)?.CompositionTarget is not { } target) return;
        var theme = _services.Theme;
        var (color, side) = (theme.Background, theme["sideBarBgColor"].Over(theme.Background));
        _isWanted = IsSupported && _services.Preferences.Is("mica") && !SystemParameters.HighContrast;
        bool isVisible = _isWanted && !_isSizing;

        const int CaptionColor = 35, BackdropType = 38, Standard = -1, None = 1, Mica = 2;
        Set(CaptionColor, isVisible ? Standard : color.R | color.G << 8 | color.B << 16);
        if (IsSupported) Set(BackdropType, isVisible ? Mica : None);
        target.BackgroundColor = isVisible ? Colors.Transparent : Color.FromRgb(color.R, color.G, color.B);
        if (isVisible) _window.Background = Brushes.Transparent;
        else _window.Style(System.Windows.Controls.Control.BackgroundProperty, "editorBgColor");

        // What the plain ground needs to look like Mica under the same tint, but for the picture of the desktop.
        var usual = theme.IsDark ? new Rgba(32, 32, 32) : new Rgba(243, 243, 243);
        Brush("frameBgColor", color);
        Brush("frameSideBgColor", side);
        foreach (var part in _parts) TextOptions.SetTextRenderingMode(part, _isWanted ? TextRenderingMode.Grayscale : TextRenderingMode.Auto);

        void Brush(string name, Rgba tint)
        {
            if (_isWanted) tint = isVisible ? tint.WithAlpha(Tint) : tint.WithAlpha(Tint).Over(usual);
            var brush = new SolidColorBrush(Color.FromArgb(tint.A, tint.R, tint.G, tint.B));
            brush.Freeze();
            _window.Resources[name] = brush;
        }

        void Set(int attribute, int value) => _ = DwmSetWindowAttribute(handle, attribute, value, sizeof(int));
    }

    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);
}
