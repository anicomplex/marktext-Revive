using System.ComponentModel;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shapes;

namespace MarkText.Revive.Shell;

/// <summary>The row of tabs. They can be dragged into another order and scrolled with the wheel.</summary>
internal sealed class TabStrip : Grid
{
    public const double StripHeight = 30;
    private readonly MainWindow _window;
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer _scroller;
    private TabHeader? _dragged;
    private double _dragStart;

    public TabStrip(MainWindow window)
    {
        _window = window;
        Height = StripHeight;
        _scroller = new ScrollViewer { Content = _row, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        var add = Ui.IconButton("plus", window.Services["menu.file.newTab"], () => window.NewTab(), 16);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var bar = new DockPanel { LastChildFill = true };
        this.Add(_scroller, add.At(column: 1));
        this.Style(BackgroundProperty, "editorBgColor");
        var line = new Rectangle { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false }.At(columnSpan: 2);
        line.Style(Shape.FillProperty, "line");
        Children.Insert(0, line);
        PreviewMouseWheel += (_, e) =>
        {
            _scroller.ScrollToHorizontalOffset(_scroller.HorizontalOffset - e.Delta);
            e.Handled = true;
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) window.NewTab();
        };
    }

    public void Rebuild()
    {
        var existing = _row.Children.OfType<TabHeader>().ToDictionary(static h => h.Tab);
        _row.Children.Clear();
        foreach (var tab in _window.Tabs)
        {
            if (!existing.Remove(tab, out var header)) header = new TabHeader(_window, this, tab);
            _row.Children.Add(header);
        }
        foreach (var header in existing.Values) header.Release();
        UpdateActive();
    }

    public void UpdateActive()
    {
        foreach (TabHeader header in _row.Children)
        {
            header.Update();
            if (header.Tab == _window.ActiveTab) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => header.BringIntoView());
        }
    }

    internal void StartDrag(TabHeader header, double x) => (_dragged, _dragStart) = (header, x);

    internal void Drag(MouseEventArgs e)
    {
        if (_dragged is null || e.LeftButton != MouseButtonState.Pressed) return;
        double x = e.GetPosition(_row).X;
        if (Math.Abs(x - _dragStart) < 6 && !_dragged.IsMouseCaptured) return;
        _dragged.CaptureMouse();
        double left = 0;
        int index = 0;
        foreach (TabHeader header in _row.Children)
        {
            if (x < left + header.ActualWidth / 2) break;
            left += header.ActualWidth;
            index++;
        }
        int from = _window.Tabs.IndexOf(_dragged.Tab), to = index > from ? index - 1 : index;
        if (to != from && to >= 0 && to < _window.Tabs.Count) _window.MoveTab(from, to);
    }

    internal void EndDrag()
    {
        _dragged?.ReleaseMouseCapture();
        _dragged = null;
    }
}

internal sealed class TabHeader : Border
{
    private readonly MainWindow _window;
    private readonly TextBlock _title = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Ellipse _dot = new() { Width = 6, Height = 6, Margin = new Thickness(0, 0, 7, 0) };
    private readonly Rectangle _accent = new() { Height = 2, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Icon _lock = new("lock", 13) { Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _close;

    public TabHeader(MainWindow window, TabStrip strip, DocumentTab tab)
    {
        _window = window;
        Tab = tab;
        Height = TabStrip.StripHeight;
        MaxWidth = 280;
        MinWidth = 90;
        Background = Brushes.Transparent;
        _close = Ui.IconButton("close", window.Services.Texts.Format("editor.tabs.close", ("name", tab.Title)), () => window.CloseTab(tab), 13);
        _close.Width = _close.Height = 20;
        _close.IsTabStop = false;
        _dot.Style(Shape.FillProperty, "themeColor");
        _accent.Style(Shape.FillProperty, "themeColor");
        var end = new Grid { Width = 20, Margin = new Thickness(6, 0, 4, 0) }.Add(_dot, _close).Docked(Dock.Right);
        _dot.HorizontalAlignment = HorizontalAlignment.Right;
        var body = new DockPanel { Margin = new Thickness(10, 0, 0, 0) }.Add(end, _lock.Docked(Dock.Left), _title);
        Child = new Grid().Add(body, _accent);
        tab.PropertyChanged += OnChanged;
        MouseEnter += (_, _) => Update();
        MouseLeave += (_, _) => Update();
        MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            window.Activate(tab);
            if (e.ClickCount == 2) tab.IsPreview = false;
            strip.StartDrag(this, e.GetPosition((IInputElement)Parent).X);
        };
        MouseMove += (_, e) => strip.Drag(e);
        MouseLeftButtonUp += (_, _) => strip.EndDrag();
        MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle) window.CloseTab(tab);
        };
        MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            window.OpenTabMenu(tab);
        };
        Update();
    }

    public DocumentTab Tab { get; }

    public void Release() => Tab.PropertyChanged -= OnChanged;

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Update();

    public void Update()
    {
        bool isActive = _window.ActiveTab == Tab;
        _title.Text = Tab.Title;
        _title.FontStyle = Tab.IsPreview ? FontStyles.Italic : FontStyles.Normal;
        _title.Style(TextBlock.ForegroundProperty, isActive ? "editorColor" : "editorColor50");
        ToolTip = Tab.Path ?? Tab.Title;
        AutomationProperties.SetName(this, Tab.Title);
        _accent.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
        _lock.Visibility = Tab.IsReadOnly ? Visibility.Visible : Visibility.Collapsed;
        _dot.Visibility = Tab.IsModified && !IsMouseOver ? Visibility.Visible : Visibility.Collapsed;
        _close.Visibility = IsMouseOver ? Visibility.Visible : Visibility.Hidden;
        if (isActive || IsMouseOver) this.Style(BackgroundProperty, isActive ? "itemBgColor" : "hover");
        else Background = Brushes.Transparent;
    }
}
