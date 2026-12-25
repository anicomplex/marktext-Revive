using System.Collections.ObjectModel;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;

namespace MarkText.Revive.Shell;

/// <summary>Headings of the document as a tree that follows the caret and the reader.</summary>
internal sealed class OutlinePanel : Grid
{
    internal sealed class Entry(Heading heading, int depth)
    {
        public Heading Heading { get; } = heading;
        public int Depth { get; } = depth;
        public bool HasChildren { get; set; }
        public bool IsCollapsed { get; set; }
        public bool Wraps { get; set; }
    }

    private readonly MainWindow _window;
    private readonly ObservableCollection<Entry> _rows = [];
    private readonly ListBox _list = new() { Padding = new Thickness(0, 4, 0, 0) };
    private readonly DispatcherTimer _delay = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly HashSet<string> _collapsed = [];
    private readonly TextBlock _title = Ui.Text("", 13, "sideBarTitleColor", isBold: true), _empty = Ui.Text("", 13, "sideBarColor");
    private readonly GridSplitterEdge _edge;
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal };
    private List<Entry> _entries = [];
    private int _version;
    private bool _isFollowing, _followsScroll;

    public OutlinePanel(MainWindow window)
    {
        _window = window;
        Width = Math.Clamp(window.Services.Preferences.Int("tocWidth"), 140, 600);
        this.Style(BackgroundProperty, "editorBgColor");
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        RowDefinitions.Add(new RowDefinition());
        _title.Margin = new Thickness(14, 0, 0, 0);
        var header = new DockPanel().Add(_buttons.Docked(Dock.Right), _title);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _list.ItemsSource = _rows;
        _list.ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(OutlineRow)) };
        _list.Style(Control.ForegroundProperty, "sideBarColor");
        _edge = new GridSplitterEdge(this, width =>
        {
            Width = Math.Clamp(width, 140, 600);
            window.Services.Preferences.Set("tocWidth", (int)Width);
        });
        this.Add(header, _list.At(1), _empty.At(1), _edge.At(rowSpan: 2));
        _delay.Tick += (_, _) => Load();
        _list.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not Entry entry) return;
            if (entry.HasChildren && e.GetPosition(_list).X < 14 + entry.Depth * 14 + 14) Toggle(entry);
            else window.GoTo(entry.Heading.Offset);
        }), true);
        _list.KeyDown += (_, e) =>
        {
            if (_list.SelectedItem is not Entry entry) return;
            if (e.Key == Key.Enter) window.GoTo(entry.Heading.Offset);
            else if (e.Key is Key.Left or Key.Right && entry.HasChildren && entry.IsCollapsed == (e.Key == Key.Right)) Toggle(entry);
        };
        IsVisibleChanged += (_, _) => Refresh(true);
        window.Services.Preferences.Changed += key =>
        {
            if (key is null or "wordWrapInToc") Refresh(true);
        };
        UpdateTexts();
    }

    public bool IsOnRight
    {
        set => _edge.HorizontalAlignment = value ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    public void UpdateTexts()
    {
        var texts = _window.Services;
        _title.Text = texts["sideBar.toc.title"];
        _empty.Text = texts["sideBar.toc.empty"];
        _buttons.Children.Clear();
        _buttons.Add(Ui.IconButton("collapse-all", texts["sideBar.toc.collapseAll"], () => ExpandAll(false), 14), Ui.IconButton("close", texts["sideBar.toc.collapse"], () => _window.Services.Preferences.Set("tocVisible", false), 14));
    }

    public void Refresh(bool now = false)
    {
        if (!IsVisible) return;
        if (now) Load();
        else if (!_delay.IsEnabled) _delay.Start();
    }

    private async void Load()
    {
        _delay.Stop();
        int version = ++_version;
        if (_window.ActiveTab?.Session is not { } session)
        {
            _entries = [];
            ShowRows();
            return;
        }
        var text = session.Text;
        TopBlock[] blocks = [.. session.Markdown.Blocks];
        var options = session.Markdown.Options;
        var headings = text.Length < 100_000 ? MarkdownDocument.Outline(text, blocks, options) : await Task.Run(() => MarkdownDocument.Outline(text, blocks, options));
        if (version != _version) return;
        var entries = new List<Entry>(headings.Count);
        var levels = new Stack<int>();
        bool wraps = _window.Services.Preferences.Is("wordWrapInToc");
        foreach (var heading in headings)
        {
            while (levels.Count > 0 && levels.Peek() >= heading.Level) levels.Pop();
            if (entries.Count > 0 && levels.Count > entries[^1].Depth) entries[^1].HasChildren = true;
            entries.Add(new Entry(heading, levels.Count) { IsCollapsed = _collapsed.Contains(heading.Slug), Wraps = wraps });
            levels.Push(heading.Level);
        }
        _entries = entries;
        ShowRows();
        Follow(_followsScroll);
    }

    private void ShowRows()
    {
        var wanted = new List<Entry>();
        int hidden = int.MaxValue;
        foreach (var entry in _entries)
        {
            if (entry.Depth > hidden) continue;
            hidden = entry is { IsCollapsed: true, HasChildren: true } ? entry.Depth : int.MaxValue;
            wanted.Add(entry);
        }
        _empty.Visibility = _entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // Typing in a text changes offsets but mostly not what is shown.
        for (int i = 0; i < wanted.Count; i++)
        {
            if (i >= _rows.Count) _rows.Add(wanted[i]);
            else if (!Same(_rows[i], wanted[i])) _rows[i] = wanted[i];
        }
        while (_rows.Count > wanted.Count) _rows.RemoveAt(_rows.Count - 1);

        static bool Same(Entry a, Entry b) => a == b || a.Heading == b.Heading && a.Depth == b.Depth && a.HasChildren == b.HasChildren && a.IsCollapsed == b.IsCollapsed && a.Wraps == b.Wraps;
    }

    private void Toggle(Entry entry)
    {
        if (!_collapsed.Remove(entry.Heading.Slug)) _collapsed.Add(entry.Heading.Slug);
        Load();
    }

    public void ExpandAll(bool expanded)
    {
        _collapsed.Clear();
        if (!expanded) foreach (var entry in _entries) if (entry.HasChildren) _collapsed.Add(entry.Heading.Slug);
        Load();
    }

    /// <summary>Marks the heading above the caret or, after scrolling, above what is read.</summary>
    public void Follow(bool isScrolling)
    {
        _followsScroll = isScrolling;
        if (!IsVisible || _isFollowing) return;
        _isFollowing = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _isFollowing = false;
            if (_window.ActiveTab is not { Session: { } session, View: { } view }) return;
            int at = _followsScroll ? view.OffsetAt(80) : session.Caret, low = 0, high = _rows.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (_rows[middle].Heading.Offset <= at) low = middle + 1;
                else high = middle;
            }
            var current = low > 0 ? _rows[low - 1] : null;
            if (_list.SelectedItem == current) return;
            _list.SelectedItem = current;
            if (current is not null) _list.ScrollIntoView(current);
        });
    }
}

internal sealed class OutlineRow : Grid
{
    private readonly Icon _arrow = new("chevron-down", 11) { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock _text = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };

    public OutlineRow()
    {
        Background = Brushes.Transparent;
        MinHeight = 28;
        _arrow.SetResourceReference(TextElement.ForegroundProperty, "sideBarIconColor");
        this.Add(_arrow, _text);
        DataContextChanged += (_, _) => Update();
        Loaded += (_, _) =>
        {
            if (VisualTreeHelperEx.Container(this) is { } item) item.Selected += (_, _) => Update();
            if (VisualTreeHelperEx.Container(this) is { } same) same.Unselected += (_, _) => Update();
            Update();
        };
    }

    private void Update()
    {
        if (DataContext is not OutlinePanel.Entry entry) return;
        double left = 14 + entry.Depth * 14;
        _arrow.Margin = new Thickness(left, 9, 0, 0);
        _arrow.Visibility = entry.HasChildren ? Visibility.Visible : Visibility.Hidden;
        _arrow.Name_ = entry.IsCollapsed ? "chevron-right" : "chevron-down";
        _text.Margin = new Thickness(left + 16, 4, 10, 4);
        _text.Text = entry.Heading.Text;
        _text.TextWrapping = entry.Wraps ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _text.TextTrimming = entry.Wraps ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        _text.Style(TextBlock.ForegroundProperty, VisualTreeHelperEx.Container(this)?.IsSelected == true ? "themeColor" : "sideBarColor");
        ToolTip = entry.Wraps ? null : entry.Heading.Text;
    }
}

/// <summary>The draggable edge of a panel.</summary>
internal sealed class GridSplitterEdge : System.Windows.Controls.Primitives.Thumb
{
    public GridSplitterEdge(FrameworkElement panel, Action<double> resize)
    {
        Width = 5;
        Cursor = Cursors.SizeWE;
        Template = new ControlTemplate(typeof(System.Windows.Controls.Primitives.Thumb)) { VisualTree = Transparent() };
        DragDelta += (_, e) => resize(panel.ActualWidth + (HorizontalAlignment == HorizontalAlignment.Left ? -e.HorizontalChange : e.HorizontalChange));

        static FrameworkElementFactory Transparent()
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            return border;
        }
    }
}
