using MarkText.Revive.Editor;
using System.Windows.Controls;

namespace MarkText.Revive.Shell;

/// <param name="Glyph">An emoji to show in place of an icon.</param>
/// <param name="Group">Title above the item, when a new group starts with it.</param>
internal sealed record Suggestion(string? Icon, string? Glyph, string Text, string Detail, Action Run)
{
    public string? Group { get; init; }
}

/// <summary>A list next to the caret that is worked with the keys of the editor, which keeps the focus.</summary>
internal sealed class SuggestionList : ContentControl
{
    private readonly StackPanel _panel = new();
    private readonly ScrollViewer _scroller;
    private readonly List<(Suggestion Item, Border Row)> _rows = [];
    private int _selected;

    public SuggestionList()
    {
        Focusable = false;
        Visibility = Visibility.Collapsed;
        _scroller = new ScrollViewer { Content = _panel, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        var card = Ui.Card(_scroller);
        card.Width = 270;
        Content = card;
    }

    /// <summary>The user chose with the arrow keys and does not just go on typing.</summary>
    public bool WasMoved { get; private set; }

    public void Show(List<Suggestion> items)
    {
        // The same list again, for example after scrolling, keeps its selection.
        bool isSame = IsVisible && items.Count == _rows.Count && items.Zip(_rows).All(static p => p.First.Text == p.Second.Item.Text);
        if (isSame)
        {
            for (int i = 0; i < items.Count; i++) _rows[i] = (items[i], _rows[i].Row);
            return;
        }
        _panel.Children.Clear();
        _rows.Clear();
        WasMoved = false;
        foreach (var item in items)
        {
            if (item.Group is not null)
            {
                var title = Ui.Text(item.Group, 11, "editorColor60");
                title.Margin = new Thickness(8, _rows.Count == 0 ? 4 : 10, 8, 4);
                _panel.Children.Add(title);
            }
            var content = new DockPanel();
            if (item.Icon is not null) content.Children.Add(item.Icon is ['h', >= '1' and <= '6'] ? Letters(item.Icon.ToUpperInvariant()) : new Icon(item.Icon, 18) { Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            if (item.Glyph is not null) content.Children.Add(Emoji(item.Glyph));
            var detail = Ui.Text(item.Detail, 11, "editorColor50").Docked(Dock.Right);
            detail.Margin = new Thickness(8, 0, 0, 0);
            content.Add(detail, Ui.Text(item.Text, 13, "floatFontColor"));
            var row = new Border { Child = content, Height = 30, Padding = new Thickness(8, 0, 14, 0), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent };
            int index = _rows.Count;
            row.MouseMove += (_, _) => Select(index);
            row.PreviewMouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                Visibility = Visibility.Collapsed;
                _rows[index].Item.Run();
            };
            _panel.Children.Add(row);
            _rows.Add((item, row));
        }
        _selected = -1;
        Select(0);
        _scroller.ScrollToTop();

        FrameworkElement Emoji(string text)
        {
            if (ColorEmoji.Get(text, 17, VisualTreeHelper.GetDpi(this).PixelsPerDip, Colors.Black) is not { } glyph)
                return new TextBlock { Text = text, FontSize = 17, FontFamily = new FontFamily("Segoe UI Emoji"), Width = 28, VerticalAlignment = VerticalAlignment.Center };
            return new Image { Source = glyph.Picture, Width = glyph.Width, Height = glyph.Height, Margin = new Thickness(0, 0, Math.Max(0, 28 - glyph.Width), 0), VerticalAlignment = VerticalAlignment.Center };
        }

        static TextBlock Letters(string text)
        {
            var letters = Ui.Text(text, 13, "iconColor", isBold: true);
            letters.Width = 28;
            return letters;
        }
    }

    private void Select(int index)
    {
        if (index == _selected || index >= _rows.Count) return;
        if (_selected >= 0) _rows[_selected].Row.Background = Brushes.Transparent;
        _selected = index;
        _rows[index].Row.Style(Border.BackgroundProperty, "floatHoverColor");
    }

    public void Move(int step)
    {
        if (_rows.Count == 0) return;
        WasMoved = true;
        Select(Math.Abs(step) == 1 ? (_selected + step + _rows.Count) % _rows.Count : Math.Clamp(_selected + step, 0, _rows.Count - 1));
        _rows[_selected].Row.BringIntoView();
    }

    public void Accept()
    {
        if (_selected >= 0 && _selected < _rows.Count) _rows[_selected].Item.Run();
    }
}
