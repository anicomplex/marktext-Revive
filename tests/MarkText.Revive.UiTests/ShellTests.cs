using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using MarkText.Revive.Core.Export;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Core.Settings;
using MarkText.Revive.Core.Theming;
using MarkText.Revive.Editor;
using MarkText.Revive.Shell;

namespace MarkText.Revive.UiTests;

/// <summary>Uses the application the way a person does, down to the files on disk.</summary>
internal static class ShellTests
{
    private const string Sample = """
        ---
        title: Sample
        ---

        # Sample 示例

        Some *text* with **bold**, `code`, a [link](https://example.com "Title") and a formula $x^2$. 中文内容。

        ## Lists

        - [ ] open
        - [x] done

        1. first
        2. second
           - nested

        ## Table

        | Name | Value | 说明 |
        |:-----|------:|:----:|
        | one  |     1 | 甲 |
        | two  |     2 | 乙 |

        ### Code

        ```js
        const a = 1 // comment
        ```

        ```mermaid
        graph TD
          A[Start] --> B{Choice}
          B -->|yes| C[End]
        ```

        ```vega-lite
        {"data": {"values": [{"a": "A", "b": 28}, {"a": "B", "b": 55}]}, "mark": "bar",
         "encoding": {"x": {"field": "a"}, "y": {"field": "b", "type": "quantitative"}}}
        ```

        > A quote with 中文.

        $$
        \sum_{i=1}^{n} i = \frac{n(n+1)}{2}
        $$

        Last paragraph.

        """;

    [UiTest]
    private static void EditsAreSavedWithTheFormatOfTheFile()
    {
        using var desk = new Desk();
        string path = Path.Combine(desk.Folder, "windows.md");
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("# Title\r\n\r\n\r\ntext  \r\n* odd   list\r\n")]);
        var tab = desk.Open(path);
        Check.That(!tab.IsModified, "a file that was only opened counts as modified");
        tab.View!.Execute(static s => s.MoveTo(7));
        tab.View.Execute(static s => s.TypeText("!"));
        Check.That(tab.IsModified, "the edit was not noticed");
        desk.Run("file.save");
        Desk.Wait(() => !tab.IsModified, "saving");
        Check.Equal("\uFEFF# Title!\r\n\r\n\r\ntext  \r\n* odd   list\r\n", Encoding.UTF8.GetString(File.ReadAllBytes(path)), "file");
    }

    [UiTest]
    private static void AChangeOnDiskIsLoadedWhenNothingWasEdited()
    {
        using var desk = new Desk();
        var tab = desk.Open("a.md", "one\n");
        File.WriteAllText(tab.Path!, "one\ntwo\n");
        Desk.Wait(() => tab.Session!.Text.ToString() == "one\ntwo\n", "the new content");
        Check.That(!tab.IsModified, "the reloaded file counts as modified");
    }

    /// <summary>For places from which Windows reports no changes.</summary>
    [UiTest]
    private static void PollingNoticesChangesToo()
    {
        using var desk = new Desk();
        desk.Services.Preferences.Set("watcherUsePolling", true);
        var tab = desk.Open("a.md", "one\n");
        desk.Window.OpenFolder(desk.Folder);
        Desk.Wait(() => Desk.Find<FileRow>(desk.Window).Count() == 2, "the file tree");
        File.WriteAllText(tab.Path!, "one\ntwo\n");
        desk.Write("b.md", "new\n");
        Desk.Wait(() => tab.Session!.Text.ToString() == "one\ntwo\n", "the new content");
        Desk.Wait(() => Desk.Find<FileRow>(desk.Window).Count() == 3, "the new file in the tree");
        var later = DateTime.UtcNow.AddMinutes(1);
        File.SetLastWriteTimeUtc(tab.Path!, later);
        Desk.Wait(() => tab.Baseline.WrittenUtc > DateTime.UtcNow, "the new date");
        Check.That(!tab.IsModified && !tab.HasConflict, "a touched file counts as changed");
        desk.Services.Preferences.Set("watcherUsePolling", false);
        File.WriteAllText(tab.Path!, "three\n");
        Desk.Wait(() => tab.Session!.Text.ToString() == "three\n", "a report of Windows");
    }

    [UiTest]
    private static void EveryCommandWithAShortcutExists()
    {
        using var desk = new Desk();
        // The developer tools of a browser have nothing to show here, and the rest are commands for macOS only.
        string[] none = ["mt.hide", "mt.hide-others", "edit.screenshot", "view.toggle-dev-tools", "view.dev-reload"];
        var missing = Keybindings.Commands.Where(id => !desk.Window.Commands.ContainsKey(id)).Except(none).ToList();
        Check.Equal("", string.Join(" ", missing), "commands that do nothing");
        foreach (var command in desk.Window.Commands.Values)
        {
            Check.That(desk.Services[command.TextKey].Length > 0, command.Id + " has no text");
            // Fails for a name without a drawing.
            if (command.Icon is not null) new Icon(command.Icon, 16).Arrange(new Rect(0, 0, 20, 20));
        }
    }

    [UiTest]
    private static void TabsOpenSwitchAndClose()
    {
        using var desk = new Desk();
        for (int i = 0; i < 5; i++) desk.Open($"file{i}.md", $"# File {i}\n\ntext {i}\n");
        Check.Equal(5, desk.Window.Tabs.Count, "tabs");
        desk.Run("tabs.switchToFirst");
        Check.Equal("file0.md", desk.Window.ActiveTab!.Title, "active tab");
        desk.Run("tabs.cycleBackward");
        Check.Equal("file4.md", desk.Window.ActiveTab!.Title, "active tab");
        Desk.Shot("shell-tabs");
        desk.Run("file.close-tab");
        Desk.Wait(() => desk.Window.Tabs.Count == 4, "closing");
        desk.Open(Path.Combine(desk.Folder, "file1.md"));
        Check.Equal(4, desk.Window.Tabs.Count, "tabs after opening an open file");
    }

    [UiTest]
    private static void TheSideBarShowsFilesAndSearchesThem()
    {
        using var desk = new Desk();
        desk.Write("docs/guide.md", "# Guide\n\nneedle here\n");
        desk.Write("docs/deep/other.md", "nothing\n");
        desk.Write("readme.md", "a needle and another needle\n");
        desk.Window.OpenFolder(desk.Folder);
        Desk.Wait(() => Desk.Find<FileRow>(desk.Window).Count() >= 3, "the file tree");
        desk.Open(Path.Combine(desk.Folder, "docs/deep/other.md"));
        Desk.Pause(300);
        Desk.Shot("shell-sidebar");
        Desk.CheckTexts(desk.Window, "the side bar");
        desk.Window.SideBar.ShowSearch("needle");
        Desk.Wait(() => Desk.Find<SearchRowView>(desk.Window).Count() >= 4, "search results");
        Desk.Shot("shell-search");
    }

    [UiTest]
    private static void FindAndReplaceWorkInTheDocument()
    {
        using var desk = new Desk();
        var tab = desk.Open("a.md", "cat dog cat\n\n**cat**\n");
        desk.Run("edit.replace");
        var boxes = Desk.Find<TextBox>(desk.Window.Find).ToList();
        boxes[0].Text = "cat";
        Desk.Wait(() => tab.View!.Matches.Count == 3, "three matches");
        boxes[1].Text = "bird";
        Desk.Shot("shell-find");
        Desk.CheckTexts(desk.Window, "the find bar");
        Desk.Find<Button>(desk.Window.Find).Last(static b => b.IsVisible && b.IsEnabled && System.Windows.Automation.AutomationProperties.GetName(b) == AppServices.Current["search.replaceAll"]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Desk.Wait(() => tab.Session!.Text.ToString() == "bird dog bird\n\n**bird**\n", "replacing");
        tab.View!.Execute(static s => s.Undo());
        Check.Equal("cat dog cat\n\n**cat**\n", tab.Session!.Text.ToString(), "text after one undo");
    }

    [UiTest]
    private static void SourceModeKeepsTextAndPosition()
    {
        using var desk = new Desk();
        var tab = desk.Open("a.md", Sample);
        int at = tab.Session!.Text.ToString().IndexOf("nested", StringComparison.Ordinal);
        tab.View!.Execute(s => s.MoveTo(at));
        desk.Run("view.source-code-mode");
        Desk.Shot("shell-source");
        Check.Equal(at, tab.Session.Caret, "caret in the source");
        desk.Run("view.source-code-mode");
        Check.Equal(Sample.Replace("\r\n", "\n", StringComparison.Ordinal), tab.Session.Text.ToString(), "text");
        Check.Equal(at, tab.Session.Caret, "caret afterwards");
    }

    [UiTest]
    private static void EveryThemeAndLanguageCanBeShown()
    {
        using var desk = new Desk();
        desk.Open("a.md", Sample);
        desk.Services.Preferences.Set("tocVisible", true);
        foreach (string theme in (string[])[.. Theme.Light, .. Theme.Dark])
        {
            desk.Services.Preferences.Set("theme", theme);
            Desk.Settle();
            Check.Equal(theme, desk.Services.Theme.Id, "theme");
            if (theme is "dark" or "ulysses" or "nord") Desk.Shot("shell-theme-" + theme);
        }
        foreach (var (code, _) in Core.Settings.Localization.Languages)
        {
            desk.Services.Preferences.Set("language", code);
            Desk.Settle();
            Desk.CheckTexts(desk.Window, "the window in " + code);
        }
    }

    [UiTest]
    private static void EveryMenuOpens()
    {
        using var desk = new Desk(static s =>
        {
            s.Preferences.Set("githubAlerts", true);
            s.Preferences.Set("showPandocConvert", true);
        });
        desk.Open("a.md", Sample);
        desk.Services.Preferences.Set("language", "zh-CN");
        Desk.Settle();
        Desk.Find<Button>(desk.Window).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == AppServices.Current["menu.file.file"] || b.Content is Icon { Name_: "menu" }).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Desk.Settle();
        Desk.Shot("shell-menu");
        foreach (var menu in Desk.OpenMenus())
        {
            foreach (var item in menu.Items.OfType<MenuItem>().ToList())
            {
                item.IsSubmenuOpen = true;
                Desk.Settle();
                Check.That(item.Items.Count > 0, item.Header + " is empty");
                foreach (var inner in item.Items.OfType<MenuItem>()) Check.That(inner.Header is not string text || !text.StartsWith("menu.", StringComparison.Ordinal) && !text.StartsWith("commands.", StringComparison.Ordinal), "missing text " + inner.Header);
                if (item == menu.Items[2]) Desk.Shot("shell-menu-paragraph");
            }
            menu.IsOpen = false;
        }
    }

    /// <summary>Runs all commands that do not ask anything on a document, to see that none of them breaks it.</summary>
    [UiTest]
    private static void CommandsLeaveAValidDocument()
    {
        using var desk = new Desk(static s =>
        {
            foreach (string key in (string[])["githubAlerts", "footnote", "superSubScript", "highlightSyntax"]) s.Preferences.Set(key, true);
        });
        string text = Sample.Replace("\r\n", "\n", StringComparison.Ordinal);
        var tab = desk.Open("a.md", text);
        string[] places = ["Sample 示", "bold", "nested", "one  ", "const", "graph", "quote", "Last"];
        foreach (string id in desk.Window.Commands.Keys.Where(static c => c.StartsWith("paragraph.", StringComparison.Ordinal) || c.StartsWith("format.", StringComparison.Ordinal) || c is "edit.duplicate" or "edit.create-paragraph" or "edit.delete-paragraph"))
        {
            if (id is "paragraph.table" or "format.image") continue;
            foreach (string place in places)
            {
                tab.View!.Execute(s => s.Select(text.IndexOf(place, StringComparison.Ordinal), text.IndexOf(place, StringComparison.Ordinal) + place.TrimEnd().Length));
                var command = desk.Window.Commands[id];
                if (!command.IsEnabled) continue;
                try { command.Run(); }
                catch (Exception e) { throw new CheckFailedException($"{id} at “{place}”: {e}"); }
                tab.View.EnsureValid();
                while (tab.Session!.Document.CanUndo) tab.View.Execute(static s => s.Undo());
                Check.Equal(text, tab.Session.Text.ToString(), $"text after undoing {id} at “{place}”");
            }
        }
    }

    [UiTest]
    private static void ThePreferencesShowEveryCategory()
    {
        using var desk = new Desk();
        PreferencesWindow.Open(desk.Window);
        var window = Application.Current.Windows.OfType<PreferencesWindow>().Single();
        (window.Left, window.Top) = (0, 0);
        var list = Desk.Find<ListBox>(window).First();
        for (int i = 0; i < list.Items.Count; i++)
        {
            list.SelectedIndex = i;
            Desk.Settle();
            Desk.CheckTexts(window, "category " + i);
            Desk.Shot("preferences-" + i, 940, 700);
        }
        window.Close();
        Desk.Settle();
    }

    [UiTest]
    private static void PdfAndHtmlFilesAreWritten()
    {
        using var desk = new Desk();
        var tab = desk.Open("a.md", Sample + "\n\n[TOC]\n");
        string pdf = Path.Combine(Program.ShotFolder ?? desk.Folder, "export.pdf"), html = Path.Combine(Program.ShotFolder ?? desk.Folder, "export.html");
        var settings = new ExportSettings { FooterType = 1, FooterTextCenter = "Footer 页脚", HeaderType = 2, HeaderTextLeft = "Left", HeaderTextRight = "Right" };
        var task = MarkText.Revive.Printing.PagePrinter.ExportPdfAsync(Exporting.JobOf(desk.Window, tab, settings), pdf);
        Desk.Wait(() => task.IsCompleted, "the PDF file", 40_000);
        task.GetAwaiter().GetResult();
        string start = Encoding.Latin1.GetString(File.ReadAllBytes(pdf));
        Check.That(start.StartsWith("%PDF-1.", StringComparison.Ordinal) && start.TrimEnd().EndsWith("%%EOF", StringComparison.Ordinal), "not a PDF file");
        var write = Exporting.WriteHtmlAsync(desk.Window, tab, settings, null, html);
        Desk.Wait(() => write.IsCompleted, "the HTML file");
        write.GetAwaiter().GetResult();
        string page = File.ReadAllText(html);
        Check.That(page.Contains("<svg", StringComparison.Ordinal) && page.Contains("<math", StringComparison.Ordinal) && !page.Contains("<script", StringComparison.Ordinal), "the page is not complete");
    }

    [UiTest]
    private static void ThemesForTyporaWork()
    {
        using var desk = new Desk();
        string source = Path.Combine(desk.Folder, "downloaded");
        Directory.CreateDirectory(Path.Combine(source, "my-theme"));
        Directory.CreateDirectory(Path.Combine(source, "something-else"));
        File.WriteAllText(Path.Combine(source, "my-theme", "colors.css"), ":root{--bg-color:#102030;--text-color:#e0e0e0}");
        File.WriteAllText(Path.Combine(source, "my-theme", "run.exe"), "no part of a theme");
        File.WriteAllText(Path.Combine(source, "my-theme.css"), "@import url('my-theme/colors.css'); html{font-size:20px} #write h1{font-size:3rem;text-align:center} h2 span{background:#8ab4f8;color:#102030} blockquote{border-left:4px solid #8ab4f8;background:#203040}");
        string id = desk.Services.Themes.Import(Path.Combine(source, "my-theme.css"));
        string folder = desk.Services.Themes.Create();
        Check.Equal("typora:my-theme", id, "identifier");
        Check.That(File.Exists(Path.Combine(folder, "my-theme", "colors.css")) && !File.Exists(Path.Combine(folder, "my-theme", "run.exe")) && !Directory.Exists(Path.Combine(folder, "something-else")), "the wrong files were copied");
        Check.That(desk.Services.Themes.All.Contains((id, "My Theme")), "the theme is not in the list");

        var tab = desk.Open("a.md", "# One\n\n## Two\n\n> quote\n\ntext\n");
        desk.Window.SetTheme(id);
        Desk.Settle();
        var palette = tab.View!.Palette;
        Check.Equal("#102030", palette.Theme.Background.Css, "background");
        Check.Near(20, palette.FontSize, 0.01, "font size");
        Check.Near(60, palette.Style(new TextRole(TextRoleKind.Heading, 1)).Size, 0.01, "size of a heading");
        var first = tab.View.PlacedUnits[0].Layout.Flows.First();
        Check.Near(tab.View.ColumnWidth / 2, first.Origin.X + first.Flow.Lines[0].X + first.Flow.Lines[0].Text.Width / 2, 2, "middle of a centered heading");
        Desk.Shot("typora-theme");

        // A setting of the user goes before the theme, and an edited file is read again.
        desk.Services.Preferences.Set("fontSize", 14);
        Desk.Settle();
        Check.Near(14, tab.View.Palette.FontSize, 0.01, "font size of the user");
        File.WriteAllText(Path.Combine(folder, "my-theme.css"), "body{background:#fafafa}");
        File.SetLastWriteTimeUtc(Path.Combine(folder, "my-theme.css"), DateTime.UtcNow.AddMinutes(1));
        desk.Services.CheckTheme();
        Desk.Settle();
        Check.Equal("#fafafa", tab.View.Palette.Theme.Background.Css, "background after a change of the file");

        foreach (string theme in (string[])[id, ExportSettings.EditorTheme])
        {
            var settings = new ExportSettings { Theme = theme };
            string pdf = Path.Combine(desk.Folder, "a.pdf"), html = Path.Combine(desk.Folder, "a.html");
            var pages = MarkText.Revive.Printing.PagePrinter.ExportPdfAsync(Exporting.JobOf(desk.Window, tab, settings), pdf);
            Desk.Wait(() => pages.IsCompleted, "the PDF file", 40_000);
            pages.GetAwaiter().GetResult();
            var write = Exporting.WriteHtmlAsync(desk.Window, tab, settings, null, html);
            Desk.Wait(() => write.IsCompleted, "the HTML file");
            write.GetAwaiter().GetResult();
            Check.That(File.ReadAllText(html).Contains("background-color:#fafafa", StringComparison.Ordinal), "the page has other colors");
        }

        File.Delete(Path.Combine(folder, "my-theme.css"));
        desk.Services.CheckTheme();
        Desk.Settle();
        Check.Equal("light", desk.Services.Theme.Id, "theme after its file is gone");
    }

    [UiTest]
    private static void LongImagesAreWritten()
    {
        using var desk = new Desk();
        var tab = desk.Open("a.md", string.Concat(Enumerable.Repeat(Sample[Sample.IndexOf("# Sample", StringComparison.Ordinal)..] + "\n\n", 12)));
        string folder = Program.ShotFolder ?? desk.Folder, one = Path.Combine(folder, "long.png");
        foreach (string old in Directory.GetFiles(folder, "long*.png")) File.Delete(old);
        var whole = Write(new ExportSettings { ImageScale = 1, ImageMaxHeight = 65000 }, one);
        Check.Equal(one, string.Join('|', whole), "files");
        var (width, height, last) = Look(one);
        Check.Equal(750, width, "width");
        Check.That(height > 3000, $"only {height} high");
        Check.That(last is > 8 and < 80, $"{last} empty rows at the end");

        // The same document in parts: nothing is lost, and none is too high.
        var parts = Write(new ExportSettings { ImageScale = 2, ImageMaxHeight = 4000, ImageWidth = 400 }, Path.Combine(folder, "long-parts.png"));
        Check.That(parts.Count > 3 && parts[0].EndsWith(parts.Count > 9 ? "long-parts-01.png" : "long-parts-1.png", StringComparison.Ordinal), string.Join('|', parts));
        foreach (string part in parts)
        {
            var (partWidth, partHeight, _) = Look(part);
            Check.Equal(800, partWidth, "width of a part");
            Check.That(partHeight <= 4000, $"a part has {partHeight} rows");
        }
        Check.Equal(0, Directory.GetFiles(folder, "*.tmp").Length, "files left behind");

        List<string> Write(ExportSettings settings, string path)
        {
            var task = MarkText.Revive.Printing.PagePrinter.ExportImagesAsync(Exporting.JobOf(desk.Window, tab, settings), path);
            Desk.Wait(() => task.IsCompleted, "the picture", 40_000);
            return task.GetAwaiter().GetResult();
        }

        static (int Width, int Height, int EmptyRows) Look(string path)
        {
            using var stream = File.OpenRead(path);
            var frame = System.Windows.Media.Imaging.BitmapFrame.Create(stream, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            int stride = (frame.PixelWidth * frame.Format.BitsPerPixel + 7) / 8, empty = 0;
            byte[] row = new byte[stride];
            for (int y = frame.PixelHeight - 1; y >= 0; y--, empty++)
            {
                frame.CopyPixels(new Int32Rect(0, y, frame.PixelWidth, 1), row, stride, 0);
                if (Array.Exists(row, static value => value < 200)) break;
            }
            return (frame.PixelWidth, frame.PixelHeight, empty);
        }
    }

    [UiTest]
    private static void PresetsExportWithOneClick()
    {
        using var desk = new Desk();
        var tab = desk.Open("notes.md", "# Notes\n\ntext\n");
        var preset = new ExportPreset { Name = "Page", Format = ExportFormat.Html, Settings = new ExportSettings { Theme = "academic", Folder = ExportSettings.NextToDocument } };
        desk.Services.Presets.Set(preset);
        string page = Path.Combine(desk.Folder, "notes.html");
        Exporting.Run(desk.Window, tab, preset);
        Desk.Wait(() => preset.Written.Count == 1, "the export");
        Check.That(File.ReadAllText(page).Contains("<h1 id=\"notes\">Notes</h1>", StringComparison.Ordinal), "the page has no heading");

        // Its own file is replaced at once, and one of somebody else only after a question.
        tab.View!.Execute(static s => s.ReplaceRange(2, 7, "Other"));
        Exporting.Run(desk.Window, tab, preset);
        Desk.Wait(() => File.ReadAllText(page).Contains(">Other</h1>", StringComparison.Ordinal), "the second export");
        preset.Written.Clear();
        File.WriteAllText(page, "mine");
        Desk.InDialog(() => Exporting.Run(desk.Window, tab, preset), static dialog => Desk.CheckTexts(dialog, "the question"));
        Desk.Pause(200);
        Check.Equal("mine", File.ReadAllText(page), "a file that no preset has written");

        var again = new ExportPresets(Path.Combine(desk.Data, "export-presets.json"));
        Check.Equal("Page|Html|academic", string.Join('|', again.Items.Select(static p => $"{p.Name}|{p.Format}|{p.Settings.Theme}")), "saved presets");
        Desk.InDialog(() => ExportDialog.ManagePresets(desk.Window), static dialog =>
        {
            Desk.CheckTexts(dialog, "the list of presets");
            Desk.Shot("dialog-presets");
        });
        Desk.InDialog(() => ExportDialog.Show(desk.Window, tab, ExportFormat.Image), static dialog =>
        {
            Desk.CheckTexts(dialog, "the dialog for pictures");
            Desk.Shot("dialog-image");
        });
    }

    [UiTest]
    private static void AboutNamesTheAuthors()
    {
        using var desk = new Desk(static s => s.Preferences.Set("language", "zh-CN"));
        Desk.InDialog(() => desk.Run("help.about"), static dialog =>
        {
            Desk.CheckTexts(dialog, "the dialog about the program");
            string text = string.Join('\n', Desk.Find<TextBlock>(dialog).Select(static t => t.Text));
            Check.That(text.Contains("anicomplex", StringComparison.Ordinal) && text.Contains("基于 MarkText，感谢 Luo Ran", StringComparison.Ordinal), text);
            Desk.Shot("dialog-about");
        });
    }

    [UiTest]
    private static void OldVersionsCanBeRestored()
    {
        using var desk = new Desk();
        const string First = "# Plan\r\n\r\nThe quick brown fox\r\n\r\nend\r\n";
        var tab = desk.Open("plan.md", First);
        Replace("quick", "slow");
        Save();
        Replace("brown", "red");
        Save();
        Check.Equal("Saved:The slow red fox|Saved:The slow brown fox|Found:The quick brown fox", Versions(), "versions");

        // Another program writes, then the user gives up changes.
        File.WriteAllText(tab.Path!, First.Replace("fox", "wolf", StringComparison.Ordinal));
        var reload = desk.Window.ReloadAsync(tab);
        Desk.Wait(() => reload.IsCompleted, "reading the file again");
        Replace("wolf", "bear");
        tab.RememberUnsaved();
        Check.That(Versions().StartsWith("Unsaved:The quick brown bear|Saved:The slow red fox|", StringComparison.Ordinal), Versions());

        Desk.InDialog(() => HistoryDialog.Show(desk.Window, tab.Path), dialog =>
        {
            Desk.Pause(400);
            var list = Desk.Find<ListBox>(dialog).First();
            Check.Equal(4, list.Items.Count, "rows");
            list.SelectedIndex = 3;
            Desk.Pause(400);
            Desk.CheckTexts(dialog, "the history");
            var texts = Desk.Find<ComparedRow>(dialog).Select(static r => new System.Windows.Documents.TextRange(Desk.Find<TextBlock>(r).Last().ContentStart, Desk.Find<TextBlock>(r).Last().ContentEnd).Text).ToList();
            Check.That(texts.Contains("The quick brown fox") && texts.Contains("The quick brown bear"), string.Join('|', texts));
            Desk.Shot("dialog-history");
            Desk.Find<ComboBox>(dialog).Last(static b => b.Items.Count == 2 && b.Width < 200).SelectedIndex = 1;
            Desk.Pause(400);
            Desk.Shot("dialog-history-content");
            Desk.Find<Button>(dialog).First(static b => Equals(b.Content, "Restore")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        });
        Desk.Settle();
        Check.Equal(First.ReplaceLineEndings("\n"), tab.Session!.Text.ToString(), "text after restoring");
        Check.That(tab.IsModified, "nothing may be written without the user");
        tab.View!.Execute(static s => s.Undo());
        Check.That(tab.Session.Text.ToString().Contains("bear", StringComparison.Ordinal), "undo brings the text back");
        Save();

        // The versions follow the file, and nothing is kept when the user does not want it.
        string moved = Path.Combine(desk.Folder, "other.md");
        int count = Versions().Split('|').Length;
        Check.That(desk.Window.MoveFile(tab.Path!, moved), "moving the file");
        Check.Equal(count, Versions().Split('|').Length, "versions after moving");
        desk.Services.Preferences.Set("history", false);
        Replace("bear", "cat");
        Save();
        Check.Equal(count, Versions().Split('|').Length, "versions while it is off");

        void Replace(string from, string to) => tab.View!.Execute(s => s.ReplaceRange(s.Text.ToString().IndexOf(from, StringComparison.Ordinal), s.Text.ToString().IndexOf(from, StringComparison.Ordinal) + from.Length, to));

        void Save()
        {
            var save = desk.Window.SaveAsync(tab);
            Desk.Wait(() => save.IsCompleted, "saving");
            Check.That(save.Result, "not saved");
        }

        string Versions()
        {
            var versions = desk.Services.History.Ask(() => desk.Services.History.VersionsOf(tab.Path!), []);
            Desk.Wait(() => versions.IsCompleted, "the versions");
            return string.Join('|', versions.Result.Select(static v => $"{v.Kind}:{HistoryStore.Read(v)!.Split('\n')[2]}"));
        }
    }

    /// <summary>Pages are laid out on a thread of their own, with the same code as the editor.</summary>
    [UiTest]
    private static void TypingGoesOnWhileAPdfIsWritten()
    {
        using var desk = new Desk();
        var tab = desk.Open("a.md", string.Concat(Enumerable.Repeat(Sample[Sample.IndexOf("# Sample", StringComparison.Ordinal)..], 40)));
        string pdf = Path.Combine(desk.Folder, "export.pdf");
        tab.View!.Execute(static s => s.MoveTo(12));
        // A fast computer writes the file within a few keys, so it is written again until enough of them met.
        int typed = 0;
        for (var watch = Stopwatch.StartNew(); typed < 100;)
        {
            var task = MarkText.Revive.Printing.PagePrinter.ExportPdfAsync(Exporting.JobOf(desk.Window, tab, new ExportSettings()), pdf);
            for (; !task.IsCompleted; typed++)
            {
                Check.That(watch.Elapsed < TimeSpan.FromSeconds(60), $"not finished after {typed} keys");
                tab.View.Execute(s => s.TypeText(typed % 60 == 59 ? "\n" : "字x"));
                Desk.Pause(1);
            }
            task.GetAwaiter().GetResult();
            Check.That(new FileInfo(pdf).Length > 10_000, "the PDF file is too small");
        }
    }

    [UiTest]
    private static void UnsavedChangesComeBackAfterARestart()
    {
        string folder = Directory.CreateTempSubdirectory("revive-test-").FullName;
        string path = Path.Combine(folder, "a.md");
        File.WriteAllText(path, "saved\n");
        using (var desk = new Desk(folder: folder, data: Path.Combine(folder, ".data")))
        {
            var tab = desk.Open(path);
            tab.View!.Execute(static s => s.MoveTo(5));
            tab.View.Execute(static s => s.TypeText(" and changed"));
            var untitled = desk.Window.NewTab();
            untitled.View!.Execute(static s => s.TypeText("never saved"));
            // Nobody closes the window when the power goes out.
            Desk.Wait(() => Directory.Exists(Path.Combine(desk.Data, "drafts")) && Directory.GetFiles(Path.Combine(desk.Data, "drafts")).Length >= 2, "the drafts");
            Desk.Pause(1300);
            CopyFolder(desk.Data, Path.Combine(folder, "copy"));
            Directory.CreateDirectory(folder + "-2");
            CopyFolder(folder, folder + "-2");
        }
        folder += "-2";
        try
        {
            File.WriteAllText(path = Path.Combine(folder, "a.md"), "saved\n");
            var sessions = new SessionStore(Path.Combine(folder, "copy")).Load();
            using var again = new Desk(folder: folder, data: Path.Combine(folder, "copy"));
            again.Window.RestoreTabs(sessions[0]);
            Desk.Wait(() => again.Window.ActiveTab?.IsLoaded == true, "the restored tab");
            Check.Equal("never saved", again.Window.ActiveTab!.Session!.Text.ToString(), "untitled document");
            var first = again.Window.Tabs[0];
            again.Window.Activate(first);
            Desk.Wait(() => first.IsLoaded, "the first tab");
            Check.Equal("saved and changed\n", first.Session!.Text.ToString(), "changed document");
            Check.That(first.IsModified, "the recovered document counts as saved");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories).Where(f => !f.StartsWith(to, StringComparison.Ordinal)))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }
}
