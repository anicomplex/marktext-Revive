using System.Globalization;
using System.Windows.Controls;
using System.Windows.Documents;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Editor;

namespace MarkText.Revive.Shell;

/// <summary>Old versions of a document: what has changed since, the text itself, and the way back.</summary>
internal sealed class HistoryDialog
{
    internal sealed record Row(DocumentVersion Version, DocumentVersion? Before);

    /// <summary>More than this takes long to compare, and nobody reads it.</summary>
    private const int MostCharacters = 20_000_000;

    private readonly MainWindow _window;
    private readonly AppServices _services;
    private readonly Window _dialog;
    private readonly ListBox _versions = new() { Padding = new Thickness(0, 4, 0, 0) }, _lines = new() { Focusable = false, Padding = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _message = Ui.Text("", 13, "editorColor60", wraps: true), _summary = Ui.Text("", 12, "editorColor60");
    private readonly Border _content = new() { Visibility = Visibility.Collapsed };
    private readonly ComboBox _comparison = new() { Width = 260 };
    private readonly Button _restore, _open, _delete;
    private string? _path;
    private EditorPane? _pane;
    private CancellationTokenSource? _running;
    private bool _showsContent;
    private string? _text;

    public static void Show(MainWindow window, string? path)
    {
        var dialog = new HistoryDialog(window, path);
        dialog._dialog.ShowDialog();
        window.FocusEditor();
    }

    private HistoryDialog(MainWindow window, string? path)
    {
        (_window, _services, _path) = (window, window.Services, path);
        _dialog = Dialogs.Create(window, _services["revive.historyTitle"], 1040);
        _dialog.SizeToContent = SizeToContent.Manual;
        _dialog.ResizeMode = ResizeMode.CanResize;
        (_dialog.Height, _dialog.MinWidth, _dialog.MinHeight) = (680, 720, 400);
        _dialog.Closed += (_, _) =>
        {
            _running?.Cancel();
            _pane?.Detach();
        };

        _versions.ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(VersionRow)) };
        _versions.SelectionChanged += (_, _) => Load();
        _lines.ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(ComparedRow)) };
        _lines.ItemContainerStyle = (Style)Application.Current.FindResource("Still");
        _message.HorizontalAlignment = HorizontalAlignment.Center;
        _message.VerticalAlignment = VerticalAlignment.Center;
        _message.Margin = new Thickness(40);

        foreach (string key in (string[])["revive.compareNow", "revive.compareBefore"]) _comparison.Items.Add(new ComboBoxItem { Content = _services[key] });
        _comparison.SelectedIndex = 0;
        _comparison.SelectionChanged += (_, _) => Load();
        System.Windows.Automation.AutomationProperties.SetName(_comparison, _services["revive.changes"]);
        var view = new ComboBox { Width = 110, Margin = new Thickness(0, 0, 8, 0) };
        foreach (string key in (string[])["revive.changes", "revive.content"]) view.Items.Add(new ComboBoxItem { Content = _services[key] });
        view.SelectedIndex = 0;
        view.SelectionChanged += (_, _) =>
        {
            _showsContent = view.SelectedIndex == 1;
            _comparison.Visibility = _showsContent ? Visibility.Collapsed : Visibility.Visible;
            Load();
        };
        System.Windows.Automation.AutomationProperties.SetName(view, _services["revive.historyTitle"]);
        _summary.VerticalAlignment = VerticalAlignment.Center;
        _summary.Margin = new Thickness(14, 0, 0, 0);
        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 12, 16, 8) }.Add(view, _comparison, _summary);

        _restore = Ui.Button(_services["revive.restore"], Restore, isPrimary: true);
        _open = Ui.Button(_services["revive.openCopy"], () =>
        {
            if (_text is null || _path is null) return;
            _dialog.Close();
            _window.NewTab(EditorSession.NormalizeNewlines(_text), Path.GetFileName(_path));
        });
        _delete = Ui.Button(_services["revive.deleteVersion"], () =>
        {
            if (_versions.SelectedItem is not Row row) return;
            int at = _versions.SelectedIndex;
            _services.History.Enqueue(() => HistoryStore.Delete(row.Version));
            Fill(at);
        });
        foreach (var button in (Button[])[_restore, _open]) button.Margin = new Thickness(8, 0, 0, 0);
        var bottom = new DockPanel { Margin = new Thickness(16, 10, 16, 16), LastChildFill = false }.Add(_restore.Docked(Dock.Right), _open.Docked(Dock.Right), Ui.Button(_services["dialog.close"], _dialog.Close).Docked(Dock.Right), _delete.Docked(Dock.Left));

        var left = new DockPanel { Width = 270 }.Style(Panel.BackgroundProperty, "sideBarBgColor");
        var documents = new ComboBox { Margin = new Thickness(12, 12, 12, 6), MaxDropDownHeight = 420 };
        System.Windows.Automation.AutomationProperties.SetName(documents, _services["menu.file.file"]);
        left.Add(documents.Docked(Dock.Top), _versions);
        var line = new Border { Height = 1 }.Style(Border.BackgroundProperty, "line");
        var end = new Border { Height = 1 }.Style(Border.BackgroundProperty, "line");
        _dialog.Content = new DockPanel().Add(left.Docked(Dock.Left), top.Docked(Dock.Top), bottom.Docked(Dock.Bottom), end.Docked(Dock.Bottom), line.Docked(Dock.Top), new Grid().Add(_lines, _content, _message));
        FillDocuments(documents);
        Fill(0);
    }

    private async void FillDocuments(ComboBox box)
    {
        var paths = await _services.History.Ask(_services.History.Documents, []);
        if (_path is not null && !paths.Contains(_path, StringComparer.OrdinalIgnoreCase)) paths.Insert(0, _path);
        foreach (string path in paths) box.Items.Add(new ComboBoxItem { Content = Path.GetFileName(path), ToolTip = path });
        box.SelectedIndex = paths.FindIndex(p => string.Equals(p, _path, StringComparison.OrdinalIgnoreCase));
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0) return;
            _path = paths[box.SelectedIndex];
            Fill(0);
        };
        if (_path is null && paths.Count > 0) box.SelectedIndex = 0;
    }

    private async void Fill(int select)
    {
        if (_path is not { } path)
        {
            Say(_services["revive.historyEmpty"]);
            return;
        }
        var versions = await _services.History.Ask(() => _services.History.VersionsOf(path), []);
        if (path != _path) return;
        _versions.ItemsSource = versions.Select((version, i) => new Row(version, i + 1 < versions.Count ? versions[i + 1] : null)).ToList();
        _versions.SelectedIndex = Math.Min(select, versions.Count - 1);
        if (versions.Count == 0) Say(_services[_services.Preferences.Is("history") ? "revive.historyEmpty" : "revive.historyOff"]);
        else if (_versions.ItemContainerGenerator.ContainerFromIndex(_versions.SelectedIndex) is ListBoxItem item) item.Focus();
    }

    private DocumentTab? OpenTab() => _window.Tabs.FirstOrDefault(t => t.IsLoaded && string.Equals(t.Path, _path, StringComparison.OrdinalIgnoreCase));

    private void Say(string message)
    {
        _message.Text = message;
        _lines.ItemsSource = null;
        _content.Visibility = Visibility.Collapsed;
        _summary.Text = "";
        _text = null;
        _restore.IsEnabled = _open.IsEnabled = false;
        _delete.IsEnabled = _versions.SelectedItem is not null;
    }

    /// <summary>Shows the version that is selected.</summary>
    private async void Load()
    {
        _running?.Cancel();
        var cancellation = (_running = new CancellationTokenSource()).Token;
        if (_versions.SelectedItem is not Row row || _path is not { } path) return;
        bool showsContent = _showsContent, usesBefore = _comparison.SelectedIndex == 1;
        var current = OpenTab()?.Session?.Text;
        var defaults = _services.Preferences.NewFile;
        try
        {
            var (text, lines, added, removed) = await Task.Run<(string?, List<ComparedLine>?, int, int)>(() =>
            {
                string? text = HistoryStore.Read(row.Version);
                if (text is null || showsContent) return (text, null, 0, 0);
                string other = usesBefore ? row.Before is null ? "" : HistoryStore.Read(row.Before) ?? "" : current?.ToString() ?? OnDisk(path, defaults);
                if (text.Length + other.Length > MostCharacters) return (text, null, 0, 0);
                // What came later is green, on both ways to compare.
                var (lines, added, removed) = usesBefore ? Differences.Between(other, text, cancellation: cancellation) : Differences.Between(text, other, cancellation: cancellation);
                return (text, lines, added, removed);
            }, cancellation);
            if (cancellation.IsCancellationRequested) return;
            if (text is null || !showsContent && lines is not { Count: > 0 })
            {
                Say(_services[text is null ? "revive.historyGone" : lines is null ? "revive.historyBig" : "revive.nothingChanged"]);
                if (text is null) return;
            }
            else
            {
                _message.Text = "";
                _summary.Text = showsContent ? "" : $"+{added.ToString("N0", CultureInfo.CurrentCulture)}   −{removed.ToString("N0", CultureInfo.CurrentCulture)}";
                _lines.ItemsSource = lines;
                _content.Visibility = showsContent ? Visibility.Visible : Visibility.Collapsed;
                if (showsContent) ShowText(text);
            }
            _text = text;
            _restore.IsEnabled = OpenTab() is { IsReadOnly: false };
            _open.IsEnabled = _delete.IsEnabled = true;
        }
        catch (OperationCanceledException) { }
    }

    private static string OnDisk(string path, FileFormat defaults)
    {
        try { return File.Exists(path) ? TextFile.Load(path, defaults).Text.ToString() : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    private void ShowText(string text)
    {
        _pane?.Detach();
        var markdown = new MarkdownDocument(new TextDocument(Rope.From(EditorSession.NormalizeNewlines(text))), _services.Preferences.Markdown, action => _dialog.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, action));
        _pane = new EditorPane(_services, new EditorSession(markdown, _services.Preferences.Editor) { IsReadOnly = true }) { BaseFolder = Path.GetDirectoryName(_path) };
        _content.Child = _pane;
    }

    private void Restore()
    {
        if (_text is not { } text || OpenTab() is not { } tab || _versions.SelectedItem is not Row row) return;
        _dialog.Close();
        tab.Restore(text);
        _window.Notify(_services.Texts.Format("revive.restored", ("time", TimeOf(row.Version, _services))));
    }

    internal static string TimeOf(DocumentVersion version, AppServices services)
    {
        var time = version.Utc.ToLocalTime();
        var culture = CultureInfo.CurrentCulture;
        int days = (DateTime.Today - time.Date).Days;
        string day = days == 0 ? services["revive.today"] : days == 1 ? services["revive.yesterday"] : time.ToString(time.Year == DateTime.Today.Year ? "M" : "D", culture);
        return $"{day} {time.ToString("T", culture)}";
    }
}

/// <summary>A version in the list: when, how, and by how much its length has changed.</summary>
internal sealed class VersionRow : StackPanel
{
    private readonly TextBlock _time = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis }, _notes = Ui.Text("", 12, "editorColor60");

    public VersionRow()
    {
        Margin = new Thickness(16, 7, 12, 7);
        _notes.Margin = new Thickness(0, 2, 0, 0);
        _notes.TextTrimming = TextTrimming.CharacterEllipsis;
        this.Add(_time, _notes);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not HistoryDialog.Row(var version, var before)) return;
            var services = AppServices.Current;
            _time.Text = HistoryDialog.TimeOf(version, services);
            string kind = services["revive.version" + version.Kind], length = services.Texts.Format("revive.characters", ("count", version.Length.ToString("N0", CultureInfo.CurrentCulture)));
            int more = before is null ? 0 : version.Length - before.Length;
            _notes.Text = $"{kind} · {length}" + (more == 0 ? "" : more.ToString(" (+#,0); (−#,0)", CultureInfo.CurrentCulture));
            ToolTip = _notes.Text;
            System.Windows.Automation.AutomationProperties.SetName(this, $"{_time.Text}, {_notes.Text}");
        };
    }
}

/// <summary>A line of the comparison.</summary>
internal sealed class ComparedRow : DockPanel
{
    /// <summary>A line can be a whole book. Only the surroundings of its first change are shown then.</summary>
    private const int MostCharacters = 6000;

    private static readonly Dictionary<LineChange, (Brush Line, Brush Part, string Sign)> s_looks = new()
    {
        [LineChange.Same] = (Brushes.Transparent, Brushes.Transparent, ""), [LineChange.Skipped] = (Brushes.Transparent, Brushes.Transparent, "⋯"),
        [LineChange.Added] = (Of(46, 160, 67, 30), Of(46, 160, 67, 95), "+"), [LineChange.Removed] = (Of(248, 81, 73, 30), Of(248, 81, 73, 95), "−"),
    };

    private readonly TextBlock _sign = new() { Width = 34, TextAlignment = TextAlignment.Center }, _text = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 16, 0) };

    public ComparedRow()
    {
        var services = AppServices.Current;
        var font = Fonts.Family(services.Preferences.String("codeFontFamily"), "Consolas", isCode: true);
        foreach (var block in (TextBlock[])[_sign, _text]) (block.FontFamily, block.FontSize, block.LineHeight, block.Padding) = (font, 13, 21, new Thickness(0, 1, 0, 1));
        _sign.Style(TextBlock.ForegroundProperty, "editorColor50");
        this.Add(_sign.Docked(Dock.Left), _text);
        DataContextChanged += (_, _) => Update();
    }

    private static SolidColorBrush Of(byte red, byte green, byte blue, byte alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
        brush.Freeze();
        return brush;
    }

    private void Update()
    {
        if (DataContext is not ComparedLine line) return;
        var (back, part, sign) = s_looks[line.State];
        Background = back;
        _sign.Text = sign;
        _text.Style(TextBlock.ForegroundProperty, line.State == LineChange.Skipped ? "editorColor50" : "editorColor");
        _text.Inlines.Clear();
        if (line.State == LineChange.Skipped)
        {
            _text.Text = AppServices.Current.Texts.Format("revive.linesSkipped", ("count", line.Skipped.ToString("N0", CultureInfo.CurrentCulture)));
            return;
        }
        int start = line.Text.Length <= MostCharacters ? 0 : Math.Max(0, (line.Parts.Count > 0 ? line.Parts[0].Start.Value : 0) - 200), end = Math.Min(line.Text.Length, start + MostCharacters), at = start;
        if (start > 0) _text.Inlines.Add(new Run("… "));
        foreach (var range in line.Parts)
        {
            if (range.Start.Value >= end) break;
            if (range.Start.Value > at) _text.Inlines.Add(new Run(line.Text[at..range.Start.Value]));
            at = Math.Min(end, range.End.Value);
            _text.Inlines.Add(new Run(line.Text[range.Start.Value..at]) { Background = part });
        }
        if (at < end) _text.Inlines.Add(new Run(line.Text[at..end]));
        if (end < line.Text.Length) _text.Inlines.Add(new Run(" …"));
    }
}
