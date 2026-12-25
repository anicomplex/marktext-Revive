using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using MarkText.Revive.Core.Highlighting;
using MarkText.Revive.Editor;

namespace MarkText.Revive.Shell;

/// <summary>
/// The tools that appear next to the text: format bar, insert menu, selectors for emoji and languages, and the buttons of
/// links, pictures, tables, previews and paragraphs. They never take the focus, so typing always goes on in the text.
/// </summary>
internal sealed partial class EditorTools
{
    private readonly AppServices _services;
    private readonly EditorPane _pane;
    private readonly EditorView _view;
    private readonly EditorSession _session;
    private MainWindow _window = null!;
    private DocumentTab _tab = null!;
    private bool _isQueued, _wasEdited;

    public EditorTools(AppServices services, EditorPane pane)
    {
        _services = services;
        _pane = pane;
        _view = pane.View;
        _session = _view.Session;
        _suggestions = new SuggestionList();
        Place(_suggestions, new Point(), false);
    }

    public void Connect(MainWindow window, DocumentTab tab)
    {
        (_window, _tab) = (window, tab);
        _view.Edited += () =>
        {
            _wasEdited = true;
            Queue();
        };
        _session.SelectionChanged += (_, _) => Queue();
        _view.ScrollChanged += Queue;
        _view.KeyIntercepted += OnKey;
        _view.ImageClicked += ShowImageBar;
        _view.LostKeyboardFocus += (_, _) => Queue();
        _view.AddHandler(UIElement.MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => Queue()), true);
        _pane.PreviewMouseMove += (_, e) => OnMouseMove(e);
        _pane.MouseLeave += (_, _) => HideHovered();
        _pane.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (IsOverTool(e.OriginalSource)) return;
            HideImageBar();
            _linkBar = Remove(_linkBar);
        };
    }

    private bool CanEdit => !_session.IsReadOnly && !_session.SourceMode;

    // ---- Floating elements -------------------------------------------------------------------------------------

    /// <summary>Puts an element over the text and keeps it inside of the window.</summary>
    private void Place(FrameworkElement element, Point at, bool isVisible = true, double? above = null)
    {
        if (element.Parent is null) _pane.Overlay.Children.Add(element);
        element.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
        if (!isVisible) return;
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = element.DesiredSize;
        double x = Math.Clamp(at.X, 0, Math.Max(0, _view.ActualWidth - size.Width)), y = at.Y;
        // Below the text if there is room, otherwise above it.
        if (above is { } top && y + size.Height > _view.ActualHeight && top - size.Height > 0) y = top - size.Height;
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, Math.Max(0, y));
    }

    private T? Remove<T>(T? element) where T : UIElement
    {
        if (element is not null) _pane.Overlay.Children.Remove(element);
        return null;
    }

    private bool IsOverTool(object source) => source is DependencyObject element && element.IsInside(_pane.Overlay) && element != _pane.Overlay;

    private static Border Bar(params ReadOnlySpan<UIElement?> children)
    {
        var bar = Ui.Card(new StackPanel { Orientation = Orientation.Horizontal }.Add(children), 8, new Thickness(3));
        bar.Margin = new Thickness(4);
        return bar;
    }

    private Button Tool(string icon, string key, Action run, bool isActive = false, string gesture = "")
    {
        string label = _services[key];
        var button = Ui.IconButton(icon, gesture.Length > 0 ? $"{label} ({gesture})" : label, run, 16);
        button.Focusable = false;
        button.Width = button.Height = 28;
        if (isActive) button.SetResourceReference(Control.ForegroundProperty, "themeColor");
        return button;
    }

    private static Border Divider()
    {
        var line = new Border { Width = 1, Margin = new Thickness(3, 5, 3, 5) };
        line.SetResourceReference(Border.BackgroundProperty, "line");
        return line;
    }

    private void Queue()
    {
        if (_isQueued) return;
        _isQueued = true;
        _view.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            _isQueued = false;
            Refresh();
        });
    }

    private void Refresh()
    {
        bool edited = _wasEdited;
        _wasEdited = false;
        if (!_view.IsVisible) return;
        _view.EnsureValid();
        UpdateSuggestions(edited);
        UpdateFormatBar();
        UpdateTableBar();
        UpdateFormula();
        if (_imageBar is not null) UpdateImageBar();
        // A picture or diagram that has just been loaded moves the text as well.
        if (edited || _hoverOffset != _view.VerticalOffset || _hoverExtent != _view.ExtentHeight) HideHovered();
        (_hoverOffset, _hoverExtent) = (_view.VerticalOffset, _view.ExtentHeight);
    }

    /// <summary>Closes what is open. Returns whether there was something to close.</summary>
    public bool CloseAll()
    {
        bool any = _suggestions.IsVisible || _imageBar is not null || _linkBar is not null || _formatBar is not null;
        if (_suggestions.IsVisible) _dismissed = _suggestionStart;
        _suggestions.Visibility = Visibility.Collapsed;
        if (_formatBar is not null) _isFormatBarDismissed = true;
        _formatBar = Remove(_formatBar);
        _linkBar = Remove(_linkBar);
        HideImageBar();
        return any;
    }

    // ---- Suggestions while typing ------------------------------------------------------------------------------

    private readonly SuggestionList _suggestions;
    private int _dismissed = -1, _suggestionStart = -1;

    [GeneratedRegex(@"(?:^|[\s\u2E80-\uFFFF(（【「])(:([a-z0-9_+-]{1,30}))$", RegexOptions.IgnoreCase)]
    private static partial Regex EmojiStart();

    private void UpdateSuggestions(bool edited)
    {
        if (!edited && !_suggestions.IsVisible && !IsInEmptyFence()) return;
        if (edited) _dismissed = -1;
        if (!CanEdit || !_view.IsKeyboardFocused || !_session.Selection.IsEmpty || _view.IsComposing || Find() is not { } found || found.Items.Count == 0 || found.Start == _dismissed)
        {
            _suggestions.Visibility = Visibility.Collapsed;
            return;
        }
        _suggestionStart = found.Start;
        _suggestions.Show(found.Items);
        if (_view.CaretBounds(found.Start) is not { } at) return;
        Place(_suggestions, new Point(at.X - 12, at.Bottom + 2), true, at.Top - 2);
    }

    private bool IsInEmptyFence() => _session.Locate(_session.Caret).Unit is { Kind: UnitKind.Fence } fence && fence.Start == fence.End;

    private (int Start, List<Suggestion> Items)? Find()
    {
        var unit = _session.Locate(_session.Caret);
        int caret = _session.Caret;
        if (unit.Unit.Kind == UnitKind.Fence)
        {
            string typed = _session.Text.ToString(unit.Start, caret - unit.Start);
            if (typed.Contains(' ')) return null;
            if (Languages.All.Any(l => l.Id == typed) && !_suggestions.IsVisible) return null;
            return (unit.Start, [.. Languages.Search(typed).Take(60).Select(l => new Suggestion(null, null, l.Title, l.Id, () => _view.Execute(s =>
            {
                s.ReplaceRange(unit.Start, _session.Locate(unit.Start).End, l.Id);
                s.Enter();
            })))]);
        }
        if (unit.Unit.Kind is not (UnitKind.Text or UnitKind.TableRow) || caret - unit.Start > 5000) return null;
        string before = _session.Text.ToString(unit.Start, caret - unit.Start);
        if (unit.Unit is { Kind: UnitKind.Text, Leaf.Kind: BlockKind.Paragraph } && before.Length is > 0 and < 40 && before[0] is '/' or '、' && caret == unit.End && !before.Contains(' ')) return (unit.Start, InsertItems(before[1..], unit));
        if (EmojiStart().Match(before) is not { Success: true } match) return null;
        string word = match.Groups[2].Value;
        int start = caret - match.Groups[1].Length;
        var found = InlineText.Emoji.Select(e => (Emoji: e, Rank: Rank(e, word))).Where(static e => e.Rank < 9).OrderBy(static e => e.Rank).Take(60);
        return (start, [.. found.Select(e => new Suggestion(null, e.Emoji.Emoji, e.Emoji.Aliases[0], "", () => _view.Execute(s => s.ReplaceRange(start, _session.Caret, $":{e.Emoji.Aliases[0]}:"))))]);

        static int Rank(EmojiInfo emoji, string word)
        {
            if (Array.Exists(emoji.Aliases, n => n.Equals(word, StringComparison.OrdinalIgnoreCase))) return 0;
            if (Array.Exists(emoji.Aliases, n => n.StartsWith(word, StringComparison.OrdinalIgnoreCase))) return 1;
            if (Array.Exists(emoji.Tags, t => t.StartsWith(word, StringComparison.OrdinalIgnoreCase))) return 2;
            return Array.Exists(emoji.Aliases, n => n.Contains(word, StringComparison.OrdinalIgnoreCase)) ? 3 : 9;
        }
    }

    private static readonly (string Group, (string Text, string? Command, string Icon, string Search)[] Items)[] s_insert =
    [
        ("basic blocks", [("Paragraph", "paragraph.paragraph", "paragraph", "p text"), ("Horizontal Line", "paragraph.horizontal-line", "rule", "hr thematic break ---"), ("Front Matter", "paragraph.front-matter", "front-matter", "yaml"), ("revive.contents", "paragraph.table-of-contents", "toc", "toc contents outline [toc]")]),
        ("headings", [("Heading 1", "paragraph.heading-1", "h1", "h1 #"), ("Heading 2", "paragraph.heading-2", "h2", "h2 ##"), ("Heading 3", "paragraph.heading-3", "h3", "h3 ###"), ("Heading 4", "paragraph.heading-4", "h4", "h4"), ("Heading 5", "paragraph.heading-5", "h5", "h5"), ("Heading 6", "paragraph.heading-6", "h6", "h6")]),
        ("advanced blocks", [("Table Block", "paragraph.table", "table", "grid |"), ("Display Math", "paragraph.math-formula", "math", "latex tex formula $$"), ("HTML Block", "paragraph.html-block", "html", "div <"), ("Code Block", "paragraph.code-fence", "code", "fence pre ```"), ("Quote Block", "paragraph.quote-block", "quote", "blockquote >")]),
        ("list blocks", [("Order List", "paragraph.order-list", "order-list", "ordered numbered ol 1."), ("Bullet List", "paragraph.bullet-list", "bullet-list", "unordered ul -"), ("To-do List", "paragraph.task-list", "task-list", "todo check [ ]")]),
        ("diagrams", [("Vega Chart", "diagram:vega-lite", "diagram", "vega-lite bar line pie"), ("Mermaid", "diagram:mermaid", "diagram", "flow chart"), ("Plantuml", "diagram:plantuml", "diagram", "uml"), ("Flowchart", "diagram:flowchart", "diagram", "flow chart"), ("Sequence", "diagram:sequence", "diagram", "sequence")]),
    ];

    private List<Suggestion> InsertItems(string typed, UnitRef unit)
    {
        var result = new List<(Suggestion Item, int Rank)>();
        foreach (var (group, items) in s_insert)
        {
            bool isFirst = true;
            foreach (var (text, command, icon, search) in items) Add(text, command!, icon, search, group, ref isFirst);
        }
        if (_services.Preferences.Is("githubAlerts") && unit.Unit.Containers.Length == 0)
        {
            bool isFirst = true;
            foreach (string type in GitHubAlert.Types) Add("GitHub Alert: " + type, "paragraph.alert-" + type, "alert", type, "GitHub Alerts", ref isFirst);
        }
        return typed.Length == 0 ? [.. result.Select(static r => r.Item)] : [.. result.OrderBy(static r => r.Rank).Select(static r => r.Item with { Group = null })];

        void Add(string text, string command, string icon, string search, string group, ref bool isFirst)
        {
            string label = _services[text];
            int rank = typed.Length == 0 ? 0 : Math.Min(Math.Min(CommandPalette.Rank(label, typed), CommandPalette.Rank(text, typed)), search.Split(' ').Any(w => w.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) ? 1 : int.MaxValue);
            if (rank == int.MaxValue) return;
            result.Add((new Suggestion(icon, null, label, command.StartsWith("diagram", StringComparison.Ordinal) ? "" : _services.Keybindings[command].Display, () => Insert(command)) { Group = isFirst ? _services[group] : null }, rank));
            isFirst = false;
        }

        void Insert(string command)
        {
            _view.Execute(s => s.ReplaceRange(unit.Start, _session.Caret, ""));
            if (command.StartsWith("diagram:", StringComparison.Ordinal)) _view.Execute(s => s.InsertDiagram(command[8..]));
            else if (command != "paragraph.paragraph") _window.Run(command);
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && _imageBar is not null || Keyboard.Modifiers != ModifierKeys.None) return;
        if (!_suggestions.IsVisible) return;
        switch (e.Key)
        {
            case Key.Down: _suggestions.Move(1); break;
            case Key.Up: _suggestions.Move(-1); break;
            case Key.PageDown: _suggestions.Move(8); break;
            case Key.PageUp: _suggestions.Move(-8); break;
            case Key.Enter or Key.Tab:
                // An unknown language is as good as a known one: Enter keeps what was typed.
                if (_session.Locate(_session.Caret).Unit is { Kind: UnitKind.Fence } fence && _session.Text.ToString(_suggestionStart, _session.Caret - _suggestionStart) is var typed && (typed.Length == 0 || Languages.IsKnown(typed)) && e.Key == Key.Enter && !_suggestions.WasMoved) return;
                _suggestions.Visibility = Visibility.Collapsed;
                _suggestions.Accept();
                break;
            default: return;
        }
        e.Handled = true;
    }

    // ---- Format bar --------------------------------------------------------------------------------------------

    private Border? _formatBar;
    private (InlineFormat Formats, Selection Selection)? _formatState;
    private bool _isFormatBarDismissed;

    private void UpdateFormatBar()
    {
        var selection = _session.Selection;
        bool isWanted = CanEdit && !selection.IsEmpty && _view.IsKeyboardFocused && Mouse.LeftButton == MouseButtonState.Released && _imageBar is null;
        if (selection.IsEmpty) _isFormatBarDismissed = false;
        if (isWanted)
        {
            var (first, last) = (_session.Locate(selection.Start), _session.Locate(selection.End));
            isWanted = first.Unit.Leaf == last.Unit.Leaf && first.Unit.Kind is UnitKind.Text or UnitKind.TableRow && last.Unit.Kind == first.Unit.Kind;
        }
        if (!isWanted || _isFormatBarDismissed)
        {
            _formatBar = Remove(_formatBar);
            _formatState = null;
            return;
        }
        var formats = _session.ActiveFormats;
        if (_formatBar is null || _formatState?.Formats != formats)
        {
            Remove(_formatBar);
            _formatBar = CreateFormatBar(formats);
        }
        _formatState = (formats, selection);
        if (_view.CaretBounds(selection.Start) is not { } start || start.Bottom < 0 || start.Top > _view.ActualHeight)
        {
            _formatBar.Visibility = Visibility.Collapsed;
            return;
        }
        var end = _view.CaretBounds(selection.End) ?? start;
        _formatBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double height = _formatBar.DesiredSize.Height, middle = Math.Abs(start.Top - end.Top) < 2 ? (start.X + end.X) / 2 : start.X + 80;
        Place(_formatBar, new Point(middle - _formatBar.DesiredSize.Width / 2, start.Top - height - 4 >= 0 ? start.Top - height - 4 : end.Bottom + 6));
    }

    private Border CreateFormatBar(InlineFormat formats)
    {
        var bar = Bar(Format("bold", "Emphasize", "format.strong", InlineFormat.Strong), Format("italic", "Italic", "format.emphasis", InlineFormat.Emphasis), Format("underline", "Underline", "format.underline", InlineFormat.Underline),
            Format("strike", "Strikethrough", "format.strike", InlineFormat.Strike), Format("highlight", "Highlight", "format.highlight", InlineFormat.Highlight), Tool("text-color", "Text color", ShowColors), Divider(),
            Format("code", "Inline Code", "format.inline-code", InlineFormat.Code), Format("math", "Inline Math", "format.inline-math", InlineFormat.Math), Format("link", "Link", "format.hyperlink", InlineFormat.Link), Command("image", "Image", "format.image"), Divider(),
            Command("clear", "Eliminate", "format.clear-format"));
        return bar;

        Button Format(string icon, string key, string command, InlineFormat format) => Tool(icon, key, () => Run(command), formats.HasFlag(format), _services.Keybindings[command].Display);
        Button Command(string icon, string key, string command) => Tool(icon, key, () => Run(command), false, _services.Keybindings[command].Display);
    }

    private void Run(string command)
    {
        _window.Run(command);
        Queue();
    }

    private static readonly (string Key, string? Text, string? Background)[] s_colors =
    [
        ("Default", null, null), ("Gray", "#8f959e", "#f2f3f5"), ("Red", "#e64340", "#fde2e2"), ("Orange", "#ed7b2f", "#feead2"), ("Yellow", "#d9a800", "#fff3c4"), ("Green", "#2ea121", "#def5d9"), ("Blue", "#3370ff", "#e1eaff"), ("Purple", "#7b61ff", "#ede7ff"),
    ];

    private void ShowColors()
    {
        var popup = new Popup { PlacementTarget = _formatBar, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, Focusable = false };
        var panel = new StackPanel { Margin = new Thickness(4) };
        foreach (bool isBackground in (bool[])[false, true])
        {
            var title = Ui.Text(_services[isBackground ? "Background color" : "Text color"], 12, "editorColor60");
            title.Margin = new Thickness(4, isBackground ? 8 : 2, 0, 4);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (key, text, background) in s_colors)
            {
                string? value = isBackground ? background : text;
                var swatch = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Child = value is null ? new Icon("close", 12) : null };
                if (value is not null) swatch.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
                swatch.SetResourceReference(Border.BorderBrushProperty, "floatBorderColor");
                var button = Tool("close", isBackground && value is null ? "No background" : key, () =>
                {
                    popup.IsOpen = false;
                    _view.Execute(s => s.SetColor(isBackground, value));
                    Queue();
                });
                button.Content = swatch;
                row.Children.Add(button);
            }
            panel.Add(title, row);
        }
        popup.Child = Ui.Card(panel);
        popup.IsOpen = true;
    }

    // ---- Formula while it is typed -----------------------------------------------------------------------------

    private Border? _formula;
    private string? _formulaSource;

    private void UpdateFormula()
    {
        if (_session.SourceMode || !_view.IsKeyboardFocused || !_session.Selection.IsEmpty || _session.TokenAt(_session.Caret, InlineFormat.Math) is not { } token || token.Node.Literal is not { } source || source.Trim().Length == 0 || _view.CaretBounds(token.Start) is not { } at)
        {
            _formula = Remove(_formula);
            _formulaSource = null;
            return;
        }
        if (_formulaSource != source || _formula is null)
        {
            Remove(_formula);
            var palette = _view.Palette;
            var visual = new FormulaVisual(palette, source, token.Node.Kind == InlineKind.DisplayMath, palette.FontSize * 1.1, palette.Brush("editorColor"), 700, _services["Invalid Mathematical Formula"], _view.NumberOf(source, _session.Markdown.Blocks[_session.Markdown.IndexOf(token.Start)]));
            _formula = Ui.Card(visual.ErrorText is { } error ? Ui.Text(error, 13, "deleteColor") : new VisualHost(visual), 8, new Thickness(12, 8, 12, 8));
            _formula.IsHitTestVisible = false;
            _formulaSource = source;
        }
        Place(_formula, new Point(at.X - 14, at.Bottom + 2), true, at.Top - 2);
    }

    private sealed class VisualHost(InlineVisual visual) : FrameworkElement
    {
        protected override Size MeasureOverride(Size availableSize) => new(visual.Width, visual.Height);
        protected override void OnRender(DrawingContext drawingContext) => visual.Draw(drawingContext, new Point());
    }

    // ---- Tables ------------------------------------------------------------------------------------------------

    private Border? _tableBar;
    private (int Row, int Column, int Rows, int Columns)? _tableState;

    private void UpdateTableBar()
    {
        if (!CanEdit || !_view.IsKeyboardFocused && _tableBar?.IsMouseOver != true || _session.TablePosition is not { } at || _view.LeafOf(_session.Caret) is not { } leaf)
        {
            _tableBar = Remove(_tableBar);
            _tableState = null;
            return;
        }
        if (_tableBar is null || _tableState != at)
        {
            Remove(_tableBar);
            var alignment = _session.Locate(_session.Caret).Unit.Leaf.Alignments![at.Column];
            _tableBar = Bar(Tool("table", "revive.resizeTable", () => TableTools.ShowResize(_window, _view)), Divider(),
                Table("align-left", "Align Left", s => s.AlignTableColumn(ColumnAlignment.Left), alignment == ColumnAlignment.Left), Table("align-center", "Align Center", s => s.AlignTableColumn(ColumnAlignment.Center), alignment == ColumnAlignment.Center),
                Table("align-right", "Align Right", s => s.AlignTableColumn(ColumnAlignment.Right), alignment == ColumnAlignment.Right), Divider(),
                Table("row-below", "Insert Row Below", static s => s.InsertTableRow(TablePlace.After)), Table("column-right", "Insert Column Right", static s => s.InsertTableColumn(TablePlace.After)),
                Tool("more", "menu.paragraph.table", ShowTableMenu), Divider(), Table("trash", "revive.deleteTable", static s => s.DeleteTable()));
            _tableState = at;
        }
        _tableBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // Above the table, or at the top of the window while its first rows are out of view, but never over the caret.
        double height = _tableBar.DesiredSize.Height, y = Math.Max(0, leaf.Bounds.Top - height);
        if (leaf.Bounds.Top >= 0 && leaf.Bounds.Top < height && leaf.Bounds.Bottom + height < _view.ActualHeight) y = leaf.Bounds.Bottom + 4;
        if (_view.CaretBounds(_session.Caret) is { } caret && y + _tableBar.DesiredSize.Height > caret.Top && y < caret.Bottom) y = leaf.Bounds.Bottom;
        Place(_tableBar, new Point(leaf.Bounds.Left - 4, y));

        Button Table(string icon, string key, Action<EditorSession> run, bool isActive = false) => Tool(icon, key, () =>
        {
            _view.Execute(run);
            _tableState = null;
            Queue();
        }, isActive);
    }

    private void ShowTableMenu()
    {
        var source = TableTools.Menu(_window, _view);
        var menu = new ContextMenu { PlacementTarget = _tableBar, Placement = PlacementMode.Bottom };
        foreach (var item in source.Items.Cast<Control>().ToList())
        {
            source.Items.Remove(item);
            menu.Items.Add(item);
        }
        menu.Closed += (_, _) => _window.FocusEditor();
        menu.IsOpen = true;
    }

    // ---- Pictures ----------------------------------------------------------------------------------------------

    private Border? _imageBar;
    private Thumb? _imageHandle;
    private Border? _imageFrame;
    private EditorTarget? _image;

    private void ShowImageBar(EditorTarget target)
    {
        HideImageBar();
        if (_session.IsReadOnly)
        {
            ViewImage(target);
            return;
        }
        _image = target;
        var node = target.Run.Node!;
        string? align = node.Kind == InlineKind.Html ? HtmlTag.Parse(node.Literal)?["data-align"] : null;
        _imageBar = Bar(Tool("zoom-in", "readingMode.viewImage", () => ViewImage(target)), Tool("edit", "Edit Image", () =>
        {
            HideImageBar();
            ImageTools.ShowEditor(_window, _tab, target);
        }), Divider(), Align("image", "Inline Image", null), Align("align-left", "Align Left", "left"), Align("align-center", "Align Center", "center"), Align("align-right", "Align Right", "right"), Divider(), Tool("trash", "Remove Image", () =>
        {
            HideImageBar();
            _view.Execute(s => s.ReplaceRange(target.Start, target.End, ""));
        }));
        _imageHandle = new Thumb { Width = 12, Height = 12, Cursor = Cursors.SizeNWSE, Focusable = false, Template = Handle() };
        double width = target.Bounds.Width;
        _imageHandle.DragDelta += (_, e) =>
        {
            width = Math.Clamp(width + e.HorizontalChange, 24, Math.Max(24, _view.ColumnWidth));
            Canvas.SetLeft(_imageHandle, target.Bounds.Left + width - 6);
            Canvas.SetTop(_imageHandle, target.Bounds.Top + target.Bounds.Height * width / target.Bounds.Width - 6);
        };
        _imageHandle.DragCompleted += (_, e) =>
        {
            HideImageBar();
            if (!e.Canceled && Math.Abs(width - target.Bounds.Width) > 1) ImageTools.SetAttribute(_view, target, "width", ((int)Math.Round(width / _view.Palette.Zoom)).ToString());
        };
        UpdateImageBar();

        Button Align(string icon, string key, string? value) => Tool(icon, key, () =>
        {
            HideImageBar();
            ImageTools.SetAttribute(_view, target, "data-align", value);
        }, align == value);

        static ControlTemplate Handle()
        {
            var dot = new FrameworkElementFactory(typeof(Border));
            dot.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            dot.SetValue(Border.BorderThicknessProperty, new Thickness(2));
            dot.SetResourceReference(Border.BorderBrushProperty, "themeColor");
            dot.SetResourceReference(Border.BackgroundProperty, "editorBgColor");
            return new ControlTemplate(typeof(Thumb)) { VisualTree = dot };
        }
    }

    private ImageEntry EntryOf(EditorTarget target) => _services.Editor.Images.Get(ImageStore.Resolve(ImageAttributes.Read(target.Run.Node)?.Source ?? "", _tab.Folder));

    private void ViewImage(EditorTarget target) => MediaViewer.Show(_window, EntryOf(target));

    private void UpdateImageBar()
    {
        // Any other selection, and any edit, is the end of working on the picture.
        if (_image is not { } target || _session.Selection.Start != target.Start || _session.Selection.End != target.End)
        {
            HideImageBar();
            return;
        }
        if (_view.CaretBounds(target.Start) is not { } start)
        {
            _imageBar!.Visibility = _imageHandle!.Visibility = Visibility.Collapsed;
            _imageFrame?.Visibility = Visibility.Collapsed;
            return;
        }
        var bounds = new Rect(start.X, target.Bounds.Top, target.Bounds.Width, target.Bounds.Height);
        if (_hoverOffset != _view.VerticalOffset) bounds.Offset(0, _hoverOffset - _view.VerticalOffset);
        // The line is taller than the picture that stands on its baseline.
        if (EntryOf(target) is { State: ImageState.Ready, Size: { Width: > 0 } size }) bounds.Height = Math.Min(bounds.Height, bounds.Width * size.Height / size.Width);
        _image = target with { Bounds = bounds };
        _imageBar!.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double y = bounds.Top - _imageBar.DesiredSize.Height;
        Place(_imageBar, new Point(bounds.Left + (bounds.Width - _imageBar.DesiredSize.Width) / 2, y >= 0 ? y : Math.Min(bounds.Bottom, _view.ActualHeight - _imageBar.DesiredSize.Height)));
        if (_imageHandle!.Parent is null) _pane.Overlay.Children.Add(_imageHandle);
        _imageHandle.Visibility = bounds.Width > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_imageFrame is null)
        {
            _imageFrame = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(2), IsHitTestVisible = false }.Style(Border.BorderBrushProperty, "themeColor");
            _pane.Overlay.Children.Insert(0, _imageFrame);
        }
        _imageFrame.Visibility = _imageHandle.Visibility;
        (_imageFrame.Width, _imageFrame.Height) = (bounds.Width + 4, bounds.Height + 4);
        Canvas.SetLeft(_imageFrame, bounds.Left - 2);
        Canvas.SetTop(_imageFrame, bounds.Top - 2);
        Canvas.SetLeft(_imageHandle, bounds.Right - 6);
        Canvas.SetTop(_imageHandle, bounds.Bottom - 6);
    }

    private void HideImageBar()
    {
        _image = null;
        _imageBar = Remove(_imageBar);
        _imageHandle = Remove(_imageHandle);
        _imageFrame = Remove(_imageFrame);
    }
}
