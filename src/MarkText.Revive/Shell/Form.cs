using System.Globalization;
using System.Windows.Controls;

namespace MarkText.Revive.Shell;

/// <summary>Rows of labels and controls, as the settings and the export dialog show them.</summary>
internal sealed class Form
{
    private static string[]? s_fonts;

    public StackPanel Panel { get; } = new();

    public void Title(string text, string? notes = null)
    {
        var title = Ui.Text(text, 15, isBold: true);
        title.Margin = new Thickness(0, Panel.Children.Count == 0 ? 8 : 24, 0, 6);
        Panel.Children.Add(title);
        if (notes is null) return;
        var block = Ui.Text(notes, 12, "editorColor60", wraps: true);
        block.Margin = new Thickness(0, 0, 0, 4);
        Panel.Children.Add(block);
    }

    public FrameworkElement Row(string label, FrameworkElement control, string? notes = null, bool add = true)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) }.Add(Ui.Text(label, 13, wraps: true));
        if (notes is not null)
        {
            var block = Ui.Text(notes, 12, "editorColor60", wraps: true);
            block.Margin = new Thickness(0, 3, 0, 0);
            text.Children.Add(block);
        }
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        System.Windows.Automation.AutomationProperties.SetName(control, label);
        // Rows with notes have more lines and need the more space around them to be told apart.
        double gap = notes is null ? 3 : 9;
        var row = new DockPanel { MinHeight = 40, Margin = new Thickness(0, gap, 0, gap) }.Add(control.Docked(Dock.Right), text);
        if (add) Panel.Children.Add(row);
        return row;
    }

    public CheckBox Switch(bool value, Action<bool> changed)
    {
        var box = new CheckBox { IsChecked = value, Style = (Style)Application.Current.FindResource("Switch") };
        box.Click += (_, _) => changed(box.IsChecked == true);
        return box;
    }

    public ComboBox Choice<T>((string Label, T Value)[] options, T value, Action<T> changed)
    {
        var box = new ComboBox { Width = 220 };
        foreach (var option in options) box.Items.Add(new ComboBoxItem { Content = option.Label });
        box.SelectedIndex = Array.FindIndex(options, o => Equals(o.Value, value));
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0) changed(options[box.SelectedIndex].Value);
        };
        return box;
    }

    /// <summary>Takes a text when it is complete, and puts back the last good one when it is not valid.</summary>
    public TextBox Text(string value, Action<string> changed, double width = 220, Func<string, bool>? isValid = null)
    {
        var box = new TextBox { Text = value, Width = width };
        box.LostKeyboardFocus += (_, _) => Take();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Take();
        };
        return box;

        void Take()
        {
            if (box.Text == value) return;
            if (isValid?.Invoke(box.Text) == false)
            {
                box.Text = value;
                return;
            }
            value = box.Text;
            changed(value);
        }
    }

    public TextBox Number(double value, double least, double most, Action<double> changed) =>
        Text(value.ToString("0.##", CultureInfo.CurrentCulture), text => changed(Read(text)!.Value), 70, text => Read(text) is { } number && number >= least && number <= most);

    private static double? Read(string text) =>
        double.TryParse(text, CultureInfo.CurrentCulture, out double value) || double.TryParse(text, CultureInfo.InvariantCulture, out value) ? value : null;

    /// <summary>A list of the installed fonts. Several fonts can be typed with commas between them.</summary>
    public ComboBox Font(string value, string standard, Action<string> changed)
    {
        s_fonts ??= [.. System.Windows.Media.Fonts.SystemFontFamilies.Select(NameOf).Where(static n => n.Length > 0 && !n.StartsWith("Global ", StringComparison.Ordinal)).Distinct().Order(StringComparer.CurrentCultureIgnoreCase)];
        var box = new ComboBox { Width = 220, IsEditable = true, IsTextSearchEnabled = true, MaxDropDownHeight = 320, Text = value };
        foreach (string font in s_fonts.Prepend(standard).Distinct()) box.Items.Add(font);
        box.Text = value;
        box.LostKeyboardFocus += (_, e) =>
        {
            if (!box.IsKeyboardFocusWithin) Take();
        };
        box.DropDownClosed += (_, _) => Take();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Take();
        };
        return box;

        void Take()
        {
            if (box.Text == value) return;
            value = box.Text.Trim().Length == 0 ? standard : box.Text.Trim();
            changed(value);
        }

        static string NameOf(FontFamily family)
        {
            var language = System.Windows.Markup.XmlLanguage.GetLanguage(CultureInfo.CurrentUICulture.IetfLanguageTag);
            return family.FamilyNames.TryGetValue(language, out string? name) ? name : family.Source;
        }
    }
}
