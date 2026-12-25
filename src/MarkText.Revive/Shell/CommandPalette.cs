using System.Windows.Controls;
using System.Windows.Threading;
using MarkText.Revive.Core.Search;

namespace MarkText.Revive.Shell;

/// <summary>A list with a search box for commands, files and choices.</summary>
internal sealed class CommandPalette : Grid
{
    private sealed record Item(string Text, string? Detail, string Gesture, Action Run, bool IsCurrent = false);

    private const int MostShown = 200;
    private readonly MainWindow _window;
    private readonly TextBox _input = new() { MinHeight = 36, Height = 36, FontSize = 14 };
    private readonly ListBox _list = new() { MaxHeight = 380, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _empty = Ui.Text("", 13, "editorColor60");
    private IReadOnlyList<Item> _items = [];
    private CancellationTokenSource? _loading;
    private Point? _mouse;

    public CommandPalette(MainWindow window)
    {
        _window = window;
        Visibility = Visibility.Collapsed;
        Background = Brushes.Transparent;
        _empty.Margin = new Thickness(8, 14, 8, 10);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        var card = Ui.Card(new StackPanel().Add(_input, _empty, _list), 10, new Thickness(8));
        card.Width = 580;
        card.VerticalAlignment = VerticalAlignment.Top;
        card.Margin = new Thickness(0, 60, 0, 0);
        card.MouseLeftButtonDown += (_, e) => e.Handled = true;
        Children.Add(card);
        MouseLeftButtonDown += (_, _) => Close();
        _input.TextChanged += (_, _) => Filter();
        PreviewKeyDown += OnKey;
        // The list also moves below a mouse that rests, which must not take the selection away from the keys.
        _list.MouseMove += (_, e) =>
        {
            var at = e.GetPosition(this);
            if (at == _mouse) return;
            bool isFirst = _mouse is null;
            _mouse = at;
            if (!isFirst && ItemsControl.ContainerFromElement(_list, (DependencyObject)e.OriginalSource) is ListBoxItem row) row.IsSelected = true;
        };
        _list.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (ItemsControl.ContainerFromElement(_list, (DependencyObject)e.OriginalSource) is ListBoxItem { Tag: Item item }) Run(item);
        }), true);
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    private void Open(string placeholder, IReadOnlyList<Item> items)
    {
        _loading?.Cancel();
        _items = items;
        _mouse = null;
        _input.Tag = placeholder;
        _input.Text = "";
        Visibility = Visibility.Visible;
        Filter();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => _input.Focus());
    }

    public void Close()
    {
        if (!IsOpen) return;
        _loading?.Cancel();
        Visibility = Visibility.Collapsed;
        _list.Items.Clear();
        _items = [];
        _window.FocusEditor();
    }

    public void OpenCommands()
    {
        var services = _window.Services;
        var items = new List<Item>();
        foreach (var command in _window.Commands.Values)
        {
            if (!command.IsEnabled || command.Id == "view.command-palette") continue;
            string group = command.Id.StartsWith("paragraph.alert-", StringComparison.Ordinal) ? services["menu.paragraph.githubAlerts"] + ": " : "";
            if (group.Length > 0 && !services.Preferences.Is("githubAlerts")) continue;
            items.Add(new Item(group + services[command.TextKey].Replace("&", "", StringComparison.Ordinal), null, services.Keybindings[command.Id].Display, command.Run, command.IsChecked?.Invoke() == true));
        }
        items.Sort(static (a, b) => string.Compare(a.Text, b.Text, StringComparison.CurrentCultureIgnoreCase));
        Open(services["commandPalette.placeholder"], items);
    }

    /// <summary>Lets the user pick one of a few values.</summary>
    public void Choose(IReadOnlyList<(string Text, string Value)> choices, string? current, Action<string> chosen)
    {
        // Run from the palette itself, the new list opens after the old one has closed.
        Dispatcher.BeginInvoke(() =>
        {
            Open(_window.Services["commandPalette.placeholders.selectOption"], [.. choices.Select(c => new Item(c.Text, null, "", () => chosen(c.Value), c.Value == current))]);
            int index = choices.ToList().FindIndex(c => c.Value == current);
            if (index < 0) return;
            _list.SelectedIndex = index;
            _list.ScrollIntoView(_list.SelectedItem);
        });
    }

    public void OpenRecent()
    {
        var services = _window.Services;
        Open(services["commandPalette.placeholders.searchRecentFilesAndFolders"],
            [.. services.Recent.Items.Select(p => new Item(Path.GetFileName(p) is { Length: > 0 } name ? name : p, Path.GetDirectoryName(p), "", () => _window.OpenPaths([p])))]);
    }

    public async void OpenFiles()
    {
        var services = _window.Services;
        Open(services["commandPalette.placeholders.searchFileToOpen"], []);
        var cancellation = _loading = new CancellationTokenSource();
        string[] folders = [.. _window.Folders];
        string[] excluded = services.Preferences.List("treePathExcludePatterns");
        try
        {
            var files = await Task.Run(() => folders.SelectMany(root => FolderSearch.Files(root, new FolderSearchOptions { Exclusions = excluded }, cancellation.Token).Take(50_000).Select(path => (root, path))).ToList(), cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            _items = [.. files.Select(f => new Item(Path.GetFileName(f.path), Path.GetRelativePath(f.root, Path.GetDirectoryName(f.path)!) is not "." and var folder ? folder : "", "", () => _window.OpenPaths([f.path])))];
            Filter();
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>How well a text fits, lower is better: as a whole, at the start of a word, anywhere, or letter by letter.</summary>
    internal static int Rank(string text, string wanted)
    {
        if (wanted.Length == 0) return 0;
        int at = text.IndexOf(wanted, StringComparison.CurrentCultureIgnoreCase);
        if (at == 0) return text.Length == wanted.Length ? 0 : 1;
        if (at > 0) return char.IsLetterOrDigit(text[at - 1]) && char.IsLetterOrDigit(text[at]) && text[at] < 0x2E80 ? 3 : 2;
        int next = 0, gaps = 0, last = -1;
        for (int i = 0; i < text.Length && next < wanted.Length; i++)
        {
            if (wanted[next] == ' ') next++;
            if (next < wanted.Length && char.ToUpperInvariant(text[i]) == char.ToUpperInvariant(wanted[next]))
            {
                if (last >= 0 && i != last + 1) gaps++;
                last = i;
                next++;
            }
        }
        return next < wanted.Length ? int.MaxValue : 10 + gaps;
    }

    private void Filter()
    {
        if (!IsOpen) return;
        string wanted = _input.Text.Trim();
        _list.Items.Clear();
        var found = _items.Select((item, index) => (item, index, rank: Math.Min(Rank(item.Text, wanted), item.Detail is null ? int.MaxValue : Rank(item.Detail, wanted) is < 4 and var r ? r + 5 : int.MaxValue)))
            .Where(static f => f.rank != int.MaxValue).OrderBy(static f => f.rank).ThenBy(static f => f.index).Take(MostShown);
        foreach (var (item, _, _) in found)
        {
            var row = new DockPanel { Height = 30, Margin = new Thickness(8, 0, 8, 0) };
            var gesture = Ui.Text(item.Gesture, 12, "editorColor50").Docked(Dock.Right);
            var check = new Icon("check", 14) { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = item.IsCurrent ? Visibility.Visible : Visibility.Hidden };
            var text = Ui.Text(item.Text, 13, "floatFontColor");
            row.Add(gesture, check.Docked(Dock.Left));
            if (!string.IsNullOrEmpty(item.Detail))
            {
                var detail = Ui.Text(item.Detail, 11, "editorColor50").Docked(Dock.Right);
                detail.Margin = new Thickness(12, 0, 0, 0);
                detail.MaxWidth = 300;
                row.Children.Add(detail);
            }
            row.Children.Add(text);
            var container = new ListBoxItem { Content = row, Tag = item, Style = (Style)FindResource("Choice") };
            System.Windows.Automation.AutomationProperties.SetName(container, item.Text);
            _list.Items.Add(container);
        }
        _empty.Text = _window.Services["commandPalette.noResults"];
        _empty.Visibility = _list.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        int count = _list.Items.Count;
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Enter when _list.SelectedItem is ListBoxItem { Tag: Item item }: Run(item); break;
            case Key.Down or Key.Up when count > 0: Select((_list.SelectedIndex + (e.Key == Key.Down ? 1 : -1) + count) % count); break;
            case Key.PageDown or Key.PageUp when count > 0: Select(Math.Clamp(_list.SelectedIndex + (e.Key == Key.PageDown ? 10 : -10), 0, count - 1)); break;
            default: return;
        }
        e.Handled = true;

        void Select(int index)
        {
            _list.SelectedIndex = index;
            _list.ScrollIntoView(_list.SelectedItem);
        }
    }

    private void Run(Item item)
    {
        Close();
        item.Run();
    }
}
