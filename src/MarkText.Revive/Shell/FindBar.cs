using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using MarkText.Revive.Core.Search;
using TextSearch = MarkText.Revive.Core.Search.TextSearch;

namespace MarkText.Revive.Shell;

/// <summary>Search and replace in the document, at the top right of the text.</summary>
internal sealed class FindBar : Grid
{
    private const int LargeText = 200_000;
    private readonly MainWindow _window;
    private readonly TextBox _input = new(), _replacement = new();
    private readonly ToggleButton _case, _word, _regex, _expand;
    private readonly TextBlock _count = Ui.Text("", 12, "editorColor60"), _error = Ui.Text("", 12, "deleteColor", wraps: true);
    private readonly DockPanel _replaceRow = new() { Margin = new Thickness(28, 6, 0, 0) };
    private readonly Button _previous, _next, _close, _replaceOne, _replaceAll;
    private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private CancellationTokenSource? _running;
    private DocumentTab? _tab;
    private int _current = -1;
    private int _origin;

    public FindBar(MainWindow window)
    {
        _window = window;
        Width = 432;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(0, 4, 12, 0);
        Visibility = Visibility.Collapsed;
        _case = Toggle("case");
        _word = Toggle("word");
        _regex = Toggle("regex");
        _expand = Ui.IconToggle("chevron-right", "", ShowReplace, 14);
        _expand.Width = 22;
        _expand.Margin = new Thickness(0, 0, 6, 0);
        _previous = Ui.IconButton("arrow-up", "", () => Step(-1), 16);
        _next = Ui.IconButton("arrow-down", "", () => Step(1), 16);
        _close = Ui.IconButton("close", "", Close, 14);
        _replaceOne = Ui.IconButton("replace", "", ReplaceOne, 16);
        _replaceAll = Ui.IconButton("replace-all", "", ReplaceAll, 16);
        _count.Margin = new Thickness(8, 0, 4, 0);
        _count.MinWidth = 54;
        _count.TextAlignment = TextAlignment.Right;
        _input.Padding = new Thickness(6, 0, 78, 0);
        var options = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 3, 0) }.Add(_case, _word, _regex);
        var row = new DockPanel().Add(_expand.Docked(Dock.Left), _close.Docked(Dock.Right), _next.Docked(Dock.Right), _previous.Docked(Dock.Right), _count.Docked(Dock.Right), new Grid().Add(_input, options));
        _replaceRow.Add(_replaceAll.Docked(Dock.Right), _replaceOne.Docked(Dock.Right), _replacement);
        _error.Margin = new Thickness(28, 6, 0, 2);
        _error.Visibility = _replaceRow.Visibility = Visibility.Collapsed;
        Children.Add(Ui.Card(new StackPanel().Add(row, _replaceRow, _error), 8, new Thickness(8)));

        _delay.Tick += (_, _) => Search(true);
        _input.TextChanged += (_, _) => { _delay.Stop(); _delay.Start(); };
        PreviewKeyDown += (_, e) =>
        {
            bool isReplacement = _replacement.IsKeyboardFocusWithin;
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Enter && _input.IsKeyboardFocusWithin) Step(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
            else if (e.Key == Key.Enter && isReplacement && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ReplaceAll();
            else if (e.Key == Key.Enter && isReplacement) ReplaceOne();
            else return;
            e.Handled = true;
        };
        UpdateTexts();

        ToggleButton Toggle(string icon)
        {
            var button = Ui.IconToggle(icon, "", () => Search(true), 16);
            button.Width = button.Height = 24;
            return button;
        }
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    public void UpdateTexts()
    {
        var texts = _window.Services;
        _input.Tag = texts["search.searchPlaceholder"];
        _replacement.Tag = texts["search.replacementPlaceholder"];
        foreach (var (element, key) in ((FrameworkElement, string)[])[(_case, "search.caseSensitive"), (_word, "search.wholeWord"), (_regex, "search.useRegex"), (_expand, "menu.edit.replace"), (_previous, "menu.edit.findPrevious"),
            (_next, "menu.edit.findNext"), (_close, "dialog.close"), (_replaceOne, "search.replaceSingle"), (_replaceAll, "search.replaceAll")])
        {
            element.ToolTip = texts[key];
            System.Windows.Automation.AutomationProperties.SetName(element, texts[key]);
        }
    }

    private void ShowReplace()
    {
        bool isShown = _expand.IsChecked == true;
        ((Icon)_expand.Content).Name_ = isShown ? "chevron-down" : "chevron-right";
        _replaceRow.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
        bool canEdit = _window.ActiveTab?.IsReadOnly != true;
        _replaceOne.IsEnabled = _replaceAll.IsEnabled = _replacement.IsEnabled = canEdit;
    }

    public void Open(bool replace)
    {
        if (_window.ActiveTab is not { Session: { } session } tab) return;
        Visibility = Visibility.Visible;
        if (replace) _expand.IsChecked = true;
        ShowReplace();
        string selected = session.Selection.Length < 300 ? session.SelectedText : "";
        _origin = session.Selection.Start;
        if (selected.Length > 0 && !selected.Contains('\n')) _input.Text = selected;
        _tab = tab;
        _input.Focus();
        _input.SelectAll();
        Search(false);
    }

    public void Close()
    {
        if (!IsOpen) return;
        Visibility = Visibility.Collapsed;
        _running?.Cancel();
        _delay.Stop();
        _tab?.View?.SetMatches([], -1);
        _tab = null;
        _window.FocusEditor();
    }

    public void OnDocumentChanged()
    {
        if (!IsOpen) return;
        if (_tab != _window.ActiveTab) _tab?.View?.SetMatches([], -1);
        _tab = _window.ActiveTab;
        if (_tab?.Session is null) return;
        ShowReplace();
        _origin = _tab.Session.Selection.Start;
        Search(false);
    }

    /// <summary>The matches moved with the edit already. A new search a moment later finds new ones.</summary>
    public void OnEdited(DocumentTab tab)
    {
        if (!IsOpen || tab != _tab || _isReplacing) return;
        _delay.Stop();
        _origin = tab.Session!.Selection.Start;
        _refreshOnly = true;
        _delay.Start();
    }

    private bool _isReplacing, _refreshOnly;

    private async void Search(bool reveal)
    {
        _delay.Stop();
        if (_refreshOnly) (reveal, _refreshOnly) = (false, false);
        _running?.Cancel();
        if (!IsOpen || _tab?.Session is not { } session) return;
        var query = new SearchQuery(_input.Text, _case.IsChecked == true, _word.IsChecked == true, _regex.IsChecked == true);
        _error.Visibility = Visibility.Collapsed;
        List<SearchMatch> matches = [];
        if (query.Pattern.Length > 0)
        {
            var search = new TextSearch(query);
            if (search.Error is not null)
            {
                _error.Text = _window.Services.Texts.Format("search.invalidRegex", ("pattern", query.Pattern));
                _error.Visibility = Visibility.Visible;
            }
            else
            {
                var cancellation = _running = new CancellationTokenSource();
                var text = session.Text;
                try { matches = text.Length < LargeText ? search.FindAll(text.ToString(), cancellation.Token) : await Task.Run(() => search.FindAll(text.ToString(), cancellation.Token), cancellation.Token); }
                catch (OperationCanceledException) { return; }
                catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { _count.Text = "…"; return; }
                if (cancellation.IsCancellationRequested || !IsOpen || _tab?.Session != session) return;
                // Edited while the search ran: the edit asked for the next search already.
                if (session.Text != text) return;
            }
        }
        _current = matches.Count == 0 ? -1 : Math.Max(0, TextSearch.IndexFrom(matches, _origin)) % matches.Count;
        _tab.View!.SetMatches(matches, _current);
        if (reveal && _current >= 0) Reveal();
        ShowCount();
    }

    private void ShowCount()
    {
        int count = _tab?.View?.Matches.Count ?? 0;
        _count.Text = _input.Text.Length == 0 ? "" : $"{_current + 1} / {count}";
        _previous.IsEnabled = _next.IsEnabled = count > 0;
    }

    private void Reveal()
    {
        var view = _tab!.View!;
        var match = view.Matches[_current];
        view.SetMatches([.. view.Matches], _current);
        view.Session.Select(match.Start, match.End);
        view.RevealCaret(center: true);
        _origin = match.Start;
        ShowCount();
    }

    public void Step(int direction)
    {
        if (!IsOpen)
        {
            Open(false);
            return;
        }
        if (_delay.IsEnabled)
        {
            Search(true);
            return;
        }
        if (_tab?.View is not { Matches: { Count: > 0 } matches } view) return;
        if (_current < 0)
        {
            int next = TextSearch.IndexFrom(matches, view.Session.Selection.Start);
            _current = direction > 0 ? next : next - 1;
        }
        else _current += direction;
        _current = (_current % matches.Count + matches.Count) % matches.Count;
        Reveal();
    }

    private void ReplaceOne()
    {
        if (_tab is not { IsReadOnly: false, View: { } view } || view.Matches.Count == 0) return;
        if (_current < 0)
        {
            Step(1);
            return;
        }
        var match = view.Matches[_current];
        string text = view.Session.Text.ToString(), replacement = CurrentSearch().Replacement(text, match, _replacement.Text);
        _isReplacing = true;
        view.Execute(s => s.ReplaceRange(match.Start, match.End, replacement));
        _isReplacing = false;
        _origin = match.Start + replacement.Length;
        Search(true);
    }

    private TextSearch CurrentSearch() => new(new SearchQuery(_input.Text, _case.IsChecked == true, _word.IsChecked == true, _regex.IsChecked == true));

    private async void ReplaceAll()
    {
        if (_tab is not { IsReadOnly: false, View: { } view } || _input.Text.Length == 0) return;
        var search = CurrentSearch();
        if (search.Error is not null) return;
        var (rope, replacement) = (view.Session.Text, _replacement.Text);
        var edits = await Task.Run(() =>
        {
            string text = rope.ToString();
            return search.ReplaceAll(text, search.FindAll(text), replacement);
        });
        if (view.Session.Text != rope || edits.Count == 0) return;
        _isReplacing = true;
        view.Execute(s => s.ReplaceRanges(edits));
        _isReplacing = false;
        _origin = view.Session.Selection.Start;
        Search(false);
    }
}
