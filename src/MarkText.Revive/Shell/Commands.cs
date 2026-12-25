using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MarkText.Revive.Core.Export;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Editor;

namespace MarkText.Revive.Shell;

internal sealed record Command(string Id, string TextKey, Action Run, Func<bool>? CanRun = null, Func<bool>? IsChecked = null, string? Icon = null)
{
    public bool IsEnabled => CanRun?.Invoke() ?? true;
}

internal sealed partial class MainWindow
{
    public IReadOnlyDictionary<string, Command> Commands { get; }

    public void Run(string id)
    {
        if (Commands.TryGetValue(id, out var command) && command.IsEnabled) command.Run();
    }

    private Dictionary<string, Command> CreateCommands()
    {
        var commands = new Dictionary<string, Command>();
        var preferences = Services.Preferences;
        bool HasTab() => ActiveTab is { IsLoaded: true };
        bool CanEdit() => ActiveTab is { IsLoaded: true, IsReadOnly: false };
        bool CanStyle() => CanEdit() && !View!.Session.SourceMode;

        void Add(string id, string text, Action run, Func<bool>? can = null, Func<bool>? isChecked = null, string? icon = null) => commands[id] = new Command(id, text, run, can, isChecked, icon);
        void Edit(string id, string text, Action<EditorSession> run, Func<bool>? isChecked = null, string? icon = null, bool inSource = false) => Add(id, text, () => View!.Execute(run), inSource ? CanEdit : CanStyle, isChecked, icon);
        void Toggle(string id, string text, string key) => Add(id, text, () => preferences.Toggle(key), null, () => preferences.Is(key));
        void Format(string id, string text, InlineFormat format, string icon) => Edit(id, text, s => s.ToggleFormat(format), () => HasTab() && View!.Session.ActiveFormats.HasFlag(format), icon, inSource: true);
        bool Is(Func<BlockState, bool> test) => HasTab() && !View!.Session.SourceMode && test(View.Session.State);

        Add("file.new-window", "menu.file.newWindow", () => { var window = new MainWindow(Services); window.NewTab(); window.Show(); });
        Add("file.new-tab", "menu.file.newTab", () => NewTab(), icon: "plus");
        Add("file.open-file", "menu.file.openFile", ShowOpenDialog, icon: "file");
        Add("file.open-folder", "menu.file.openFolder", () => ShowFolderDialog(add: false), icon: "folder");
        Add("file.add-folder", "menu.file.addFolder", () => ShowFolderDialog(add: true));
        Add("file.save", "menu.file.save", async () => await SaveAsync(ActiveTab!), HasTab, icon: "save");
        Add("file.save-as", "menu.file.saveAs", async () => await SaveAsAsync(ActiveTab!), HasTab);
        Add("file.save-all", "sideBar.tree.saveAll", async () => await SaveAllAsync(), () => Tabs.Any(static t => t.IsModified));
        Toggle("file.toggle-auto-save", "menu.file.autoSave", "autoSave");
        Add("file.move-file", "menu.file.moveTo", MoveTo, HasTab);
        Add("file.rename-file", "menu.file.rename", () => Rename(ActiveTab!), HasTab);
        Add("file.show-history", "revive.history", () => HistoryDialog.Show(this, ActiveTab?.Path));
        Add("file.import-file", "menu.file.import", () => Exporting.ImportDialog(this));
        Add("file.export-file.html", "menu.file.exportHtml", () => ExportDialog.Show(this, ActiveTab!, ExportFormat.Html), HasTab);
        Add("file.export-file.pdf", "menu.file.exportPdf", () => ExportDialog.Show(this, ActiveTab!, ExportFormat.Pdf), HasTab);
        Add("file.export-file.image", "revive.exportImage", () => ExportDialog.Show(this, ActiveTab!, ExportFormat.Image), HasTab);
        Add("file.export-with-preset", "revive.exportWithPreset", ChoosePreset, () => HasTab() && Services.Presets.Items.Count > 0);
        Add("file.manage-export-presets", "revive.managePresets", () => ExportDialog.ManagePresets(this));
        Add("file.print", "menu.file.print", () => Exporting.Print(this, ActiveTab!), HasTab);
        Add("file.preferences", "menu.file.preferences", () => PreferencesWindow.Open(this), icon: "settings");
        Add("file.close-tab", "menu.file.closeTab", () => { if (ActiveTab is null) Close(); else CloseTab(ActiveTab); });
        Add("file.close-window", "menu.file.closeWindow", Close);
        Add("file.quit", "menu.file.quit", () => { foreach (var window in Services.Windows.ToList()) window.Close(); });
        Add("file.quick-open", "commands.file.quickOpen", () => _palette.OpenFiles(), () => Folders.Count > 0);
        Add("file.quick-open-recent", "menu.file.openRecentMore", () => _palette.OpenRecent());
        Add("file.clear-recent", "menu.file.clearRecentlyUsed", Services.Recent.Clear, () => Services.Recent.Items.Count > 0);
        Add("file.reveal-in-sidebar", "commands.file.revealInSideBar", () => _sideBar.Reveal(ActiveTab!.Path, force: true), () => ActiveTab?.Path is not null);
        Add("file.change-encoding", "commands.file.changeEncoding", ChooseEncoding, HasTab);
        Add("file.change-line-ending", "commands.file.changeLineEnding", ChooseLineEnding, CanEdit);
        Add("file.trailing-newline", "commands.file.trailingNewline", ChooseTrailingNewline);
        Add("file.zoom", "commands.file.zoom", ChooseZoom);
        Add("file.line-ending-crlf", "menu.edit.lineEndingCrlf", () => ActiveTab!.SetFormat(ActiveTab.Format with { LineEnding = LineEnding.CrLf, IsMixed = false }), CanEdit, () => HasTab() && ActiveTab!.Format is { LineEnding: LineEnding.CrLf, IsMixed: false });
        Add("file.line-ending-lf", "menu.edit.lineEndingLf", () => ActiveTab!.SetFormat(ActiveTab.Format with { LineEnding = LineEnding.Lf, IsMixed = false }), CanEdit, () => HasTab() && ActiveTab!.Format is { LineEnding: LineEnding.Lf, IsMixed: false });

        Add("edit.undo", "menu.edit.undo", () => View!.Execute(static s => s.Undo()), () => CanEdit() && View!.Session.Document.CanUndo);
        Add("edit.redo", "menu.edit.redo", () => View!.Execute(static s => s.Redo()), () => CanEdit() && View!.Session.Document.CanRedo);
        Add("edit.cut", "menu.edit.cut", () => ClipboardTools.Cut(View!), CanEdit);
        Add("edit.copy", "menu.edit.copy", () => ClipboardTools.Copy(View!), HasTab, icon: "copy");
        Add("edit.paste", "menu.edit.paste", () => ClipboardTools.Paste(this, ActiveTab!), CanEdit);
        Add("edit.copy-as-rich", "menu.edit.copyAsRich", () => ClipboardTools.CopyRich(View!), HasTab);
        Add("edit.copy-as-html", "menu.edit.copyAsHtml", () => ClipboardTools.CopyHtml(View!), HasTab);
        Add("edit.paste-as-plaintext", "menu.edit.pasteAsPlainText", () => ClipboardTools.Paste(this, ActiveTab!, isPlain: true), CanEdit);
        Add("edit.select-all", "menu.edit.selectAll", () => { View!.Session.SelectAll(); View.Invalidate(); }, HasTab);
        Edit("edit.duplicate", "menu.edit.duplicate", static s => s.DuplicateBlock(), icon: "duplicate");
        Edit("edit.create-paragraph", "menu.edit.createParagraph", static s => s.NewParagraph());
        Edit("edit.delete-paragraph", "menu.edit.deleteParagraph", static s => s.DeleteBlock(), icon: "trash");
        Add("edit.find", "menu.edit.find", () => _find.Open(false), HasTab, icon: "search");
        Add("edit.replace", "menu.edit.replace", () => _find.Open(true), CanEdit);
        Add("edit.find-next", "menu.edit.findNext", () => _find.Step(1), HasTab);
        Add("edit.find-previous", "menu.edit.findPrevious", () => _find.Step(-1), HasTab);
        Add("edit.find-in-folder", "menu.edit.findInFolder", () => _sideBar.ShowSearch(View?.Session.SelectedText));

        for (int level = 1; level <= 6; level++)
        {
            int n = level;
            Edit($"paragraph.heading-{n}", $"menu.paragraph.heading{n}", s => s.SetHeading(n), () => Is(b => b.HeadingLevel == n));
        }
        Edit("paragraph.upgrade-heading", "menu.paragraph.promoteHeading", static s => s.ShiftHeading(-1));
        Edit("paragraph.degrade-heading", "menu.paragraph.demoteHeading", static s => s.ShiftHeading(1));
        Add("paragraph.table", "menu.paragraph.table", () => TableTools.ShowInsertDialog(this, View!), CanStyle, () => Is(static b => b.Leaf == BlockKind.Table), "table");
        Edit("paragraph.code-fence", "menu.paragraph.codeFences", static s => s.ToggleCodeBlock(), () => Is(static b => b.Leaf == BlockKind.CodeBlock), "code");
        Edit("paragraph.quote-block", "menu.paragraph.quoteBlock", static s => s.ToggleQuote(), () => Is(static b => b.InQuote), "quote");
        Edit("paragraph.math-formula", "menu.paragraph.mathBlock", static s => s.ToggleMathBlock(), () => Is(static b => b.Leaf == BlockKind.MathBlock), "math");
        Edit("paragraph.html-block", "menu.paragraph.htmlBlock", static s => s.ToggleHtmlBlock(), () => Is(static b => b.Leaf == BlockKind.HtmlBlock), "html");
        Edit("paragraph.order-list", "menu.paragraph.orderedList", static s => s.ToggleList(ListKind.Ordered), () => Is(static b => b.List == ListKind.Ordered), "order-list");
        Edit("paragraph.bullet-list", "menu.paragraph.bulletList", static s => s.ToggleList(ListKind.Bullet), () => Is(static b => b.List == ListKind.Bullet), "bullet-list");
        Edit("paragraph.task-list", "menu.paragraph.taskList", static s => s.ToggleList(ListKind.Task), () => Is(static b => b.List == ListKind.Task), "task-list");
        Edit("paragraph.loose-list-item", "menu.paragraph.looseListItem", static s => s.ToggleLoose(), () => Is(static b => b.IsLoose));
        Edit("paragraph.paragraph", "menu.paragraph.paragraph", static s => s.ToParagraph(), () => Is(static b => b.Leaf == BlockKind.Paragraph), "paragraph");
        Edit("paragraph.horizontal-line", "menu.paragraph.horizontalRule", static s => s.InsertRule(), () => Is(static b => b.Leaf == BlockKind.ThematicBreak), "rule");
        Edit("paragraph.front-matter", "menu.paragraph.frontMatter", static s => s.InsertFrontMatter(), () => Is(static b => b.Leaf == BlockKind.FrontMatter), "front-matter");
        Edit("paragraph.table-of-contents", "revive.contents", static s => s.InsertContents(), null, "toc");
        foreach (string type in GitHubAlert.Types) Edit("paragraph.alert-" + type, type, s => s.SetAlert(s.State.Alert == type ? null : type), () => Is(b => b.Alert == type));

        Format("format.strong", "menu.format.bold", InlineFormat.Strong, "bold");
        Format("format.emphasis", "menu.format.italic", InlineFormat.Emphasis, "italic");
        Format("format.underline", "menu.format.underline", InlineFormat.Underline, "underline");
        Format("format.superscript", "menu.format.superscript", InlineFormat.Superscript, "superscript");
        Format("format.subscript", "menu.format.subscript", InlineFormat.Subscript, "subscript");
        Format("format.highlight", "menu.format.highlight", InlineFormat.Highlight, "highlight");
        Format("format.inline-code", "menu.format.inlineCode", InlineFormat.Code, "code");
        Format("format.inline-math", "menu.format.inlineMath", InlineFormat.Math, "math");
        Format("format.strike", "menu.format.strikethrough", InlineFormat.Strike, "strike");
        Edit("format.hyperlink", "menu.format.hyperlink", static s => s.ToggleLink(), () => HasTab() && View!.Session.ActiveFormats.HasFlag(InlineFormat.Link), "link");
        Add("format.image", "menu.format.image", () => ImageTools.ShowEditor(this, ActiveTab!, null), CanStyle, null, "image");
        Edit("format.clear-format", "menu.format.clearFormat", static s => s.ClearFormats(), icon: "clear");

        Add("window.minimize", "menu.window.minimize", () => WindowState = WindowState.Minimized);
        Add("window.toggle-always-on-top", "menu.window.alwaysOnTop", () => Topmost = !Topmost, null, () => Topmost);
        Add("window.zoomIn", "menu.window.zoomIn", () => Zoom(0.125));
        Add("window.zoomOut", "menu.window.zoomOut", () => Zoom(-0.125));
        Add("window.resetZoom", "menu.window.resetZoom", () => preferences.Set("zoom", 1.0));
        Add("window.toggle-full-screen", "menu.window.fullScreen", ToggleFullScreen, null, () => _isFullScreen);
        Add("window.change-theme", "commands.window.changeTheme", ChooseTheme);
        Add("window.import-theme", "revive.importTheme", ImportTheme);
        Add("window.open-theme-folder", "revive.openThemeFolder", () => Start(Services.Themes.Create()));

        Add("view.read-only-mode", "readingMode.title", ToggleReading, HasTab, () => ActiveTab?.IsReadOnly == true);
        Add("view.command-palette", "menu.view.commandPalette", () => _palette.OpenCommands());
        Toggle("view.source-code-mode", "menu.view.sourceCodeMode", "sourceCodeModeEnabled");
        Toggle("view.typewriter-mode", "menu.view.typewriterMode", "typewriter");
        Toggle("view.focus-mode", "menu.view.focusMode", "focus");
        Toggle("view.toggle-sidebar", "menu.view.toggleSidebar", "sideBarVisible");
        Toggle("view.toggle-toc", "menu.view.toggleTableOfContents", "tocVisible");
        Add("view.toggle-tabbar", "menu.view.toggleTabbar", () => { _wasTabBarHidden = preferences.Is("tabBarVisible"); preferences.Toggle("tabBarVisible"); }, null, () => preferences.Is("tabBarVisible"));
        Add("view.reload-images", "menu.view.reloadImages", () => View!.ReloadImages(), HasTab);
        Add("view.outline-collapse-all", "commands.view.outlineCollapseAll", () => _outline.ExpandAll(false), HasTab);
        Add("view.outline-expand-all", "commands.view.outlineExpandAll", () => _outline.ExpandAll(true), HasTab);
        Add("view.text-direction", "commands.view.textDirection", () => _palette.Choose(
            [(Services["preferences.editor.misc.textDirection.ltr"], "ltr"), (Services["preferences.editor.misc.textDirection.rtl"], "rtl")], preferences.String("textDirection"), v => preferences.Set("textDirection", v)));

        Add("tabs.cycleForward", "commands.tabs.cycleForward", () => CycleTab(1));
        Add("tabs.cycleBackward", "commands.tabs.cycleBackward", () => CycleTab(-1));
        Add("tabs.switchToLeft", "commands.tabs.switchToLeft", () => CycleTab(-1));
        Add("tabs.switchToRight", "commands.tabs.switchToRight", () => CycleTab(1));
        string[] ordinals = ["First", "Second", "Third", "Fourth", "Fifth", "Sixth", "Seventh", "Eighth", "Ninth", "Tenth"];
        for (int i = 0; i < ordinals.Length; i++)
        {
            int n = i;
            Add("tabs.switchTo" + ordinals[i], "commands.tabs.switchTo" + ordinals[i], () => Activate(Tabs[n]), () => n < Tabs.Count);
        }

        Add("spellchecker.switch-language", "commands.spellchecker.switchLanguage", () => _palette.Choose(
            [.. Services.Spelling.Languages().Select(static l => (SpellChecker.NameOf(l), l))], preferences.String("spellcheckerLanguage"), v => preferences.Set("spellcheckerLanguage", v)), () => preferences.Is("spellcheckerEnabled"));

        const string Home = "https://github.com/anicomplex/marktext-Revive";
        Add("docs.user-guide", "commands.docs.userGuide", () => Start(Home + "/blob/develop/docs/README.md"));
        Add("docs.markdown-syntax", "menu.help.markdownReference", () => Start("https://github.com/marktext/marktext/blob/develop/docs/MARKDOWN_SYNTAX.md"));
        Add("help.changelog", "menu.help.changelog", () => Start(Home + "/blob/develop/CHANGELOG.md"));
        Add("help.report-bug", "menu.help.reportBug", () => Start(Home + "/issues"));
        Add("help.view-source", "menu.help.viewSource", () => Start(Home));
        Add("file.check-update", "menu.help.checkUpdates", () => Start(Home + "/releases"));
        Add("help.license", "menu.help.license", () => Start(Home + "/blob/develop/LICENSE"));
        Add("help.about", "menu.help.about", () => AboutDialog.Show(this));
        return commands;
    }

    private void Zoom(double step) => Services.Preferences.Set("zoom", Math.Clamp(Math.Round(Services.Preferences.Number("zoom") + step, 3), 0.5, 3));

    public void ToggleReading()
    {
        if (ActiveTab is not { } tab) return;
        tab.IsReadOnly = !tab.IsReadOnly;
        _strip.UpdateActive();
        if (tab is { IsReadOnly: true, IsModified: true }) Notify(Services["readingMode.unsaved"]);
        tab.View?.Reset();
    }

    // ---- Choices in the palette --------------------------------------------------------------------------------

    private void ChooseEncoding()
    {
        var tab = ActiveTab!;
        var choices = new List<(string, string)>();
        // Reading again only makes sense while nothing would be lost by it.
        bool canReopen = tab.Path is not null && !tab.IsModified;
        foreach (var (id, name) in Encodings.All) choices.Add((name, id));
        _palette.Choose(choices, tab.Format.Encoding, async id =>
        {
            if (id == tab.Format.Encoding) return;
            int answer = !canReopen ? 1 : Dialogs.Ask(this, Services["commands.file.changeEncoding"], Encodings.NameOf(id), Services["revive.encodingChoice"], [Services["revive.reopenWith"], Services["revive.saveWith"], Services["dialog.cancel"]]);
            if (answer == 0) await ReloadAsync(tab, id);
            else if (answer == 1) tab.SetFormat(tab.Format with { Encoding = id, HasBom = false });
        });
    }

    private void ChooseLineEnding() => _palette.Choose([(Services["menu.edit.lineEndingCrlf"], "file.line-ending-crlf"), (Services["menu.edit.lineEndingLf"], "file.line-ending-lf")],
        ActiveTab!.Format.LineEnding == LineEnding.CrLf ? "file.line-ending-crlf" : "file.line-ending-lf", Run);

    private void ChooseTrailingNewline() => _palette.Choose(
        [.. new[] { "trimAll", "ensureOne", "preserve", "doNothing" }.Select((k, i) => (Services["preferences.editor.fileRepresentation.trailingNewlines." + k], i.ToString()))],
        Services.Preferences.String("trimTrailingNewline"), v => Services.Preferences.Set("trimTrailingNewline", int.Parse(v)));

    private void ChooseZoom() => _palette.Choose([.. new[] { 0.5, 0.625, 0.75, 0.875, 1, 1.125, 1.25, 1.375, 1.5, 1.625, 1.75, 2 }.Select(z => ($"{z * 100:0.#}%", z.ToString(System.Globalization.CultureInfo.InvariantCulture)))],
        Services.Preferences.Number("zoom").ToString(System.Globalization.CultureInfo.InvariantCulture), v => Services.Preferences.Set("zoom", double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)));

    private void ChooseTheme() => _palette.Choose([.. Theme.Light.Concat(Theme.Dark).Select(id => (Services[Theme.Get(id).TranslationKey], id)), .. Services.Themes.All.Select(static t => ($"Typora: {t.Name}", t.Id))], Services.Theme.Id, SetTheme);

    private void ChoosePreset() => _palette.Choose([.. Services.Presets.Items.Select(static p => (p.Name, p.Name))], "", name =>
    {
        if (Services.Presets.Find(name) is { } preset && ActiveTab is { IsLoaded: true } tab) Exporting.Run(this, tab, preset);
    });

    private void ImportTheme()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = Services["revive.importTheme"], Filter = "CSS|*.css", Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        string? last = null;
        try { foreach (string file in dialog.FileNames) last = Services.Themes.Import(file); }
        catch (Exception e) when (IsFileError(e)) { Notify(e.Message, isError: true); }
        if (last is not null) SetTheme(last);
    }

    /// <summary>Chooses a theme. While the system decides, it becomes the one for the current appearance.</summary>
    public void SetTheme(string id)
    {
        var preferences = Services.Preferences;
        if (!preferences.Is("followSystemTheme"))
        {
            preferences.Set("theme", id);
            return;
        }
        bool isDark = Services.ThemeOf(id).IsDark;
        preferences.Set(isDark ? "darkModeTheme" : "lightModeTheme", id);
        if (isDark == Services.Theme.IsDark) return;
        preferences.Set("theme", id);
        preferences.Set("followSystemTheme", false);
    }

    // ---- Menus -------------------------------------------------------------------------------------------------

    private static readonly (string Key, string[] Items)[] s_menus =
    [
        ("menu.file.file", ["file.new-tab", "file.new-window", "-", "file.open-file", "file.open-folder", "file.add-folder", "*recent", "-", "file.save", "file.save-as", "file.toggle-auto-save", "-", "file.move-file", "file.rename-file", "file.show-history", "-", "file.import-file", "*export", "*pandoc", "file.print", "-", "file.preferences", "-", "file.close-tab", "file.close-window", "-", "file.quit"]),
        ("menu.edit.edit", ["edit.undo", "edit.redo", "-", "edit.cut", "edit.copy", "edit.paste", "-", "edit.copy-as-rich", "edit.copy-as-html", "edit.paste-as-plaintext", "-", "edit.select-all", "-", "edit.duplicate", "edit.create-paragraph", "edit.delete-paragraph", "-", "edit.find", "edit.find-next", "edit.find-previous", "edit.replace", "-", "edit.find-in-folder", "-", "*lineEnding"]),
        ("menu.paragraph.title", ["paragraph.heading-1", "paragraph.heading-2", "paragraph.heading-3", "paragraph.heading-4", "paragraph.heading-5", "paragraph.heading-6", "-", "paragraph.upgrade-heading", "paragraph.degrade-heading", "-", "paragraph.table", "paragraph.code-fence", "paragraph.quote-block", "*alerts", "paragraph.math-formula", "paragraph.html-block", "-", "paragraph.order-list", "paragraph.bullet-list", "paragraph.task-list", "-", "paragraph.loose-list-item", "-", "paragraph.paragraph", "paragraph.horizontal-line", "paragraph.front-matter", "paragraph.table-of-contents"]),
        ("menu.format.format", ["format.strong", "format.emphasis", "format.underline", "-", "format.superscript", "format.subscript", "format.highlight", "-", "format.inline-code", "format.inline-math", "-", "format.strike", "format.hyperlink", "format.image", "-", "format.clear-format"]),
        ("menu.window.title", ["window.minimize", "window.toggle-always-on-top", "-", "window.zoomIn", "window.zoomOut", "window.resetZoom", "-", "window.toggle-full-screen"]),
        ("menu.theme.theme", ["*themes"]),
        ("menu.view.view", ["view.command-palette", "-", "view.read-only-mode", "view.source-code-mode", "view.typewriter-mode", "view.focus-mode", "-", "view.toggle-sidebar", "view.toggle-tabbar", "view.toggle-toc", "view.reload-images"]),
        ("menu.help.help", ["docs.user-guide", "docs.markdown-syntax", "help.changelog", "-", "help.report-bug", "help.view-source", "help.license", "-", "file.check-update", "help.about"]),
    ];

    public MenuItem CommandItem(string id)
    {
        var command = Commands[id];
        return Ui.MenuItem(Services[command.TextKey], command.Run, command.Icon, command.IsEnabled, command.IsChecked?.Invoke() == true, Services.Keybindings[id].Display);
    }

    public string NameOf(string id) => Commands.TryGetValue(id, out var command) ? Services[command.TextKey].Replace("&", "", StringComparison.Ordinal) : id;

    public IEnumerable<Control> MenuItems(string[] ids)
    {
        foreach (string id in ids)
        {
            switch (id)
            {
                case "-":
                    yield return new Separator { Style = (Style)FindResource(MenuItem.SeparatorStyleKey) };
                    break;
                case "*recent":
                    var recent = Ui.MenuItem(Services["menu.file.openRecent"]);
                    foreach (string path in Services.Recent.Items.Take(12)) recent.Items.Add(Ui.MenuItem(path, () => OpenPaths([path])));
                    if (recent.Items.Count > 0) recent.Items.Add(MenuItems(["-"]).First());
                    recent.Items.Add(CommandItem("file.quick-open-recent"));
                    recent.Items.Add(CommandItem("file.clear-recent"));
                    yield return recent;
                    break;
                case "*export":
                    var export = Ui.MenuItem(Services["menu.file.export"]);
                    export.Items.Add(CommandItem("file.export-file.html"));
                    export.Items.Add(CommandItem("file.export-file.pdf"));
                    export.Items.Add(CommandItem("file.export-file.image"));
                    export.Items.Add(MenuItems(["-"]).First());
                    foreach (var preset in Services.Presets.Items) export.Items.Add(Ui.MenuItem(preset.Name, () => Exporting.Run(this, ActiveTab!, preset), isEnabled: ActiveTab is { IsLoaded: true }));
                    export.Items.Add(CommandItem("file.manage-export-presets"));
                    yield return export;
                    break;
                case "*pandoc":
                    if (!Services.Preferences.Is("showPandocConvert")) break;
                    var pandoc = Ui.MenuItem(Services["menu.file.convertWithPandoc"], isEnabled: ActiveTab is { IsLoaded: true });
                    foreach (var format in Core.Export.Pandoc.Formats) pandoc.Items.Add(Ui.MenuItem(format.Label, () => Exporting.ToFormat(this, ActiveTab!, format)));
                    yield return pandoc;
                    break;
                case "*lineEnding":
                    var endings = Ui.MenuItem(Services["menu.edit.lineEnding"], isEnabled: ActiveTab is { IsLoaded: true });
                    endings.Items.Add(CommandItem("file.line-ending-crlf"));
                    endings.Items.Add(CommandItem("file.line-ending-lf"));
                    yield return endings;
                    break;
                case "*alerts":
                    if (!Services.Preferences.Is("githubAlerts")) break;
                    var alerts = Ui.MenuItem(Services["menu.paragraph.githubAlerts"], isEnabled: Commands["paragraph.quote-block"].IsEnabled);
                    foreach (string type in GitHubAlert.Types) alerts.Items.Add(CommandItem("paragraph.alert-" + type));
                    yield return alerts;
                    break;
                case "*themes":
                    var follow = Ui.MenuItem(Services["preferences.theme.followSystemTheme"], () => Services.Preferences.Toggle("followSystemTheme"), isChecked: Services.Preferences.Is("followSystemTheme"));
                    yield return follow;
                    var own = Ui.MenuItem(Services["revive.typoraThemes"]);
                    foreach (var (id2, name) in Services.Themes.All) own.Items.Add(Ui.MenuItem(name, () => SetTheme(id2), isChecked: Services.Theme.Id == id2));
                    if (own.Items.Count > 0) own.Items.Add(MenuItems(["-"]).First());
                    own.Items.Add(CommandItem("window.import-theme"));
                    own.Items.Add(CommandItem("window.open-theme-folder"));
                    yield return own;
                    foreach (var (key, ids2) in new[] { ("menu.theme.lightThemes", Theme.Light), ("menu.theme.darkThemes", Theme.Dark) })
                    {
                        yield return MenuItems(["-"]).First();
                        yield return Ui.MenuItem(Services[key], isEnabled: false);
                        foreach (string theme in ids2) yield return Ui.MenuItem(Services[Theme.Get(theme).TranslationKey], () => SetTheme(theme), isChecked: Services.Theme.Id == theme);
                    }
                    break;
                default:
                    yield return CommandItem(id);
                    break;
            }
        }
    }

    private MenuItem TopMenu((string Key, string[] Items) menu)
    {
        // The "&" of the original marks the access key, which is "_" here.
        var item = new MenuItem { Header = Services[menu.Key].Replace("&", "_", StringComparison.Ordinal) };
        item.Items.Add(new MenuItem());
        item.SubmenuOpened += (_, e) =>
        {
            if (e.OriginalSource != item) return;
            item.Items.Clear();
            foreach (var child in MenuItems(menu.Items)) item.Items.Add(child);
        };
        return item;
    }

    private void FillMenuBar()
    {
        _menuBar!.Items.Clear();
        foreach (var menu in s_menus) _menuBar.Items.Add(TopMenu(menu));
    }

    public void OpenMenu(FrameworkElement target)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
        foreach (var top in s_menus) menu.Items.Add(TopMenu(top));
        menu.Closed += (_, _) => FocusEditor();
        menu.IsOpen = true;
    }

    public void OpenTabMenu(DocumentTab tab)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Ui.MenuItem(Services["contextMenu.tabs.close"], () => CloseTab(tab), "close", gesture: Services.Keybindings["file.close-tab"].Display));
        menu.Items.Add(Ui.MenuItem(Services["contextMenu.tabs.closeOthers"], () => CloseTabs(t => t != tab), isEnabled: Tabs.Count > 1));
        menu.Items.Add(Ui.MenuItem(Services["contextMenu.tabs.closeSavedTabs"], () => CloseTabs(static t => !t.IsModified)));
        menu.Items.Add(Ui.MenuItem(Services["contextMenu.tabs.closeAllTabs"], () => CloseTabs(static _ => true)));
        menu.Items.Add(MenuItems(["-"]).First());
        bool hasFile = tab.Path is not null;
        menu.Items.Add(Ui.MenuItem(Services["contextMenu.tabs.rename"], () => Rename(tab), "edit"));
        menu.Items.Add(Ui.MenuItem(Services["contextMenu.tabs.copyPath"], () => ClipboardTools.SetText(tab.Path!), "copy", hasFile));
        menu.Items.Add(Ui.MenuItem(Services["contextMenu.tabs.showInFolder"], () => ShowInExplorer(tab.Path!), "external", hasFile));
        menu.Items.Add(Ui.MenuItem(Services["contextMenu.tabs.showInSideBar"], () => _sideBar.Reveal(tab.Path, force: true), "reveal", hasFile));
        menu.IsOpen = true;
    }

    private void OpenEditorMenu(DocumentTab tab, Point point)
    {
        var view = tab.View!;
        var menu = new ContextMenu();
        var target = view.TargetAt(point);
        var (offset, _) = view.HitTest(point);
        foreach (var item in Services.Spelling.MenuItems(this, view, offset)) menu.Items.Add(item);
        if (target?.Run.Node?.Url is { Length: > 0 } url && target.Run.Style.HasFlag(InlineStyle.Link))
        {
            menu.Items.Add(Ui.MenuItem(Services["revive.openLink"], () => OpenLink(url), "external"));
            menu.Items.Add(Ui.MenuItem(Services["readingMode.copyLink"], () => ClipboardTools.SetText(url), "copy"));
            menu.Items.Add(MenuItems(["-"]).First());
        }
        if (target is { Run.Object: InlineObject.Image })
        {
            foreach (var item in ImageTools.MenuItems(this, tab, target)) menu.Items.Add(item);
            menu.Items.Add(MenuItems(["-"]).First());
        }
        if (!tab.IsReadOnly && view.Session.TablePosition is not null && !view.Session.SourceMode)
        {
            menu.Items.Add(TableTools.Menu(this, view));
            menu.Items.Add(MenuItems(["-"]).First());
        }
        foreach (var item in MenuItems(["edit.cut", "edit.copy", "edit.paste", "-", "edit.copy-as-rich", "edit.copy-as-html", "edit.paste-as-plaintext"])) menu.Items.Add(item);
        if (!tab.IsReadOnly && !view.Session.SourceMode)
        {
            menu.Items.Add(MenuItems(["-"]).First());
            menu.Items.Add(Ui.MenuItem(Services["contextMenu.insertParagraphBefore"], () => view.Execute(static s => s.NewParagraph(before: true))));
            menu.Items.Add(Ui.MenuItem(Services["contextMenu.insertParagraphAfter"], () => view.Execute(static s => s.NewParagraph())));
        }
        menu.Closed += (_, _) => FocusEditor();
        menu.IsOpen = true;
    }

    // ---- Shortcuts ---------------------------------------------------------------------------------------------

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint code, uint type);

    [DllImport("user32.dll")]
    private static extern int ToUnicode(uint virtualKey, uint scanCode, byte[] state, [Out] char[] buffer, int size, uint flags);

    /// <summary>The name of a key in the notation of the settings, on the keyboard layout that is active.</summary>
    public static string? KeyName(Key key) => key switch
    {
        >= Key.A and <= Key.Z => key.ToString(),
        >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => ((int)key - (int)Key.NumPad0).ToString(),
        >= Key.F1 and <= Key.F24 => key.ToString(),
        Key.Add => "Plus", Key.Subtract => "-", Key.Multiply => "*", Key.Divide => "/", Key.Decimal => ".",
        Key.PageUp => "PageUp", Key.PageDown => "PageDown", Key.Enter => "Enter", Key.Back => "Backspace",
        Key.Tab or Key.Space or Key.Escape or Key.Home or Key.End or Key.Insert or Key.Delete or Key.Up or Key.Down or Key.Left or Key.Right => key.ToString(),
        _ => (char)(MapVirtualKeyW((uint)KeyInterop.VirtualKeyFromKey(key), 2) & 0x7FFF) is > ' ' and var c ? c == '+' ? "Plus" : char.ToUpperInvariant(c).ToString() : null,
    };

    public static Shortcut? ShortcutOf(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.ImeProcessed or Key.DeadCharProcessed or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.None) return null;
        return ShortcutOf(key, Keyboard.Modifiers) is { IsEmpty: false } shortcut ? shortcut : null;
    }

    public static Shortcut ShortcutOf(Key key, ModifierKeys pressed)
    {
        if (KeyName(key) is not { } name) return default;
        var modifiers = KeyModifiers.None;
        if (pressed.HasFlag(ModifierKeys.Control)) modifiers |= KeyModifiers.Ctrl;
        if (pressed.HasFlag(ModifierKeys.Alt)) modifiers |= KeyModifiers.Alt;
        if (pressed.HasFlag(ModifierKeys.Shift)) modifiers |= KeyModifiers.Shift;
        if (pressed.HasFlag(ModifierKeys.Windows)) modifiers |= KeyModifiers.Win;
        // "Ctrl++" is typed with Shift on most layouts, and without on the numeric pad.
        if (name == "=" && modifiers.HasFlag(KeyModifiers.Ctrl)) name = "Plus";
        if (name == "Plus") modifiers &= ~KeyModifiers.Shift;
        return new Shortcut(modifiers, name);
    }

    /// <summary>AltGr is Ctrl+Alt to Windows, but the user wants the character on the key.</summary>
    private static bool TypesCharacter(KeyEventArgs e)
    {
        if (Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Alt) || !Keyboard.IsKeyDown(Key.RightAlt)) return false;
        var state = new byte[256];
        state[0x11] = state[0x12] = 0x80;
        uint key = (uint)KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key);
        return ToUnicode(key, MapVirtualKeyW(key, 0), state, new char[8], 8, 4) != 0;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || _palette.IsOpen || TypesCharacter(e)) return;
        if (e.Key == Key.Escape && ActiveTab?.Pane?.Tools.CloseAll() == true)
        {
            e.Handled = true;
            return;
        }
        if (ShortcutOf(e) is not { } shortcut || Services.Keybindings.CommandFor(shortcut) is not { } id || !Commands.TryGetValue(id, out var command)) return;
        // Text boxes have their own clipboard and undo.
        if (Keyboard.FocusedElement is TextBoxBase && id is ("edit.cut" or "edit.copy" or "edit.paste" or "edit.undo" or "edit.redo" or "edit.select-all" or "edit.paste-as-plaintext")) return;
        // A character without modifiers is text, whatever was assigned to it.
        if (shortcut.Modifiers is (KeyModifiers.None or KeyModifiers.Shift) && shortcut.Key.Length == 1) return;
        e.Handled = true;
        if (command.IsEnabled) command.Run();
    }
}
