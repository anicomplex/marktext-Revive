using System.Text.RegularExpressions;
using System.Windows.Controls;
using MarkText.Revive.Core.Export;

namespace MarkText.Revive.Shell;

/// <summary>Asks how an exported document should look.</summary>
internal static partial class ExportDialog
{
    public static string SettingsPath(AppServices services) => Path.Combine(services.DataFolder, "export-settings.json");

    [GeneratedRegex(@"^/\*+[ \t]*([A-Za-z0-9 -]+)")] private static partial Regex ThemeName();

    /// <summary>Style sheets of the user, which only a browser can apply.</summary>
    private static IEnumerable<(string Label, string File)> OwnThemes(AppServices services)
    {
        string folder = Path.Combine(services.DataFolder, "themes", "export");
        if (!Directory.Exists(folder)) yield break;
        foreach (string file in Directory.EnumerateFiles(folder, "*.css"))
        {
            string head;
            using (var reader = new StreamReader(file)) head = reader.ReadLine() ?? "";
            yield return (ThemeName().Match(head) is { Success: true } match ? match.Groups[1].Value.Trim() : Path.GetFileName(file), file);
        }
    }

    public static void Show(MainWindow window, DocumentTab tab, bool isPdf)
    {
        var services = window.Services;
        var settings = ExportSettings.Load(SettingsPath(services));
        string T(string key) => services["exportSettings." + key];
        var dialog = Dialogs.Create(window, T("title"), 560);
        var form = new Form();
        string? themeFile = null;

        if (isPdf)
        {
            form.Title(T("page.label"));
            var custom = new StackPanel { Orientation = Orientation.Horizontal }.Add(form.Number(settings.PageSizeWidth, 50, 5000, v => settings.PageSizeWidth = v), Ui.Text(" × "), form.Number(settings.PageSizeHeight, 50, 5000, v => settings.PageSizeHeight = v));
            var customRow = form.Row(T("page.widthHeight"), custom);
            var sizes = ExportSettings.PageSizes.Select(s => (T("options.pageSizes." + s.Name.ToLowerInvariant()), s.Name)).Append((T("options.pageSizes.custom"), "custom")).ToArray();
            form.Panel.Children.Insert(form.Panel.Children.Count - 1, form.Row(T("page.pageSize"), form.Choice(sizes, settings.PageSize, v =>
            {
                settings.PageSize = v;
                customRow.Visibility = v == "custom" ? Visibility.Visible : Visibility.Collapsed;
            }), add: false));
            customRow.Visibility = settings.PageSize == "custom" ? Visibility.Visible : Visibility.Collapsed;
            form.Row(T("page.landscapeOrientation"), form.Switch(settings.IsLandscape, v => settings.IsLandscape = v));
            form.Row($"{T("page.pageMargin")} {T("page.topBottom")}", new StackPanel { Orientation = Orientation.Horizontal }.Add(form.Number(settings.PageMarginTop, 0, 200, v => settings.PageMarginTop = v), Ui.Text(" / "), form.Number(settings.PageMarginBottom, 0, 200, v => settings.PageMarginBottom = v)));
            form.Row($"{T("page.pageMargin")} {T("page.leftRight")}", new StackPanel { Orientation = Orientation.Horizontal }.Add(form.Number(settings.PageMarginLeft, 0, 200, v => settings.PageMarginLeft = v), Ui.Text(" / "), form.Number(settings.PageMarginRight, 0, 200, v => settings.PageMarginRight = v)));
        }
        else
        {
            form.Title(T("page.label"));
            form.Row(T("page.pageTitle"), form.Text(settings.HtmlTitle, v => settings.HtmlTitle = v));
        }

        form.Title(T("style.label"));
        var own = isPdf ? [] : OwnThemes(services).ToArray();
        own = [(services["revive.editorTheme"], ExportSettings.EditorTheme), .. services.Themes.All.Select(static t => ($"Typora: {t.Name}", t.Id)), .. own];
        string chosen = settings.Theme is "default" or "academic" or "liber" || Array.Exists(own, t => t.File == settings.Theme) ? settings.Theme : "default";
        form.Row(T("theme.theme"), form.Choice([(T("options.themes.default"), "default"), (T("options.themes.academic"), "academic"), (T("options.themes.liber"), "liber"), .. own], chosen, v => settings.Theme = v));
        settings.Theme = chosen;
        var fonts = new StackPanel { Visibility = settings.FontSettingsOverwrite ? Visibility.Visible : Visibility.Collapsed };
        form.Row(T("style.overwriteThemeFont"), form.Switch(settings.FontSettingsOverwrite, v =>
        {
            settings.FontSettingsOverwrite = v;
            fonts.Visibility = v ? Visibility.Visible : Visibility.Collapsed;
        }));
        fonts.Add(form.Row(T("style.fontFamily"), form.Font(settings.FontFamily, "Default", v => settings.FontFamily = v), add: false), form.Row(T("style.fontSize"), form.Number(settings.FontSize, 8, 32, v => settings.FontSize = v), add: false),
            form.Row(T("style.lineHeight"), form.Number(settings.LineHeight, 1, 2, v => settings.LineHeight = v), add: false));
        form.Panel.Children.Add(fonts);
        form.Row(T("autoNumberingHeadings"), form.Switch(settings.AutoNumberingHeadings, v => settings.AutoNumberingHeadings = v));
        form.Row(T("showFrontMatter"), form.Switch(settings.ShowFrontMatter, v => settings.ShowFrontMatter = v));

        if (isPdf)
        {
            form.Title(T("headerFooter.label"), T("headerFooter.description"));
            (string, int)[] types = [(T("options.headerFooterTypes.none"), 0), (T("options.headerFooterTypes.singleCell"), 1), (T("options.headerFooterTypes.threeCells"), 2)];
            form.Row(T("headerFooter.headerType"), form.Choice(types, settings.HeaderType, v => settings.HeaderType = v));
            form.Row(T("headerFooter.leftHeaderText"), form.Text(settings.HeaderTextLeft, v => settings.HeaderTextLeft = v));
            form.Row(T("headerFooter.mainHeaderText"), form.Text(settings.HeaderTextCenter, v => settings.HeaderTextCenter = v));
            form.Row(T("headerFooter.rightHeaderText"), form.Text(settings.HeaderTextRight, v => settings.HeaderTextRight = v));
            form.Row(T("headerFooter.footerType"), form.Choice(types, settings.FooterType, v => settings.FooterType = v));
            form.Row(T("headerFooter.leftFooterText"), form.Text(settings.FooterTextLeft, v => settings.FooterTextLeft = v));
            form.Row(T("headerFooter.mainFooterText"), form.Text(settings.FooterTextCenter, v => settings.FooterTextCenter = v));
            form.Row(T("headerFooter.rightFooterText"), form.Text(settings.FooterTextRight, v => settings.FooterTextRight = v));
            form.Row(T("headerFooter.customizeStyle"), form.Switch(settings.HeaderFooterCustomize, v => settings.HeaderFooterCustomize = v));
            form.Row(T("headerFooter.allowStyled"), form.Switch(settings.HeaderFooterStyled, v => settings.HeaderFooterStyled = v));
            form.Row(T("headerFooter.fontSize"), form.Number(settings.HeaderFooterFontSize, 8, 20, v => settings.HeaderFooterFontSize = v));
        }

        form.Title(T("toc.label"), T("toc.description"));
        form.Row(T("toc.title"), form.Text(settings.TocTitle, v => settings.TocTitle = v));
        form.Row(T("toc.includeTopHeading"), form.Switch(settings.TocIncludeTopHeading, v => settings.TocIncludeTopHeading = v), T("toc.includeTopHeadingDetail"));

        var export = Ui.Button(T("export"), () =>
        {
            dialog.Close();
            settings.Save(SettingsPath(services));
            if (isPdf) Exporting.Pdf(window, tab, settings);
            else
            {
                try { themeFile = File.Exists(settings.Theme) ? File.ReadAllText(settings.Theme) : null; }
                catch (IOException) { }
                Exporting.Html(window, tab, settings, themeFile);
            }
        }, isPrimary: true);
        export.IsDefault = true;
        export.Margin = new Thickness(8, 0, 0, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 12, 20, 18) }.Add(Ui.Button(services["common.cancel"], dialog.Close), export);
        dialog.Content = new DockPanel().Add(buttons.Docked(Dock.Bottom), new ScrollViewer { Content = form.Panel, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(20, 6, 20, 6) });
        dialog.ShowDialog();
        window.FocusEditor();
    }
}
