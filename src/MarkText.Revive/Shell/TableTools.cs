using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using MarkText.Revive.Editor;

namespace MarkText.Revive.Shell;

/// <summary>The size chooser and the commands for rows and columns.</summary>
internal static class TableTools
{
    private const int MostRows = 8, MostColumns = 10;

    /// <summary>A grid to pick a size from, with boxes for larger ones.</summary>
    private static UIElement SizeChooser(AppServices services, int rows, int columns, Action<int, int> chosen)
    {
        var cells = new Rectangle[MostRows, MostColumns];
        var grid = new UniformGrid { Rows = MostRows, Columns = MostColumns, Background = Brushes.Transparent };
        var rowBox = new TextBox { Text = rows.ToString(), Width = 46, TextAlignment = TextAlignment.Center };
        var columnBox = new TextBox { Text = columns.ToString(), Width = 46, TextAlignment = TextAlignment.Center };
        for (int r = 0; r < MostRows; r++)
        for (int c = 0; c < MostColumns; c++)
        {
            var cell = cells[r, c] = new Rectangle { Width = 18, Height = 18, Margin = new Thickness(1.5), RadiusX = 2, RadiusY = 2, StrokeThickness = 1 };
            cell.Style(Shape.StrokeProperty, "editorColor30");
            var (row, column) = (r + 1, c + 1);
            cell.MouseEnter += (_, _) => Show(row, column);
            cell.MouseLeftButtonUp += (_, _) => chosen(row, column);
            grid.Children.Add(cell);
        }
        Show(rows, columns);
        var ok = Ui.Button(services["common.ok"], Accept, isPrimary: true);
        ok.MinWidth = 60;
        var line = new DockPanel { Margin = new Thickness(2, 8, 2, 2) }.Add(ok.Docked(Dock.Right), Label(services["editor.insertTable.rows"]), rowBox, Label(services["editor.insertTable.columns"], 10), columnBox, new Border());
        var panel = new StackPanel().Add(grid, line);
        panel.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Accept();
        };
        panel.Loaded += (_, _) =>
        {
            rowBox.Focus();
            rowBox.SelectAll();
        };
        return panel;

        TextBlock Label(string text, double left = 0)
        {
            var label = Ui.Text(text, 13, "floatFontColor");
            label.Margin = new Thickness(left, 0, 6, 0);
            return label;
        }

        void Show(int row, int column)
        {
            (rowBox.Text, columnBox.Text) = (row.ToString(), column.ToString());
            for (int r = 0; r < MostRows; r++)
            for (int c = 0; c < MostColumns; c++)
                cells[r, c].Style(Shape.FillProperty, r < row && c < column ? "themeColor" : "floatBgColor");
        }

        void Accept()
        {
            if (int.TryParse(rowBox.Text, out int r) && int.TryParse(columnBox.Text, out int c) && r > 0 && c > 0) chosen(r, c);
        }
    }

    private static void Open(MainWindow window, EditorView view, int rows, int columns, Action<int, int> chosen)
    {
        var popup = new Popup { PlacementTarget = view, Placement = PlacementMode.Relative, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade };
        popup.Child = Ui.Card(SizeChooser(window.Services, rows, columns, (r, c) =>
        {
            popup.IsOpen = false;
            chosen(r, c);
        }), 8, new Thickness(10));
        popup.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) popup.IsOpen = false;
        };
        popup.Closed += (_, _) => window.FocusEditor();
        var caret = view.CaretBounds(view.Session.Caret) ?? new Rect(view.ColumnLeft, 40, 0, 20);
        popup.HorizontalOffset = Math.Clamp(caret.Left - 8, 0, Math.Max(0, view.ActualWidth - 260));
        popup.VerticalOffset = Math.Clamp(caret.Bottom + 4, 0, Math.Max(0, view.ActualHeight - 240));
        popup.IsOpen = true;
    }

    public static void ShowInsertDialog(MainWindow window, EditorView view) => Open(window, view, 3, 3, (rows, columns) => view.Execute(s => s.InsertTable(rows, columns)));

    public static void ShowResize(MainWindow window, EditorView view)
    {
        if (view.Session.TablePosition is { } at) Open(window, view, at.Rows, at.Columns, (rows, columns) => view.Execute(s => s.ResizeTable(rows, columns)));
    }

    public static MenuItem Menu(MainWindow window, EditorView view)
    {
        var services = window.Services;
        var menu = Ui.MenuItem(services["menu.paragraph.table"], null, "table");
        if (view.Session.TablePosition is not { } at) return menu;
        Add("Insert Row Above", s => s.InsertTableRow(TablePlace.Before), "arrow-up", at.Row > 0);
        Add("Insert Row Below", s => s.InsertTableRow(TablePlace.After), "arrow-down");
        Add("Remove Row", s => s.RemoveTableRow());
        Add("revive.moveRowUp", s => s.MoveTableRow(at.Row, at.Row - 1), null, at.Row > 0);
        Add("revive.moveRowDown", s => s.MoveTableRow(at.Row, at.Row + 1), null, at.Row + 1 < at.Rows);
        Line();
        Add("Insert Column Left", s => s.InsertTableColumn(TablePlace.Before), "arrow-left");
        Add("Insert Column Right", s => s.InsertTableColumn(TablePlace.After), "arrow-right");
        Add("Remove Column", s => s.RemoveTableColumn());
        Add("revive.moveColumnLeft", s => s.MoveTableColumn(at.Column, at.Column - 1), null, at.Column > 0);
        Add("revive.moveColumnRight", s => s.MoveTableColumn(at.Column, at.Column + 1), null, at.Column + 1 < at.Columns);
        Line();
        Add("Align Left", s => s.AlignTableColumn(ColumnAlignment.Left), "align-left");
        Add("Align Center", s => s.AlignTableColumn(ColumnAlignment.Center), "align-center");
        Add("Align Right", s => s.AlignTableColumn(ColumnAlignment.Right), "align-right");
        Line();
        menu.Items.Add(Ui.MenuItem(services["revive.resizeTable"], () => ShowResize(window, view), "table"));
        Add("revive.deleteTable", s => s.DeleteTable(), "trash");
        return menu;

        void Add(string key, Action<EditorSession> run, string? icon = null, bool isEnabled = true) => menu.Items.Add(Ui.MenuItem(services[key], () => view.Execute(run), icon, isEnabled));
        void Line() => menu.Items.Add(new Separator { Style = (Style)window.FindResource(MenuItem.SeparatorStyleKey) });
    }
}
