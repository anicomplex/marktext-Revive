using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Editor;

namespace MarkText.Revive.Shell;

/// <summary>An editor window: caption, sidebar, tabs, outline and the document that is shown.</summary>
internal sealed partial class MainWindow : Window
{
    private readonly Grid _root = new(), _workspace = new(), _content = new();
    private readonly ColumnDefinition _sideColumn = new() { Width = new GridLength(0) }, _tocLeft = new() { Width = GridLength.Auto }, _tocRight = new() { Width = GridLength.Auto };
    private readonly RowDefinition _captionRow = new() { Height = new GridLength(TitleBar.BarHeight) };
    private readonly TitleBar _titleBar;
    private readonly TabStrip _strip;
    private readonly Border _host = new();
    private readonly SideBar _sideBar;
    private readonly GridSplitter _splitter = new() { Width = 4, HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent, Focusable = false };
    private readonly OutlinePanel _outline;
    private readonly FindBar _find;
    private readonly CommandPalette _palette;
    private readonly Notifications _notifications = new();
    private readonly WelcomePage _welcome;
    private readonly bool _isNative;
    private Menu? _menuBar;
    private bool _isFullScreen;
    private (WindowState State, WindowStyle Style, ResizeMode Resize) _beforeFullScreen;

    public MainWindow(AppServices services, Session? restored = null)
    {
        Services = services;
        Title = "MarkText Revive";
        Width = 1200;
        Height = 800;
        MinWidth = 550;
        MinHeight = 350;
        AllowDrop = true;
        _isNative = services.Preferences.String("titleBarStyle") == "native";
        if (!_isNative)
        {
            // WPF has no picture for a moment whenever the size changes, and then the frame of the system shows through. Here it
            // fills the whole window, and Backdrop gives it a color that nobody notices. In its own it is white, or half transparent.
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = TitleBar.BarHeight, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(-1), CornerRadius = default, UseAeroCaptionButtons = false });
        }
        Ui.Prepare(this, services);
        Folders = [.. restored?.Folders ?? []];
        Commands = CreateCommands();
        _titleBar = new TitleBar(this) { HasWindowButtons = !_isNative };
        _strip = new TabStrip(this);
        _sideBar = new SideBar(this);
        _outline = new OutlinePanel(this);
        _find = new FindBar(this);
        _palette = new CommandPalette(this);
        _welcome = new WelcomePage(this);
        BuildLayout();
        _content.Style(System.Windows.Controls.Panel.BackgroundProperty, "editorBgColor");
        if (!_isNative) Backdrop = new Backdrop(this, services, _titleBar, _strip, _sideBar);
        Restore(restored?.Window);
        InitializeFiles();
        services.Windows.Add(this);
        services.Preferences.Changed += OnPreferenceChanged;
        services.LanguageChanged += OnLanguageChanged;
        services.Keybindings.Changed += OnKeybindingsChanged;
        Closed += (_, _) =>
        {
            services.Preferences.Changed -= OnPreferenceChanged;
            services.LanguageChanged -= OnLanguageChanged;
            services.Keybindings.Changed -= OnKeybindingsChanged;
        };
        ApplyLayout();
        ShowActive();
        SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(OnMessage);
            if (!_isNative) SystemButtons.Remove(this);
        };
        ContentRendered += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => WarmUp.Start(services.Theme, services.Preferences, VisualTreeHelper.GetDpi(this).PixelsPerDip));
        LocationChanged += (_, _) => services.SessionChanged();
        SizeChanged += (_, _) => services.SessionChanged();
    }

    public AppServices Services { get; }
    public ObservableCollection<DocumentTab> Tabs { get; } = [];
    public DocumentTab? ActiveTab { get; private set; }
    public EditorView? View => ActiveTab?.View;
    public ObservableCollection<string> Folders { get; }
    public WordCount? SelectionCount { get; private set; }
    public SideBar SideBar => _sideBar;
    public Backdrop? Backdrop { get; }
    public OutlinePanel Outline => _outline;
    public FindBar Find => _find;
    public Notifications Notifications => _notifications;

    /// <summary>Raised when another document is shown or its content was loaded.</summary>
    public event Action? ActiveChanged;

    private void BuildLayout()
    {
        _root.ColumnDefinitions.Add(_sideColumn);
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });
        _workspace.RowDefinitions.Add(_captionRow);
        _workspace.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _workspace.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _content.ColumnDefinitions.Add(_tocLeft);
        _content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _content.ColumnDefinitions.Add(_tocRight);
        _content.Add(_outline, _host.At(column: 1), _find.At(column: 1), _notifications.At(column: 1));
        _workspace.Add(new Border().Style(Border.BackgroundProperty, "frameBgColor"), _strip.At(1), _content.At(2));
        _root.Add(_sideBar, _workspace.At(column: 1), _splitter.At(column: 1), _titleBar.At(columnSpan: 2), _palette.At(columnSpan: 2));
        _splitter.DragDelta += (_, e) =>
        {
            e.Handled = true;
            double width = Math.Clamp(_sideColumn.ActualWidth + e.HorizontalChange, 180, Math.Max(180, ActualWidth - 300));
            _sideColumn.Width = new GridLength(width);
            Services.Preferences.Set("sideBarWidth", (int)width);
        };
        Content = new Border { Child = _root };
        StateChanged += (_, _) =>
        {
            // A maximized window reaches over the edges of the screen by the width of its frame.
            ((Border)Content).Padding = WindowState == WindowState.Maximized && !_isNative && !_isFullScreen ? new Thickness(SystemParameters.WindowResizeBorderThickness.Left + 4) : default;
            if (WindowState != WindowState.Minimized) Services.SessionChanged();
        };
    }

    /// <summary>Covers the window below its caption with an element, or uncovers it.</summary>
    public void Overlay(UIElement? element)
    {
        if (_overlay is not null) _root.Children.Remove(_overlay);
        _overlay = element;
        if (element is not null) _root.Children.Insert(_root.Children.IndexOf(_titleBar), element.At(columnSpan: 2));
    }

    private UIElement? _overlay;

    private void Restore(WindowPlacement? state)
    {
        if (state is null || !Services.Preferences.Is("restoreLayoutState")) return;
        var area = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var bounds = new Rect(state.Left, state.Top, Math.Max(MinWidth, state.Width), Math.Max(MinHeight, state.Height));
        // The monitor it was on may be gone. The caption must stay reachable.
        if (!area.IntersectsWith(new Rect(bounds.X + 60, bounds.Y, Math.Max(1, bounds.Width - 120), TitleBar.BarHeight))) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        (Left, Top, Width, Height) = (bounds.X, bounds.Y, bounds.Width, bounds.Height);
        if (state.IsMaximized) WindowState = WindowState.Maximized;
    }

    public Session Describe()
    {
        var bounds = RestoreBounds.IsEmpty ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        bool isPlaced = !double.IsNaN(bounds.X) && !double.IsInfinity(bounds.X);
        var tabs = Tabs.Where(static t => t.Path is not null || t.IsModified).ToList();
        return new Session([.. tabs.Select(static t => t.Describe())], ActiveTab is null ? -1 : tabs.IndexOf(ActiveTab), [.. Folders],
            isPlaced ? new WindowPlacement(bounds.X, bounds.Y, bounds.Width, bounds.Height, WindowState == WindowState.Maximized) : null);
    }

    // ---- Layout and settings -----------------------------------------------------------------------------------

    private void ApplyLayout()
    {
        var preferences = Services.Preferences;
        bool side = preferences.Is("sideBarVisible") && !_isFullScreen;
        _sideBar.Visibility = _splitter.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        _sideColumn.Width = new GridLength(side ? Math.Clamp(preferences.Int("sideBarWidth"), 180, 1000) : 0);
        bool tabs = preferences.Is("tabBarVisible");
        _strip.Visibility = tabs ? Visibility.Visible : Visibility.Collapsed;
        bool isRight = preferences.String("tocPosition") == "right";
        _outline.At(column: isRight ? 2 : 0);
        _outline.IsOnRight = isRight;
        _outline.Visibility = preferences.Is("tocVisible") ? Visibility.Visible : Visibility.Collapsed;
        if (!_isNative) return;
        if (_menuBar is null)
        {
            _menuBar = new Menu { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            _captionRow.Height = new GridLength(2 * TitleBar.BarHeight);
            _titleBar.Margin = new Thickness(0, TitleBar.BarHeight, 0, 0);
            _titleBar.MenuButton.Visibility = Visibility.Collapsed;
            _root.Children.Add(_menuBar.At(columnSpan: 2));
        }
        FillMenuBar();
    }

    private void OnPreferenceChanged(string? key)
    {
        if (key is null or "sideBarVisible" or "tabBarVisible" or "tocPosition" or "tocVisible") ApplyLayout();
        if (key is null or "sourceCodeModeEnabled") foreach (var tab in Tabs) if (tab.Pane is { } pane) pane.IsSourceMode = Services.Preferences.Is("sourceCodeModeEnabled");
        if (key is null or "wordCount") _titleBar.UpdateCount();
        if (key is null or "titleBarPath") _titleBar.Fit();
        if (key is null or "watcherUsePolling")
        {
            UpdateWatchers();
            _sideBar.UpdateFolders();
        }
    }

    private void OnLanguageChanged() => Dispatcher.BeginInvoke(() =>
    {
        // Most texts are read when something opens. What is always visible is written again.
        _sideBar.UpdateTexts();
        _outline.UpdateTexts();
        _find.UpdateTexts();
        _titleBar.UpdateTexts();
        _strip.Rebuild();
        _welcome.UpdateTexts();
        if (_menuBar is not null) FillMenuBar();
    });

    private void OnKeybindingsChanged()
    {
        if (_menuBar is not null) FillMenuBar();
    }

    public void ToggleMaximized() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    public void ToggleTopmost()
    {
        Topmost = !Topmost;
        _titleBar.UpdatePin();
    }

    public void ToggleFullScreen()
    {
        if (_isFullScreen)
        {
            _isFullScreen = false;
            (WindowStyle, ResizeMode) = (_beforeFullScreen.Style, _beforeFullScreen.Resize);
            WindowState = WindowState.Normal;
            WindowState = _beforeFullScreen.State;
        }
        else
        {
            _beforeFullScreen = (WindowState, WindowStyle, ResizeMode);
            _isFullScreen = true;
            WindowState = WindowState.Normal;
            (WindowStyle, ResizeMode) = (WindowStyle.None, ResizeMode.NoResize);
            WindowState = WindowState.Maximized;
        }
        _titleBar.HasWindowButtons = !_isNative && !_isFullScreen;
        _titleBar.HasPin = !_isFullScreen;
        ApplyLayout();
    }

    public bool IsFullScreen => _isFullScreen;

    // ---- Tabs --------------------------------------------------------------------------------------------------

    public DocumentTab NewTab(string text = "", string? title = null)
    {
        int number = 1;
        while (Services.Windows.SelectMany(static w => w.Tabs).Concat(Tabs).Any(t => t.Title == $"Untitled-{number}")) number++;
        var tab = new DocumentTab(Services, title ?? $"Untitled-{number}");
        if (text.Length > 0) tab.Session!.Document.Insert(0, EditorSession.NormalizeNewlines(text));
        AddTab(tab);
        Activate(tab);
        return tab;
    }

    private void AddTab(DocumentTab tab, int index = -1)
    {
        tab.PropertyChanged += OnTabChanged;
        tab.AutoSaveDue += OnAutoSaveDue;
        tab.Loaded += Connect;
        if (tab.IsLoaded) Connect(tab);
        Tabs.Insert(index < 0 ? Tabs.Count : index, tab);
        // More than one document needs the tabs to get from one to the other.
        if (Tabs.Count > 1 && !Services.Preferences.Is("tabBarVisible") && !_wasTabBarHidden) Services.Preferences.Set("tabBarVisible", true);
        _strip.Rebuild();
        _sideBar.UpdateOpenFiles();
        Services.SessionChanged();
    }

    /// <summary>The user closed the tab bar, so it does not open again on its own.</summary>
    private bool _wasTabBarHidden;

    private void Connect(DocumentTab tab)
    {
        var view = tab.View!;
        view.LinkOpened += url => OpenLink(url);
        view.ContextMenuRequested += point => OpenEditorMenu(tab, point);
        view.Edited += () => _find.OnEdited(tab);
        tab.Session!.SelectionChanged += (_, _) => OnSelectionChanged(tab);
        view.Scrolled += () =>
        {
            if (tab == ActiveTab) _outline.Follow(isScrolling: true);
        };
        tab.Session.Markdown.BlocksChanged += (_, _) =>
        {
            if (tab == ActiveTab) _outline.Refresh();
        };
        tab.Pane!.Tools.Connect(this, tab);
    }

    private void Release(DocumentTab tab)
    {
        tab.PropertyChanged -= OnTabChanged;
        tab.AutoSaveDue -= OnAutoSaveDue;
        tab.Pane?.Detach();
    }

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender != ActiveTab)
        {
            if (e.PropertyName is nameof(DocumentTab.IsModified) or nameof(DocumentTab.Path)) _sideBar.UpdateOpenFiles();
            return;
        }
        if (e.PropertyName == nameof(DocumentTab.Statistics)) _titleBar.UpdateCount();
        else _titleBar.Update();
        if (e.PropertyName is nameof(DocumentTab.IsModified) or nameof(DocumentTab.Path)) _sideBar.UpdateOpenFiles();
        if (e.PropertyName == nameof(DocumentTab.Path)) Title = ActiveTab!.Title + " - MarkText Revive";
    }

    private int _selectionVersion;

    private void OnSelectionChanged(DocumentTab tab)
    {
        if (tab != ActiveTab) return;
        _outline.Follow(isScrolling: false);
        int version = ++_selectionVersion;
        if (tab.Session!.Selection.IsEmpty)
        {
            if (SelectionCount is null) return;
            SelectionCount = null;
            _titleBar.UpdateCount();
            return;
        }
        // Dragging changes the selection many times a second, only the last one is counted.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, async () =>
        {
            if (version != _selectionVersion) return;
            string text = tab.Session.SelectedText;
            var count = text.Length < 20_000 ? WordCount.Of(text) : await Task.Run(() => WordCount.Of(text));
            if (version != _selectionVersion) return;
            SelectionCount = count;
            _titleBar.UpdateCount();
        });
    }

    public async void Activate(DocumentTab tab, bool focus = true)
    {
        if (ActiveTab != tab)
        {
            ActiveTab = tab;
            SelectionCount = null;
            ShowActive();
            Services.SessionChanged();
        }
        if (!tab.IsLoaded)
        {
            try { await tab.EnsureLoadedAsync(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                Notify($"{tab.Title}: {e.Message}", isError: true);
                RemoveTab(tab);
                return;
            }
            if (ActiveTab != tab) return;
            ShowActive();
        }
        if (focus && IsLoaded) FocusEditor();
    }

    public void FocusEditor() => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => View?.Focus());

    private void ShowActive()
    {
        _host.Child = Tabs.Count == 0 ? _welcome : ActiveTab?.Pane;
        Title = ActiveTab is null ? "MarkText Revive" : ActiveTab.Title + " - MarkText Revive";
        _titleBar.Update();
        _strip.UpdateActive();
        _sideBar.UpdateOpenFiles();
        _sideBar.Reveal(ActiveTab?.Path);
        _outline.Refresh(true);
        _find.OnDocumentChanged();
        ActiveChanged?.Invoke();
        if (ActiveTab is { IsLoaded: true }) CheckOnDisk(ActiveTab);
    }

    public void MoveTab(int from, int to)
    {
        Tabs.Move(from, to);
        _strip.Rebuild();
        _sideBar.UpdateOpenFiles();
        Services.SessionChanged();
    }

    private void CycleTab(int step)
    {
        if (Tabs.Count > 1 && ActiveTab is not null) Activate(Tabs[(Tabs.IndexOf(ActiveTab) + step + Tabs.Count) % Tabs.Count]);
    }

    private void RemoveTab(DocumentTab tab)
    {
        int index = Tabs.IndexOf(tab);
        if (index < 0) return;
        Release(tab);
        tab.Close();
        Tabs.RemoveAt(index);
        if (ActiveTab == tab)
        {
            ActiveTab = null;
            if (Tabs.Count > 0) Activate(Tabs[Math.Min(index, Tabs.Count - 1)]);
            else ShowActive();
        }
        _strip.Rebuild();
        _sideBar.UpdateOpenFiles();
        Services.SessionChanged();
    }

    // ---- Messages ----------------------------------------------------------------------------------------------

    public void Notify(string message, bool isError = false, params (string Label, Action Run)[] actions) => _notifications.Show(message, isError, actions);

    private bool IsOverMaximize(nint lParam)
    {
        var button = _titleBar.MaximizeButton;
        if (!button.IsVisible) return false;
        var point = button.PointFromScreen(new Point((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF)));
        return point.X >= 0 && point.Y >= 0 && point.X < button.ActualWidth && point.Y < button.ActualHeight;
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int NonClientHitTest = 0x0084, NonClientDown = 0x00A1, NonClientUp = 0x00A2, NonClientLeave = 0x02A2, HorizontalWheel = 0x020E, MaximizeButton = 9;
        switch (message)
        {
            // Windows 11 shows its snap layouts only over something that says it is a maximize button.
            case NonClientHitTest when !_isNative && !_isFullScreen && IsOverMaximize(lParam):
                handled = true;
                _titleBar.MaximizeButton.Style(Control.BackgroundProperty, "hover");
                return MaximizeButton;
            case NonClientHitTest or NonClientLeave when !_isNative:
                _titleBar.MaximizeButton.Background = Brushes.Transparent;
                break;
            case NonClientDown when wParam == MaximizeButton:
                handled = true;
                break;
            case NonClientUp when wParam == MaximizeButton:
                handled = true;
                ToggleMaximized();
                break;
            case HorizontalWheel when View is { IsMouseOver: true } view:
                handled = view.ScrollSideways(Mouse.GetPosition(view), (short)((wParam >> 16) & 0xFFFF));
                break;
        }
        return 0;
    }
}
