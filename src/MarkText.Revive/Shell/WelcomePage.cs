using System.Windows.Controls;

namespace MarkText.Revive.Shell;

/// <summary>Shown while no document is open.</summary>
internal sealed class WelcomePage : Grid
{
    private readonly MainWindow _window;

    public WelcomePage(MainWindow window)
    {
        _window = window;
        this.Style(BackgroundProperty, "editorBgColor");
        window.Services.Recent.Changed += UpdateTexts;
        window.Closed += (_, _) => window.Services.Recent.Changed -= UpdateTexts;
        UpdateTexts();
    }

    public void UpdateTexts()
    {
        var services = _window.Services;
        Children.Clear();
        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Width = 380 };
        var logo = new Image { Source = AppServices.AppIcon.Decoder.Frames.MaxBy(static f => f.PixelWidth), Width = 84, Height = 84, Margin = new Thickness(0, 0, 0, 18) };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        var text = Ui.Text(services["recent.noTabsOpen"], 15, "editorColor60");
        text.HorizontalAlignment = HorizontalAlignment.Center;
        var create = Ui.Button(services["recent.newFile"], () => _window.NewTab(), isPrimary: true);
        var open = Ui.Button(services["menu.file.openFile"], _window.ShowOpenDialog);
        open.Margin = new Thickness(10, 0, 0, 0);
        body.Add(logo, text, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 26) }.Add(create, open));
        foreach (string path in services.Recent.Items.Take(6))
        {
            var row = Ui.Button("", () => _window.OpenPaths([path]));
            row.Style = (Style)Application.Current.FindResource("Plain");
            row.Width = double.NaN;
            row.Height = 30;
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            row.ToolTip = path;
            var folder = Ui.Text(Path.GetDirectoryName(path) ?? "", 11, "editorColor50").Docked(Dock.Right);
            folder.MaxWidth = 200;
            folder.Margin = new Thickness(12, 0, 6, 0);
            var name = Ui.Text(Path.GetFileName(path) is { Length: > 0 } file ? file : path);
            name.Margin = new Thickness(6, 0, 0, 0);
            row.Content = new DockPanel { Width = 366 }.Add(folder, name);
            System.Windows.Automation.AutomationProperties.SetName(row, path);
            body.Children.Add(row);
        }
        Children.Add(body);
    }
}

internal static class AboutDialog
{
    public static string Version => typeof(AboutDialog).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false) is [System.Reflection.AssemblyInformationalVersionAttribute version] ? version.InformationalVersion.Split('+')[0] : "";

    private const string Author = "anicomplex";

    public static void Show(MainWindow owner)
    {
        var services = owner.Services;
        var window = Dialogs.Create(owner, services["menu.help.about"], 420);
        var logo = new Image { Source = AppServices.AppIcon.Decoder.Frames.MaxBy(static f => f.PixelWidth), Width = 96, Height = 96 };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        var panel = new StackPanel { Margin = new Thickness(28, 24, 28, 22) };
        panel.Children.Add(logo);
        Line("MarkText Revive", 20, true, 12);
        Line(Version, 13, false, 4);
        Line($".NET {Environment.Version}  ·  {System.Runtime.InteropServices.RuntimeInformation.OSDescription}", 12, false, 4);
        // The name of the original is put in here, because in translations it is replaced by the one of this program.
        Line(services.Texts.Format("revive.aboutNative", ("original", "MarkText")), 13, false, 14);
        var author = Ui.Button(services.Texts.Format("revive.aboutAuthor", ("name", Author)), () => owner.OpenLink("https://github.com/anicomplex/marktext-Revive"));
        author.HorizontalAlignment = HorizontalAlignment.Center;
        author.Margin = new Thickness(0, 14, 0, 0);
        panel.Children.Add(author);
        Line(services.Texts.Format("revive.aboutOrigin", ("original", "MarkText")), 12, false, 16);
        Line(services.Texts.Format("about.copyright", ("year", DateTime.Now.Year)), 12, false, 2);
        var licenses = Ui.Button(services["revive.thirdParty"], () => owner.Start(Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt")));
        licenses.HorizontalAlignment = HorizontalAlignment.Center;
        licenses.Margin = new Thickness(0, 18, 0, 0);
        panel.Children.Add(licenses);
        window.Content = panel;
        window.ShowDialog();

        void Line(string text, double size, bool isBold, double above)
        {
            var line = Ui.Text(text, size, isBold ? "editorColor" : "editorColor80", wraps: true, isBold: isBold);
            line.TextAlignment = TextAlignment.Center;
            line.Margin = new Thickness(0, above, 0, 0);
            panel.Children.Add(line);
        }
    }
}
