using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Shapes;

namespace MarkText.Revive.Shell;

/// <summary>Caption with menu button, word count, path, pin and window buttons.</summary>
internal sealed class TitleBar : Grid
{
    public const double BarHeight = 32;
    private static readonly string[] s_counters = ["word", "character", "all", "paragraph"];

    private readonly MainWindow _window;
    private readonly TextBlock _path = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
    private readonly Ellipse _dot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _menu, _counter, _reading, _minimize, _maximize, _close;
    private readonly ToggleButton _pin;
    private readonly Border _middle;
    private string _name = "";
    private string[] _folders = [];
    private double[] _widths = [0];
    private int _shownFolders = -1;
    private readonly TextBlock _count = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

    public TitleBar(MainWindow window)
    {
        _window = window;
        var services = window.Services;
        Height = BarHeight;
        VerticalAlignment = VerticalAlignment.Top;
        _menu = Ui.IconButton("menu", services["titleBar.applicationMenu"], () => window.OpenMenu(_menu!), 16);
        _counter = new Button { Style = (Style)Application.Current.FindResource("Plain"), Width = double.NaN, Padding = new Thickness(8, 0, 8, 0), Content = _count, ToolTip = services["titleBar.documentStatistics.open"] };
        AutomationProperties.SetName(_counter, services["titleBar.documentStatistics.open"]);
        _counter.Click += (_, _) => ShowStatistics();
        _reading = Ui.IconButton("unlock", services["readingMode.lock"], window.ToggleReading, 15);
        var left = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) }.Add(_menu, _counter, _reading);
        foreach (UIElement child in left.Children) System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(child, true);

        var middle = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center }.Add(_dot, _path);
        _dot.Style(Shape.FillProperty, "highlightThemeColor");
        _path.Style(TextBlock.ForegroundProperty, "editorColor");
        _middle = new Border { Child = middle, ClipToBounds = true, Margin = new Thickness(190, 0, 190, 0) };

        _pin = CaptionButton(Ui.IconToggle("pin", services["menu.window.alwaysOnTop"], window.ToggleTopmost, 16));
        _minimize = CaptionButton(Ui.IconButton("minimize", services["titleBar.minimize"], () => window.WindowState = WindowState.Minimized, 16));
        _maximize = CaptionButton(Ui.IconButton("maximize", services["titleBar.maximize"], window.ToggleMaximized, 16));
        _close = CaptionButton(Ui.IconButton("close", services["titleBar.close"], window.Close, 16));
        _close.MouseEnter += (_, _) => (_close.Background, _close.Foreground) = (new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)), Brushes.White);
        _close.MouseLeave += (_, _) =>
        {
            _close.Background = Brushes.Transparent;
            _close.Style(Control.ForegroundProperty, "editorColor");
        };
        _buttons.Add(_pin, _minimize, _maximize, _close);
        this.Add(_middle, left, _buttons);
        window.StateChanged += (_, _) => ((Icon)_maximize.Content).Name_ = window.WindowState == WindowState.Maximized ? "restore" : "maximize";
        window.Activated += (_, _) => _middle.Opacity = 1;
        window.Deactivated += (_, _) => _middle.Opacity = 0.55;
        SizeChanged += (_, _) => Fit();
    }

    public Button MaximizeButton => _maximize;
    public Button MenuButton => _menu;

    /// <summary>The native title bar has these itself.</summary>
    public bool HasWindowButtons
    {
        set => _minimize.Visibility = _maximize.Visibility = _close.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool HasPin
    {
        set => _pin.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    private static T CaptionButton<T>(T button) where T : ButtonBase
    {
        button.Width = 46;
        button.Height = BarHeight;
        // A click must not take the keyboard away from the text.
        button.Focusable = false;
        button.Style(Control.ForegroundProperty, "editorColor");
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        return button;
    }

    public void Update()
    {
        var tab = _window.ActiveTab;
        _dot.Visibility = tab?.IsModified == true ? Visibility.Visible : Visibility.Hidden;
        UpdatePin();
        _counter.Visibility = _reading.Visibility = tab is null ? Visibility.Collapsed : Visibility.Visible;
        if (tab is null)
        {
            SetPath("MarkText Revive", []);
            return;
        }
        ((Icon)_reading.Content).Name_ = tab.IsReadOnly ? "lock" : "unlock";
        _reading.ToolTip = _window.Services[tab.IsReadOnly ? "readingMode.unlock" : "readingMode.lock"];
        AutomationProperties.SetName(_reading, (string)_reading.ToolTip);
        SetPath(tab.Title, (tab.Folder ?? "").Split(System.IO.Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries));
        UpdateCount();
    }

    public void UpdateTexts()
    {
        var services = _window.Services;
        foreach (var (button, key) in ((ButtonBase, string)[])[(_menu, "titleBar.applicationMenu"), (_counter, "titleBar.documentStatistics.open"), (_pin, "menu.window.alwaysOnTop"), (_minimize, "titleBar.minimize"), (_maximize, "titleBar.maximize"), (_close, "titleBar.close")])
        {
            button.ToolTip = services[key];
            AutomationProperties.SetName(button, services[key]);
        }
        Update();
    }

    /// <summary>The needle stands upright while the window is pinned, so the state does not depend on the color alone.</summary>
    public void UpdatePin()
    {
        _pin.IsChecked = _window.Topmost;
        ((Icon)_pin.Content).Name_ = _window.Topmost ? "pinned" : "pin";
        _pin.Style(Control.ForegroundProperty, _window.Topmost ? "themeColor" : "editorColor");
    }

    private void SetPath(string name, string[] folders)
    {
        if (name == _name && folders.SequenceEqual(_folders)) return;
        (_name, _folders, _shownFolders) = (name, folders, -1);
        _widths = [.. Enumerable.Repeat(double.NaN, folders.Length + 1)];
        Fit();
    }

    /// <summary>
    /// Shows the folders for which there is room. Too long a path loses the folders at its start, or all of them if it is
    /// to be shown whole or not at all. The name of the file is cut last.
    /// </summary>
    public void Fit()
    {
        if (ActualWidth == 0) return;
        double side = Math.Min(190, ActualWidth / 4), right = Math.Max(side, _buttons.ActualWidth + 8);
        _middle.Margin = new Thickness(side, 0, right, 0);
        double room = Math.Max(0, ActualWidth - side - right - _dot.Width - _dot.Margin.Right);
        string mode = _window.Services.Preferences.String("titleBarPath");
        int count = mode == "name" ? 0 : _folders.Length;
        while (count > 0 && WidthOf(count) > room) count = mode == "auto" ? 0 : count - 1;
        if (count != _shownFolders) ShowPath(count);
        _path.MaxWidth = room;
    }

    private double WidthOf(int folders)
    {
        if (!double.IsNaN(_widths[folders])) return _widths[folders];
        ShowPath(folders);
        _path.MaxWidth = double.PositiveInfinity;
        _path.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _widths[folders] = _path.DesiredSize.Width;
    }

    private void ShowPath(int folders)
    {
        _shownFolders = folders;
        _path.Inlines.Clear();
        if (folders > 0 && folders < _folders.Length) Add("…");
        // Isolates keep the separators in order when a folder has a right-to-left name.
        foreach (string part in _folders.TakeLast(folders)) Add($"\u2068{part}\u2069");
        _path.Inlines.Add(new Run(_name));

        void Add(string part)
        {
            var run = new Run(part + "  ›  ");
            run.SetResourceReference(TextElement.ForegroundProperty, "editorColor50");
            _path.Inlines.Add(run);
        }
    }

    public void UpdateCount()
    {
        if (_window.ActiveTab is not { } tab) return;
        string kind = _window.Services.Preferences.String("wordCount");
        string total = Value(tab.Statistics, kind).ToString("N0");
        _count.Text = $"{Label(kind)} {(_window.SelectionCount is { } count ? $"{Value(count, kind):N0} / {total}" : total)}";
    }

    private static int Value(WordCount count, string kind) => kind switch { "character" => count.Characters, "all" => count.All, "paragraph" => count.Paragraphs, _ => count.Words };
    private string Label(string kind) => _window.Services["menu.counter." + kind switch { "character" => "characters", "all" => "charactersWithSpaces", "paragraph" => "paragraphs", _ => "words" }];

    private void ShowStatistics()
    {
        if (_window.ActiveTab is not { } tab) return;
        var services = _window.Services;
        var popup = new Popup { PlacementTarget = _counter, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        var list = new StackPanel { MinWidth = 240 };
        list.Children.Add(Header(services["titleBar.documentStatistics.title"]));
        foreach (string kind in s_counters)
        {
            string shown = _window.SelectionCount is { } part ? $"{Value(part, kind):N0} / {Value(tab.Statistics, kind):N0}" : Value(tab.Statistics, kind).ToString("N0");
            var row = Row(Label(kind), shown);
            row.Cursor = Cursors.Hand;
            row.MouseLeftButtonUp += (_, _) =>
            {
                services.Preferences.Set("wordCount", kind);
                popup.IsOpen = false;
                UpdateCount();
            };
            row.MouseEnter += (_, _) => row.Style(BackgroundProperty, "hover");
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            list.Children.Add(row);
        }
        list.Children.Add(Header(services["titleBar.documentStatistics.fileInformation"]));
        string none = services["titleBar.documentStatistics.unavailable"];
        var info = tab.Path is null ? null : new System.IO.FileInfo(tab.Path);
        bool exists = info?.Exists == true;
        list.Children.Add(Row(services["titleBar.documentStatistics.created"], exists ? info!.CreationTime.ToString("g") : none));
        list.Children.Add(Row(services["titleBar.documentStatistics.lastModified"], exists ? info!.LastWriteTime.ToString("g") : none));
        var encoding = Core.IO.Encodings.NameOf(tab.Format.Encoding) + (tab.Format.HasBom ? " BOM" : "");
        list.Children.Add(Row(services["commands.file.changeEncoding"], encoding, () => { popup.IsOpen = false; _window.Run("file.change-encoding"); }));
        list.Children.Add(Row(services["menu.edit.lineEnding"], tab.Format.IsMixed ? "CRLF + LF" : tab.Format.LineEnding == Core.IO.LineEnding.CrLf ? "CRLF" : "LF", () => { popup.IsOpen = false; _window.Run("file.change-line-ending"); }));
        popup.Child = Ui.Card(list);
        popup.IsOpen = true;

        static TextBlock Header(string text)
        {
            var header = Ui.Text(text, 12, "editorColor50");
            header.Margin = new Thickness(10, 6, 10, 4);
            return header;
        }

        static DockPanel Row(string label, string value, Action? click = null)
        {
            var row = new DockPanel { Height = 28, Background = Brushes.Transparent };
            var right = Ui.Text(value, 13, click is null ? "floatFontColor" : "themeColor").Docked(Dock.Right);
            right.Margin = new Thickness(24, 0, 10, 0);
            var left = Ui.Text(label, 13, "floatFontColor");
            left.Margin = new Thickness(10, 0, 0, 0);
            if (click is not null)
            {
                row.Cursor = Cursors.Hand;
                row.MouseLeftButtonUp += (_, _) => click();
            }
            return row.Add(right, left);
        }
    }
}
