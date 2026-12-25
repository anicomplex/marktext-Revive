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

    /// <param name="edited">Preset whose settings are changed, instead of an export with them.</param>
    public static void Show(MainWindow window, DocumentTab? tab, ExportFormat format, ExportPreset? edited = null)
    {
        var services = window.Services;
        var settings = edited is null ? ExportSettings.Load(SettingsPath(services)) : edited.Settings with { };
        string T(string key) => services["exportSettings." + key];
        var dialog = Dialogs.Create(window, edited is null ? $"{T("title")} – {Exporting.LabelOf(services, format)}" : $"{edited.Name} ({Exporting.LabelOf(services, format)})", 560);
        var form = new Form();
        bool isPdf = format == ExportFormat.Pdf, isImage = format == ExportFormat.Image;

        if (isImage)
        {
            form.Title(services["revive.image"]);
            form.Row(services["revive.imageWidth"], form.Number(settings.ImageWidth, 200, 4000, v => settings.ImageWidth = v), services["revive.imageWidthNote"]);
            form.Row(services["revive.imageScale"], form.Choice([("1×", 1.0), ("1.5×", 1.5), ("2×", 2.0), ("3×", 3.0)], settings.ImageScale, v => settings.ImageScale = v), services["revive.imageScaleNote"]);
            form.Row(services["revive.imageMargin"], form.Number(settings.ImageMargin, 0, 400, v => settings.ImageMargin = v));
            form.Row(services["revive.imageMaxHeight"], form.Number(settings.ImageMaxHeight, 1000, 65000, v => settings.ImageMaxHeight = v), services["revive.imageMaxHeightNote"]);
        }
        else if (isPdf)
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
        var own = format == ExportFormat.Html ? OwnThemes(services).ToArray() : [];
        own = [(services["revive.editorTheme"], ExportSettings.EditorTheme), .. services.Themes.All.Select(static t => ($"Typora: {t.Name}", t.Id)), .. own];
        string wanted = isImage ? settings.ImageTheme : settings.Theme;
        string chosen = wanted is "default" or "academic" or "liber" || Array.Exists(own, t => t.File == wanted) ? wanted : "default";
        form.Row(T("theme.theme"), form.Choice([(T("options.themes.default"), "default"), (T("options.themes.academic"), "academic"), (T("options.themes.liber"), "liber"), .. own], chosen, SetTheme));
        SetTheme(chosen);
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

        form.Title(services["revive.afterExport"]);
        (string, string)[] places = [(services["revive.askEveryTime"], ""), (services["revive.nextToDocument"], ExportSettings.NextToDocument), (services["revive.otherFolder"], "?")];
        if (settings.Folder is not ("" or ExportSettings.NextToDocument)) places = [.. places[..2], (settings.Folder, settings.Folder), places[2]];
        ComboBox? place = null;
        place = form.Choice(places, settings.Folder, v =>
        {
            if (v == "?")
            {
                var folder = new Microsoft.Win32.OpenFolderDialog();
                if (folder.ShowDialog(dialog) != true)
                {
                    place!.SelectedIndex = Array.FindIndex(places, p => p.Item2 == settings.Folder);
                    return;
                }
                v = folder.FolderName;
                ((ComboBoxItem)place!.Items[^1]).Content = v;
            }
            settings.Folder = v;
        });
        form.Row(services["revive.exportFolder"], place, services["revive.exportFolderNote"]);
        form.Row(services["revive.afterwards"], form.Choice([(services["revive.showMessage"], ""), (services["revive.openFile"], "open"), (services["contextMenu.tabs.showInFolder"], "folder")], settings.After, v => settings.After = v));

        var run = Ui.Button(edited is null ? T("export") : services["dialog.save"], () =>
        {
            if (edited is not null)
            {
                edited.Settings = settings;
                Save(services, window, () => services.Presets.Save());
                dialog.Close();
                return;
            }
            dialog.Close();
            settings.Save(SettingsPath(services));
            Exporting.Run(window, tab!, new ExportPreset { Name = T("title"), Format = format, Settings = settings });
        }, isPrimary: true);
        run.IsDefault = true;
        run.Margin = new Thickness(8, 0, 0, 0);
        var buttons = new DockPanel { Margin = new Thickness(20, 12, 20, 18), LastChildFill = false }.Add(run.Docked(Dock.Right), Ui.Button(services["common.cancel"], dialog.Close).Docked(Dock.Right));
        if (edited is null) buttons.Children.Add(Ui.Button(services["revive.saveAsPreset"], SavePreset).Docked(Dock.Left));
        form.Panel.Margin = new Thickness(20, 6, 20, 6);
        dialog.Content = new DockPanel().Add(buttons.Docked(Dock.Bottom), new Border { Height = 1 }.Style(Border.BackgroundProperty, "line").Docked(Dock.Bottom), new ScrollViewer { Content = form.Panel, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.ShowDialog();
        window.FocusEditor();

        void SetTheme(string value)
        {
            if (isImage) settings.ImageTheme = value;
            else settings.Theme = value;
        }

        void SavePreset()
        {
            // A box that still has the keyboard hands over its text when it loses it.
            Keyboard.ClearFocus();
            if (Dialogs.Prompt(dialog, services["revive.presetName"], Exporting.LabelOf(services, format))?.Trim() is not { Length: > 0 } name) return;
            if (services.Presets.Find(name) is not null && Dialogs.Ask(dialog, name, services.Texts.Format("revive.replacePreset", ("name", name)), null, [services["revive.replace"], services["common.cancel"]], 1) != 0) return;
            if (!Save(services, window, () => services.Presets.Set(new ExportPreset { Name = name, Format = format, Settings = settings with { } }))) return;
            dialog.Close();
            window.Notify(services.Texts.Format("revive.presetSaved", ("name", name)));
        }
    }

    private static bool Save(AppServices services, MainWindow window, Action save)
    {
        try
        {
            save();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            window.Notify($"{services["revive.presets"]}: {e.Message}", isError: true);
            return false;
        }
    }

    /// <summary>Lists the presets, to change or remove them.</summary>
    public static void ManagePresets(MainWindow window)
    {
        var services = window.Services;
        var dialog = Dialogs.Create(window, services["revive.managePresets"], 480);
        var list = new StackPanel { Margin = new Thickness(20, 12, 20, 0) };
        Fill();
        var close = Ui.Button(services["dialog.close"], dialog.Close, isPrimary: true);
        close.IsDefault = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(20, 12, 20, 18);
        dialog.Content = new DockPanel().Add(close.Docked(Dock.Bottom), new ScrollViewer { Content = list, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.ShowDialog();
        window.FocusEditor();

        void Fill()
        {
            list.Children.Clear();
            if (services.Presets.Items.Count == 0) list.Children.Add(Ui.Text(services["revive.noPresets"], 13, "editorColor60", wraps: true));
            foreach (var preset in services.Presets.Items.ToList())
            {
                var tools = new StackPanel { Orientation = Orientation.Horizontal }.Add(
                    Ui.Button(services["revive.changePreset"], () => Show(window, null, preset.Format, preset)),
                    Ui.Button(services["contextMenu.sideBar.rename"], () =>
                    {
                        if (Dialogs.Prompt(dialog, services["revive.presetName"], preset.Name)?.Trim() is not { Length: > 0 } name || services.Presets.Find(name) is { } other && other != preset) return;
                        preset.Name = name;
                        Save(services, window, services.Presets.Save);
                        Fill();
                    }),
                    Ui.Button(services["preferences.spellchecker.customDictionary.delete"], () =>
                    {
                        Save(services, window, () => services.Presets.Remove(preset));
                        Fill();
                    }));
                foreach (FrameworkElement tool in tools.Children) tool.Margin = new Thickness(6, 0, 0, 0);
                var row = new DockPanel { MinHeight = 44 }.Add(tools.Docked(Dock.Right), Ui.Text(Exporting.LabelOf(services, preset.Format), 12, "editorColor60").Docked(Dock.Right), Ui.Text(preset.Name, 13));
                foreach (FrameworkElement part in row.Children) part.VerticalAlignment = VerticalAlignment.Center;
                list.Children.Add(row);
            }
        }
    }
}
