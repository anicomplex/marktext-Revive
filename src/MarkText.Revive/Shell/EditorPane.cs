using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shell;
using System.Windows.Threading;
using MarkText.Revive.Editor;

namespace MarkText.Revive.Shell;

/// <summary>The editor with its scroll bar and with the tools that float above the text.</summary>
internal sealed class EditorPane : Grid
{
    private readonly AppServices _services;
    private readonly ScrollBar _bar = new() { HorizontalAlignment = HorizontalAlignment.Right, SmallChange = 48, Margin = new Thickness(0, 0, 0, ScrollPill.Edge) };
    /// <summary>What is left to the edge of the window beside the scroll bar, to change the size of the window with.</summary>
    private readonly Border _grip = new() { Width = ScrollPill.Edge, HorizontalAlignment = HorizontalAlignment.Right, Background = Brushes.Transparent, IsHitTestVisible = false };
    private double _wantedScroll = -1;
    private bool _isUpdating;

    public EditorPane(AppServices services, EditorSession session)
    {
        _services = services;
        View = new EditorView(session, CreatePalette(1)) { Services = services.Editor };
        Overlay = new Canvas { ClipToBounds = false };
        Children.Add(View);
        Children.Add(Overlay);
        Children.Add(_bar);
        Children.Add(_grip);
        // The edge that resizes the window lies inside of it and would cover the greater part of the bar.
        WindowChrome.SetIsHitTestVisibleInChrome(_bar, true);
        View.ScrollChanged += UpdateBar;
        View.SizeChanged += (_, _) => UpdateBar();
        View.ZoomRequested += step => services.Preferences.Set("zoom", Math.Clamp(Math.Round(services.Preferences.Number("zoom") + step * 0.1, 2), 0.5, 3));
        _bar.Scroll += (_, _) =>
        {
            if (!_isUpdating) View.DragScrollTo(_bar.Value);
        };
        Tools = new EditorTools(services, this);
        services.Preferences.Changed += OnPreferenceChanged;
        services.ThemeChanged += ApplyPalette;
        Loaded += (_, _) =>
        {
            ApplyPalette();
            if (Window.GetWindow(this) is not MainWindow) return;
            _grip.IsHitTestVisible = true;
            _grip.Style = (Style)FindResource("WindowGrip");
        };
        ApplyModes();
    }

    public EditorView View { get; }
    public Canvas Overlay { get; }
    public EditorTools Tools { get; }

    public string? BaseFolder
    {
        get => View.BaseFolder;
        set => View.BaseFolder = value;
    }

    private Palette CreatePalette(double pixelsPerDip) => new(_services.Theme, _services.Preferences, Math.Clamp(_services.Preferences.Number("zoom"), 0.5, 3), pixelsPerDip);

    private void ApplyPalette()
    {
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip, zoom = Math.Clamp(_services.Preferences.Number("zoom"), 0.5, 3);
        if (View.Palette.Theme == _services.Theme && View.Palette.PixelsPerDip == pixelsPerDip && View.Palette.Zoom == zoom && !_isStale) return;
        _isStale = false;
        View.SetPalette(CreatePalette(pixelsPerDip));
    }

    private bool _isStale;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ApplyPalette();
    }

    private void ApplyModes()
    {
        View.SetFocusMode(_services.Preferences.Is("focus"));
        View.SetTypewriterMode(_services.Preferences.Is("typewriter"));
        View.Suggests = !_services.Preferences.Is("hideQuickInsertHint");
        _bar.Visibility = _services.Preferences.Is("hideScrollbar") ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnPreferenceChanged(string? key)
    {
        switch (key)
        {
            case null or "fontSize" or "lineHeight" or "codeFontSize" or "editorFontFamily" or "codeFontFamily" or "tabSize" or "editorLineWidth" or "zoom" or "smoothScrolling"
                or "codeBlockLineNumbers" or "sourceCodeLineNumbers" or "wrapCodeBlocks" or "mermaidLightTheme" or "mermaidDarkTheme" or "sequenceTheme" or "textDirection":
                _isStale = true;
                ApplyPalette();
                break;
            case "focus" or "typewriter" or "hideScrollbar" or "hideQuickInsertHint":
                ApplyModes();
                return;
            case "loadRemoteImages":
                View.ReloadImages();
                return;
        }
        var markdown = _services.Preferences.Markdown;
        if (View.Session.Markdown.Options != markdown)
        {
            View.Session.Markdown.Options = markdown;
            View.Reset();
        }
        var settings = _services.Preferences.Editor;
        if (View.Session.Settings == settings) return;
        View.Session.Settings = settings;
        View.Reset();
    }

    public bool IsSourceMode
    {
        get => View.Session.SourceMode;
        set
        {
            if (View.Session.SourceMode == value) return;
            View.Session.SourceMode = value;
            View.Reset();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => View.RevealCaret(center: true));
        }
    }

    private void UpdateBar()
    {
        _isUpdating = true;
        double viewport = View.ActualHeight, most = Math.Max(0, View.ExtentHeight - viewport);
        _bar.ViewportSize = viewport;
        _bar.LargeChange = Math.Max(1, viewport * 0.9);
        _bar.Maximum = most;
        _bar.Value = Math.Min(most, View.VerticalOffset);
        _bar.IsEnabled = _bar.IsHitTestVisible = most > 0;
        _bar.Opacity = most > 0 ? 1 : 0;
        _isUpdating = false;
        if (_wantedScroll >= 0 && viewport > 0)
        {
            double offset = _wantedScroll;
            _wantedScroll = -1;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => View.ScrollTo(offset));
        }
    }

    /// <summary>Restores a position once the editor knows its size.</summary>
    public void ScrollWhenReady(double offset) => _wantedScroll = offset;

    public void Detach()
    {
        _services.Preferences.Changed -= OnPreferenceChanged;
        _services.ThemeChanged -= ApplyPalette;
    }
}
