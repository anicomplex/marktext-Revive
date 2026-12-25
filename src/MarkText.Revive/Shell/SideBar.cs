using System.Collections.ObjectModel;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using MarkText.Revive.Core.Search;
using TextSearch = MarkText.Revive.Core.Search.TextSearch;

namespace MarkText.Revive.Shell;

/// <summary>Files of the open folders, or a search in them.</summary>
internal sealed class SideBar : DockPanel
{
    private readonly MainWindow _window;
    private readonly ToggleButton _filesButton, _searchButton;
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly FileTree _tree;
    private readonly SearchPanel _search;
    private readonly StackPanel _openFiles = new();
    private readonly DockPanel _openHeader = new() { Height = 28, Margin = new Thickness(10, 0, 6, 0) }, _files = new();
    private readonly ScrollViewer _openScroller;
    private readonly StackPanel _empty = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 20, 60) };
    private readonly Border _content = new();
    private readonly Button _settings;

    public SideBar(MainWindow window)
    {
        _window = window;
        this.Style(BackgroundProperty, "frameSideBgColor");
        SetResourceReference(TextElement.ForegroundProperty, "sideBarColor");
        _filesButton = Ui.IconToggle("folder", window.Services["sideBar.icons.files"], () => Show("files"));
        _searchButton = Ui.IconToggle("search", window.Services["sideBar.icons.search"], () => ShowSearch(null));
        var header = new DockPanel { Margin = new Thickness(8, TitleBar.BarHeight + 4, 8, 4), LastChildFill = true };
        header.Add(new StackPanel { Orientation = Orientation.Horizontal }.Add(_filesButton, _searchButton).Docked(Dock.Left), _actions);
        _settings = Ui.IconButton("settings", window.Services["sideBar.icons.settings"], () => PreferencesWindow.Open(window));
        var footer = new DockPanel { Margin = new Thickness(8, 4, 8, 6) }.Add(_settings.Docked(Dock.Left), new Border());
        _tree = new FileTree(window);
        _search = new SearchPanel(window);
        _openScroller = new ScrollViewer { Content = _openFiles, MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _files.Add(_openHeader.Docked(Dock.Top), _openScroller.Docked(Dock.Top), new Grid().Add(_tree, _empty));
        var line = new Border { Width = 1 }.Docked(Dock.Right);
        line.Style(Border.BackgroundProperty, "itemBgColor");
        this.Add(line, header.Docked(Dock.Top), footer.Docked(Dock.Bottom), _content);
        window.Services.Preferences.Changed += OnPreferenceChanged;
        window.ActiveChanged += _tree.UpdateActive;
        UpdateTexts();
        Show(window.Services.Preferences.String("sideBarPanel"));
        UpdateFolders();
    }

    private void OnPreferenceChanged(string? key)
    {
        if (key is null or "sideBarPanel") Show(_window.Services.Preferences.String("sideBarPanel"));
        if (key is null or "openedFilesInSidebar") UpdateOpenFiles();
    }

    public void Release()
    {
        _window.Services.Preferences.Changed -= OnPreferenceChanged;
        _tree.Release();
        _search.Cancel();
    }

    public void UpdateTexts()
    {
        var texts = _window.Services;
        _filesButton.ToolTip = texts["sideBar.icons.files"];
        _searchButton.ToolTip = texts["sideBar.icons.search"];
        _settings.ToolTip = texts["sideBar.icons.settings"];
        _actions.Children.Clear();
        _actions.Add(Ui.IconButton("file-add", texts["contextMenu.sideBar.newFile"], () => _tree.BeginNew(false), 16), Ui.IconButton("folder-add", texts["menu.file.addFolder"], () => _window.ShowFolderDialog(add: true), 16),
            Ui.IconButton("collapse-all", texts["sideBar.toc.collapseAll"], _tree.CollapseAll, 16));
        _openHeader.Children.Clear();
        var saveAll = Ui.IconButton("save", texts["sideBar.tree.saveAll"], () => _window.Run("file.save-all"), 14).Docked(Dock.Right);
        var closeAll = Ui.IconButton("close", texts["sideBar.tree.closeAll"], () => _window.CloseTabs(static _ => true), 14).Docked(Dock.Right);
        saveAll.Width = saveAll.Height = closeAll.Width = closeAll.Height = 22;
        _openHeader.Add(closeAll, saveAll, Ui.Text(texts["sideBar.tree.openedFiles"], 12, "sideBarTitleColor", isBold: true));
        _empty.Children.Clear();
        var hint = Ui.Text(texts["sideBar.search.noFolderOpen"], 13, "sideBarColor", wraps: true);
        hint.TextAlignment = TextAlignment.Center;
        var open = Ui.Button(texts["sideBar.tree.openFolder"], () => _window.ShowFolderDialog(add: false), isPrimary: true);
        open.Margin = new Thickness(0, 14, 0, 0);
        open.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.Add(hint, open);
        _search.UpdateTexts();
        UpdateOpenFiles();
    }

    private void Show(string panel)
    {
        bool isSearch = panel == "search";
        _filesButton.IsChecked = !isSearch;
        _searchButton.IsChecked = isSearch;
        _actions.Visibility = isSearch ? Visibility.Collapsed : Visibility.Visible;
        _content.Child = isSearch ? _search : _files;
        _window.Services.Preferences.Set("sideBarPanel", isSearch ? "search" : "files");
    }

    public void ShowSearch(string? text, string? folder = null)
    {
        _window.Services.Preferences.Set("sideBarVisible", true);
        Show("search");
        _search.Focus(text, folder);
    }

    public Task PollAsync() => _tree.PollAsync();

    public void UpdateFolders()
    {
        _tree.UpdateRoots();
        _empty.Visibility = _window.Folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void UpdateOpenFiles()
    {
        bool isShown = _window.Services.Preferences.Is("openedFilesInSidebar") && _window.Tabs.Count > 0;
        _openHeader.Visibility = _openScroller.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
        _openFiles.Children.Clear();
        if (!isShown) return;
        foreach (var tab in _window.Tabs)
        {
            bool isActive = tab == _window.ActiveTab;
            var close = Ui.IconButton("close", _window.Services["contextMenu.tabs.close"], () => _window.CloseTab(tab), 12);
            close.Width = close.Height = 20;
            close.Visibility = Visibility.Hidden;
            var dot = Ui.Text(tab.IsModified ? "●" : "", 9, "themeColor");
            dot.Margin = new Thickness(0, 0, 4, 0);
            var name = Ui.Text(tab.Title, 13, isActive ? "themeColor" : "sideBarColor");
            if (tab.IsPreview) name.FontStyle = FontStyles.Italic;
            var row = new DockPanel { Height = 26, Background = Brushes.Transparent, ToolTip = tab.Path ?? tab.Title };
            row.Margin = new Thickness(0);
            var icon = new Icon("file", 15) { Margin = new Thickness(24, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(TextElement.ForegroundProperty, "sideBarIconColor");
            row.Add(icon.Docked(Dock.Left), close.Docked(Dock.Right), dot.Docked(Dock.Right), name);
            row.MouseEnter += (_, _) => { close.Visibility = Visibility.Visible; row.Style(BackgroundProperty, "sideBarItemHoverBgColor"); };
            row.MouseLeave += (_, _) => { close.Visibility = Visibility.Hidden; row.Background = Brushes.Transparent; };
            row.MouseLeftButtonUp += (_, _) => _window.Activate(tab);
            row.MouseRightButtonUp += (_, e) => { e.Handled = true; _window.OpenTabMenu(tab); };
            _openFiles.Children.Add(row);
        }
    }

    public void Reveal(string? path, bool force = false)
    {
        if (path is null || !force && !_window.Services.Preferences.Is("autoRevealInSidebar")) return;
        if (force)
        {
            _window.Services.Preferences.Set("sideBarVisible", true);
            Show("files");
        }
        if (!_tree.Reveal(path) && force) _window.Notify(_window.Services["sideBar.tree.fileOutsideFolders"]);
    }
}

/// <summary>Search in all files of the open folders. Results appear while the search still runs.</summary>
internal sealed class SearchPanel : DockPanel
{
    private const int MostResults = 5000;
    private readonly MainWindow _window;
    private readonly TextBox _input = new();
    private readonly ToggleButton _case, _word, _regex;
    private readonly TextBlock _status = Ui.Text("", 12, "sideBarColor", wraps: true);
    private readonly ObservableCollection<SearchRow> _rows = [];
    private readonly ListBox _list = new();
    private readonly System.Windows.Threading.DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private CancellationTokenSource? _running;
    private string? _folder;
    private int _files, _matches;

    internal sealed class SearchRow(FileMatches file, LineMatch? match, bool isExpanded = true)
    {
        public FileMatches File { get; } = file;
        public LineMatch? Match { get; } = match;
        public bool IsExpanded { get; set; } = isExpanded;
    }

    public SearchPanel(MainWindow window)
    {
        _window = window;
        _case = Ui.IconToggle("case", "", Search, 16);
        _word = Ui.IconToggle("word", "", Search, 16);
        _regex = Ui.IconToggle("regex", "", Search, 16);
        foreach (var button in (ToggleButton[])[_case, _word, _regex]) button.Width = button.Height = 24;
        var options = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 3, 0) }.Add(_case, _word, _regex);
        _input.Padding = new Thickness(6, 0, 78, 0);
        var box = new Grid { Margin = new Thickness(10, 4, 10, 6) }.Add(_input, options);
        _status.Margin = new Thickness(12, 0, 12, 6);
        _list.ItemsSource = _rows;
        _list.ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(SearchRowView)) };
        _list.Style(Control.ForegroundProperty, "sideBarColor");
        this.Add(box.Docked(Dock.Top), _status.Docked(Dock.Top), _list);
        _delay.Tick += (_, _) => Search();
        _input.TextChanged += (_, _) => { _delay.Stop(); _delay.Start(); };
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Search();
            else if (e.Key == Key.Escape) window.FocusEditor();
        };
        _list.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is SearchRow row) Open(row);
        }), true);
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _list.SelectedItem is SearchRow row) Open(row);
        };
    }

    public void UpdateTexts()
    {
        var texts = _window.Services;
        _input.Tag = texts["sideBar.search.searchInFolders"];
        _case.ToolTip = texts["search.caseSensitive"];
        _word.ToolTip = texts["search.wholeWord"];
        _regex.ToolTip = texts["search.useRegex"];
    }

    public void Focus(string? text, string? folder)
    {
        _folder = folder;
        if (!string.IsNullOrEmpty(text) && !text.Contains('\n')) _input.Text = text;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            _input.Focus();
            _input.SelectAll();
        });
        if (folder is not null) Search();
    }

    public void Cancel() => _running?.Cancel();

    private async void Search()
    {
        _delay.Stop();
        _running?.Cancel();
        _rows.Clear();
        _files = _matches = 0;
        var services = _window.Services;
        var query = new SearchQuery(_input.Text, _case.IsChecked == true, _word.IsChecked == true, _regex.IsChecked == true);
        _status.Text = "";
        if (query.Pattern.Length == 0) return;
        if (_window.Folders.Count == 0)
        {
            _status.Text = services["sideBar.search.noFolderOpen"];
            return;
        }
        if (new TextSearch(query).Error is not null)
        {
            _status.Text = services.Texts.Format("search.invalidRegex", ("pattern", query.Pattern));
            return;
        }
        var cancellation = _running = new CancellationTokenSource();
        var preferences = services.Preferences;
        var options = new FolderSearchOptions
        {
            Exclusions = preferences.List("searchExclusions"), MaxFileSize = FolderSearchOptions.ParseSize(preferences.String("searchMaxFileSize"), 32 << 20), IncludeHidden = preferences.Is("searchIncludeHidden"),
            UseIgnoreFiles = !preferences.Is("searchNoIgnore"), FollowLinks = preferences.Is("searchFollowSymlinks"),
        };
        string[] folders = _folder is null ? [.. _window.Folders] : [_folder];
        var found = new System.Collections.Concurrent.ConcurrentQueue<FileMatches>();
        var timer = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(80), System.Windows.Threading.DispatcherPriority.Background, (_, _) => Take(), Dispatcher);
        try
        {
            await Task.Run(() =>
            {
                foreach (string folder in folders) FolderSearch.Run(folder, query, options, found.Enqueue, cancellation.Token);
            }, cancellation.Token);
        }
        catch (OperationCanceledException) { }
        catch (AggregateException) { }
        timer.Stop();
        if (_running != cancellation) return;
        Take();
        if (_matches == 0) _status.Text = services["sideBar.search.noResultsFound"];

        void Take()
        {
            if (_running != cancellation) return;
            while (found.TryDequeue(out var file))
            {
                if (_matches >= MostResults)
                {
                    cancellation.Cancel();
                    _status.Text = services.Texts.Format("search.searchLimited", ("count", MostResults));
                    return;
                }
                _files++;
                _matches += file.Matches.Count;
                _rows.Add(new SearchRow(file, null));
                foreach (var match in file.Matches) _rows.Add(new SearchRow(file, match));
            }
            if (_matches > 0) _status.Text = services.Texts.Format("search.searchResultInfo", ("matchCount", _matches), ("fileCount", _files));
        }
    }

    private async void Open(SearchRow row)
    {
        if (row.Match is not { } match)
        {
            int index = _rows.IndexOf(row);
            row.IsExpanded = !row.IsExpanded;
            _rows.RemoveAt(index);
            _rows.Insert(index, row);
            if (row.IsExpanded) for (int i = 0; i < row.File.Matches.Count; i++) _rows.Insert(index + 1 + i, new SearchRow(row.File, row.File.Matches[i]));
            else while (index + 1 < _rows.Count && _rows[index + 1].Match is not null) _rows.RemoveAt(index + 1);
            return;
        }
        if (await _window.OpenFileAsync(row.File.Path, _window.Services.Preferences.Is("openFilesInPreviewMode")) is not { Session: { } session }) return;
        int line = Math.Min(match.Line, session.Text.LineCount - 1), start = Math.Min(session.Text.Length, session.Text.LineStart(line) + match.Start);
        _window.GoTo(start, Math.Min(match.Length, session.Text.Length - start));
    }
}

internal sealed class SearchRowView : DockPanel
{
    public SearchRowView()
    {
        Height = 26;
        Background = Brushes.Transparent;
        DataContextChanged += (_, _) => Update();
    }

    private void Update()
    {
        Children.Clear();
        if (DataContext is not SearchPanel.SearchRow row) return;
        if (row.Match is not { } match)
        {
            var arrow = new Icon(row.IsExpanded ? "chevron-down" : "chevron-right", 12) { Margin = new Thickness(10, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            var count = Ui.Text(row.File.Matches.Count.ToString(), 11, "editorColor50").Docked(Dock.Right);
            count.Margin = new Thickness(6, 0, 12, 0);
            var name = Ui.Text(Path.GetFileName(row.File.Path), 13, "sideBarTitleColor");
            name.Inlines.Add(new Run("  " + Path.GetFileName(Path.GetDirectoryName(row.File.Path))) { FontSize = 11, Foreground = (Brush)Application.Current.FindResource("editorColor50") });
            ToolTip = row.File.Path;
            this.Add(arrow.Docked(Dock.Left), count, name);
            return;
        }
        ToolTip = null;
        int end = Math.Min(match.Preview.Length, match.PreviewStart + match.Length);
        var text = Ui.Text("", 13, "sideBarColor");
        text.Margin = new Thickness(27, 0, 8, 0);
        text.Inlines.Add(new Run(match.Preview[..match.PreviewStart]));
        text.Inlines.Add(new Run(match.Preview[match.PreviewStart..end]) { Background = (Brush)Application.Current.FindResource("themeColor20"), Foreground = (Brush)Application.Current.FindResource("sideBarTitleColor") });
        text.Inlines.Add(new Run(match.Preview[end..]));
        Children.Add(text);
    }
}
