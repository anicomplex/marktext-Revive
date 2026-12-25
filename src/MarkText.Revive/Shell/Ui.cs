using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Runtime.InteropServices;

namespace MarkText.Revive.Shell;

/// <summary>Short forms for building the interface in code.</summary>
internal static class Ui
{
    public static T Style<T>(this T element, DependencyProperty property, string resource) where T : FrameworkElement
    {
        element.SetResourceReference(property, resource);
        return element;
    }

    public static T At<T>(this T element, int row = 0, int column = 0, int rowSpan = 1, int columnSpan = 1) where T : UIElement
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetRowSpan(element, rowSpan);
        Grid.SetColumnSpan(element, columnSpan);
        return element;
    }

    public static T Docked<T>(this T element, Dock dock) where T : UIElement
    {
        DockPanel.SetDock(element, dock);
        return element;
    }

    public static T Add<T>(this T panel, params ReadOnlySpan<UIElement?> children) where T : Panel
    {
        foreach (var child in children) if (child is not null) panel.Children.Add(child);
        return panel;
    }

    public static Button IconButton(string icon, string label, Action click, double size = 18)
    {
        var button = new Button { Content = new Icon(icon, size), ToolTip = label, Style = (Style)Application.Current.FindResource("Plain") };
        AutomationProperties.SetName(button, label);
        button.Click += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return button;
    }

    public static ToggleButton IconToggle(string icon, string label, Action click, double size = 18)
    {
        var button = new ToggleButton { Content = new Icon(icon, size), ToolTip = label, Style = (Style)Application.Current.FindResource("Plain") };
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => click();
        return button;
    }

    public static Button Button(string label, Action click, bool isPrimary = false)
    {
        var button = new Button { Content = label.Replace("_", "__", StringComparison.Ordinal), MinWidth = 80 };
        if (isPrimary) button.Style = (Style)Application.Current.FindResource("Primary");
        button.Click += (_, _) => click();
        return button;
    }

    public static TextBlock Text(string text, double size = 13, string color = "editorColor", bool wraps = false, bool isBold = false)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = wraps ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = wraps ? TextTrimming.None : TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (isBold) block.FontWeight = FontWeights.SemiBold;
        return block.Style(TextBlock.ForegroundProperty, color);
    }

    public static MenuItem MenuItem(string header, Action? click = null, string? icon = null, bool isEnabled = true, bool isChecked = false, string gesture = "")
    {
        var item = new MenuItem { Header = header.Replace("_", "__", StringComparison.Ordinal), IsEnabled = isEnabled, IsChecked = isChecked, InputGestureText = gesture };
        if (icon is not null && !isChecked) item.Icon = new Icon(icon, 16);
        if (click is not null) item.Click += (_, _) => click();
        return item;
    }

    /// <summary>A card with the look of a menu, for popups and floating tools.</summary>
    public static Border Card(UIElement content, double radius = 8, Thickness? padding = null)
    {
        var card = new Border
        {
            Child = content, CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1), Padding = padding ?? new Thickness(4), Margin = new Thickness(8, 4, 8, 12), SnapsToDevicePixels = true,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Direction = 270, Opacity = 0.22 },
        };
        System.Windows.Documents.TextElement.SetFontSize(card, 13);
        card.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "floatFontColor");
        return card.Style(Border.BackgroundProperty, "floatBgColor").Style(Border.BorderBrushProperty, "floatBorderColor");
    }

    public static bool IsInside(this DependencyObject? element, DependencyObject ancestor)
    {
        for (; element is not null; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
            if (element == ancestor) return true;
        return false;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    /// <summary>Tells the system how its part of the window looks: border, native caption and the ground behind the content.</summary>
    public static void ApplyFrame(Window window, Core.Theming.Theme theme)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        if (handle == 0) return;
        int dark = theme.IsDark ? 1 : 0, round = 2;
        DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        DwmSetWindowAttribute(handle, 33, ref round, sizeof(int));
        if (WindowChrome.GetWindowChrome(window) is null) return;
        // WPF has no picture for a moment whenever the size changes, and then the frame of the system shows through. It fills
        // the whole window, so in the color of the theme nobody sees it. In its own it is white, or half transparent.
        var color = theme.Background;
        int caption = color.R | color.G << 8 | color.B << 16;
        DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
        HwndSource.FromHwnd(handle)!.CompositionTarget!.BackgroundColor = Color.FromRgb(color.R, color.G, color.B);
    }

    /// <summary>Common look of all windows of the application. A window with a caption of its own sets its chrome before.</summary>
    public static void Prepare(Window window, AppServices services)
    {
        window.Icon = AppServices.AppIcon;
        window.FontFamily = Editor.Fonts.Interface;
        window.FontSize = 13;
        window.UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
        window.Style(Control.BackgroundProperty, "editorBgColor").Style(Control.ForegroundProperty, "editorColor");
        window.SourceInitialized += (_, _) => ApplyFrame(window, services.Theme);
        services.ThemeChanged += Follow;
        window.Closed += (_, _) => services.ThemeChanged -= Follow;

        void Follow() => ApplyFrame(window, services.Theme);
    }
}
