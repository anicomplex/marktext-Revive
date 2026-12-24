using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace MarkText.Revive.Shell;

internal static class Dialogs
{
    /// <summary>Asks with one button per answer. Returns the index of the answer, or -1 when the window was closed.</summary>
    public static int Ask(Window owner, string title, string message, string? detail, string[] answers, int primary = 0, string icon = "info")
    {
        int result = -1;
        var window = Create(owner, title, 460);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        for (int i = 0; i < answers.Length; i++)
        {
            int index = i;
            var button = Ui.Button(answers[i], () =>
            {
                result = index;
                window.Close();
            }, i == primary);
            button.Margin = new Thickness(8, 0, 0, 0);
            button.IsDefault = i == primary;
            button.IsCancel = i == answers.Length - 1 && answers.Length > 1;
            buttons.Children.Add(button);
        }
        var text = new StackPanel();
        text.Children.Add(Ui.Text(message, 14, wraps: true, isBold: true));
        if (detail is not null)
        {
            var block = Ui.Text(detail, 13, "editorColor80", wraps: true);
            block.Margin = new Thickness(0, 8, 0, 0);
            text.Children.Add(new ScrollViewer { Content = block, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }
        var body = new DockPanel();
        var symbol = new Icon(icon, 28) { Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top };
        symbol.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, icon == "warning" ? "deleteColor" : "themeColor");
        body.Add(buttons.Docked(Dock.Bottom), symbol.Docked(Dock.Left), text);
        window.Content = new Border { Child = body, Padding = new Thickness(24, 20, 24, 20) };
        window.ShowDialog();
        return result;
    }

    public static Window Create(Window? owner, string title, double width)
    {
        var window = new Window
        {
            Title = title, Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (owner is { IsLoaded: true }) window.Owner = owner;
        Ui.Prepare(window, AppServices.Current);
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) window.Close();
        };
        return window;
    }

    /// <summary>Asks for one line of text. Returns null when the user cancelled.</summary>
    public static string? Prompt(Window owner, string title, string text, int selectLength = -1)
    {
        string? result = null;
        var services = AppServices.Current;
        var window = Create(owner, title, 420);
        var box = new TextBox { Text = text };
        var ok = Ui.Button(services["common.ok"], () =>
        {
            result = box.Text;
            window.Close();
        }, isPrimary: true);
        ok.IsDefault = true;
        ok.Margin = new Thickness(8, 0, 0, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) }.Add(Ui.Button(services["common.cancel"], window.Close), ok);
        window.Content = new StackPanel { Margin = new Thickness(20) }.Add(box, buttons);
        window.ContentRendered += (_, _) =>
        {
            box.Focus();
            box.Select(0, selectLength < 0 ? box.Text.Length : selectLength);
        };
        window.ShowDialog();
        return result;
    }
}

/// <summary>Messages at the bottom right that do not interrupt typing.</summary>
internal sealed class Notifications : StackPanel
{
    public Notifications()
    {
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(0, 0, 14, 10);
        Width = 380;
    }

    public void Show(string message, bool isError = false, params (string Label, Action Run)[] actions)
    {
        // The same message twice would only pile up.
        foreach (var old in Children.OfType<FrameworkElement>().Where(c => (string)c.Tag == message).ToList()) Children.Remove(old);
        var text = Ui.Text(message, 13, "floatFontColor", wraps: true);
        var symbol = new Icon(isError ? "warning" : "info", 18) { Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        symbol.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, isError ? "deleteColor" : "themeColor");
        Border? card = null;
        var close = Ui.IconButton("close", AppServices.Current["dialog.close"], () => Children.Remove(card), 14);
        close.VerticalAlignment = VerticalAlignment.Top;
        var body = new DockPanel();
        if (actions.Length > 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            for (int i = 0; i < actions.Length; i++)
            {
                var (label, run) = actions[i];
                var button = Ui.Button(label, () =>
                {
                    Children.Remove(card);
                    run();
                }, i == 0);
                button.Margin = new Thickness(8, 0, 0, 0);
                row.Children.Add(button);
            }
            body.Children.Add(row.Docked(Dock.Bottom));
        }
        body.Add(symbol.Docked(Dock.Left), close.Docked(Dock.Right), text);
        card = Ui.Card(body, 8, new Thickness(14, 10, 8, 12));
        card.Tag = message;
        System.Windows.Automation.AutomationProperties.SetLiveSetting(text, System.Windows.Automation.AutomationLiveSetting.Polite);
        Children.Add(card);
        if (actions.Length > 0) return;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(isError ? 12 : 5) };
        timer.Tick += (_, _) =>
        {
            if (card.IsMouseOver) return;
            timer.Stop();
            Children.Remove(card);
        };
        timer.Start();
    }
}
