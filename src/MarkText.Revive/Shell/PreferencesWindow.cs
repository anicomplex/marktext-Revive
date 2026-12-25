using System.Diagnostics;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using MarkText.Revive.Core.Export;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Core.Settings;
using MarkText.Revive.Editor;
using Microsoft.Win32;

namespace MarkText.Revive.Shell;

/// <summary>All settings, in the categories of the original. A change takes effect at once.</summary>
internal sealed class PreferencesWindow : Window
{
    private sealed record Category(string Id, Form Form);

    private static readonly string[] s_mermaidThemes = ["default", "forest", "neutral", "base", "dark"];
    private static PreferencesWindow? s_open;

    private readonly AppServices _services;
    private readonly ListBox _categories = new() { Width = 190, Padding = new Thickness(8), Tag = new CornerRadius(5) };
    private readonly ScrollViewer _host = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox _search = new() { Margin = new Thickness(12, 14, 12, 6) };
    private readonly List<Category> _pages = [];

    private PreferencesWindow(MainWindow owner)
    {
        _services = owner.Services;
        Title = T("title");
        (Width, Height, MinWidth, MinHeight) = (920, 680, 640, 420);
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Ui.Prepare(this, _services);
        this.Style(BackgroundProperty, "editorBgColor");
        Content = new DockPanel().Add(new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = new DockPanel().Add(_search.Docked(Dock.Top), _categories) }.Style(Border.BorderBrushProperty, "line").Style(Border.BackgroundProperty, "sideBarBgColor").Docked(Dock.Left), _host);
        _search.Tag = T("search.placeholder");
        _search.TextChanged += (_, _) => Filter();
        _categories.SelectionChanged += (_, _) =>
        {
            if (_categories.SelectedIndex < 0) return;
            _host.Content = _pages[_categories.SelectedIndex].Form.Panel;
            _host.ScrollToTop();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.OriginalSource is TextBox { IsReadOnly: true }) return;
            e.Handled = true;
            Close();
        };
        // A box that still has the focus keeps what was typed until it loses it.
        Closing += (_, _) => Keyboard.ClearFocus();
        Closed += (_, _) =>
        {
            s_open = null;
            _services.LanguageChanged -= Rebuild;
            owner.Activate();
        };
        _services.LanguageChanged += Rebuild;
        Build();
    }

    public static void Open(MainWindow window, string? category = null)
    {
        s_open ??= new PreferencesWindow(window);
        s_open.Show();
        s_open.Activate();
        if (category is not null) s_open._categories.SelectedIndex = s_open._pages.FindIndex(p => p.Id == category);
    }

    private Preferences P => _services.Preferences;
    private string T(string key) => _services["preferences." + key];

    private void Rebuild() => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
    {
        int at = _categories.SelectedIndex;
        Title = T("title");
        Build();
        _categories.SelectedIndex = at;
    });

    private void Build()
    {
        _pages.Clear();
        _categories.Items.Clear();
        foreach (var (id, build) in ((string, Action<Form>)[])[("general", General), ("appearance", Appearance), ("editor", Editing), ("files", Files), ("markdown", MarkdownPage), ("images", Images), ("keybindings", Shortcuts)])
        {
            var form = new Form();
            form.Panel.Margin = new Thickness(28, 12, 28, 28);
            build(form);
            _pages.Add(new Category(id, form));
            _categories.Items.Add(new ListBoxItem { Content = new TextBlock { Text = T("categories." + id), FontSize = 13, Margin = new Thickness(10, 7, 10, 7) }, Style = (Style)FindResource("Row") });
        }
        _categories.SelectedIndex = 0;
    }

    /// <summary>Shows the rows of all categories that contain the text.</summary>
    private void Filter()
    {
        string text = _search.Text.Trim();
        int first = -1;
        for (int i = 0; i < _pages.Count; i++)
        {
            int found = 0;
            FrameworkElement? title = null;
            int below = 0;
            foreach (FrameworkElement row in _pages[i].Form.Panel.Children)
            {
                if (row is TextBlock block)
                {
                    if (title is not null) title.Visibility = below > 0 ? Visibility.Visible : Visibility.Collapsed;
                    if (block.FontWeight == FontWeights.SemiBold) (title, below) = (block, 0);
                    else block.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                    continue;
                }
                bool matches = text.Length == 0 || TextOf(row).Contains(text, StringComparison.CurrentCultureIgnoreCase);
                row.Visibility = matches ? Visibility.Visible : Visibility.Collapsed;
                if (!matches) continue;
                found++;
                below++;
            }
            if (title is not null) title.Visibility = below > 0 ? Visibility.Visible : Visibility.Collapsed;
            ((ListBoxItem)_categories.Items[i]).Visibility = found > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (found > 0 && first < 0) first = i;
        }
        if (first >= 0 && (_categories.SelectedIndex < 0 || ((ListBoxItem)_categories.Items[_categories.SelectedIndex]).Visibility != Visibility.Visible)) _categories.SelectedIndex = first;

        static string TextOf(DependencyObject element) => element is TextBlock block ? block.Text : string.Join(' ', LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>().Select(TextOf));
    }

    // ---- Rows of preferences -----------------------------------------------------------------------------------

    private void Switch(Form form, string key, string label, string? notes = null) => form.Row(T(label), form.Switch(P.Is(key), value => P.Set(key, value)), notes is null ? null : T(notes));

    private void Choice(Form form, string key, string label, (string, string)[] options, string? notes = null) =>
        form.Row(T(label), form.Choice(options, P.String(key), value => P.Set(key, value)), notes is null ? null : T(notes));

    private void Number(Form form, string key, string label, double least, double most, string? notes = null) =>
        form.Row(T(label), form.Number(P.Number(key), least, most, value => P.Set(key, value)), notes is null ? null : T(notes));

    private void General(Form form)
    {
        form.Title(T("general.language.title"));
        form.Row(T("general.language.label"), form.Choice([.. Localization.Languages.Select(static l => (l.Name, l.Code))], _services.Texts.Language, value => P.Set("language", value)));

        form.Title(T("general.openingMode"));
        form.Row(_services["readingMode.defaultMode"], form.Choice([(_services["readingMode.edit"], "edit"), (_services["readingMode.read"], "read")], P.String("defaultOpenMode"), value => P.Set("defaultOpenMode", value)), _services["readingMode.defaultNote"]);
        Switch(form, "openFilesInNewWindow", "general.window.openFilesInNewWindow", "general.window.openFilesInNewWindowNote");
        Switch(form, "openFolderInNewWindow", "general.window.openFoldersInNewWindow", "general.window.openFoldersInNewWindowNote");

        form.Title(T("general.startup.title"));
        var folder = FolderBox(form, "defaultDirectoryToOpen");
        FrameworkElement? folderRow = null;
        form.Row(T("general.startup.action"), form.Choice(
            [(T("general.startup.restoreAll"), "restoreAll"), (T("general.startup.restoreLastWindow"), "restoreLastWindow"), (T("general.startup.openLastFolder"), "openLastFolder"), (T("general.startup.openDefaultDirectory"), "folder"), (T("general.startup.openBlankPage"), "blank")],
            P.String("startUpAction"), value =>
            {
                P.Set("startUpAction", value);
                folderRow!.Visibility = value == "folder" ? Visibility.Visible : Visibility.Collapsed;
            }));
        folderRow = form.Row(T("general.startup.selectFolder"), folder);
        folderRow.Visibility = P.String("startUpAction") == "folder" ? Visibility.Visible : Visibility.Collapsed;
        Switch(form, "restoreLayoutState", "general.startup.restoreLayoutState", "general.startup.restoreLayoutStateNote");
        Switch(form, "restoreEditors", "general.startup.restoreEditors", "general.startup.restoreEditorsNote");
        Switch(form, "restoreViewState", "general.startup.restoreViewState", "general.startup.restoreViewStateNote");

        form.Title(T("general.sidebar.title"));
        Choice(form, "tocPosition", "general.sidebar.tocPosition", [(T("general.sidebar.tocLeft"), "left"), (T("general.sidebar.tocRight"), "right")]);
        Switch(form, "wordWrapInToc", "general.sidebar.wrapTextInToc");
        Switch(form, "openedFilesInSidebar", "general.sidebar.showOpenedFiles");
        Switch(form, "autoRevealInSidebar", "general.sidebar.autoReveal");
        Switch(form, "openFilesInPreviewMode", "general.sidebar.openFilesInPreviewMode");
        Choice(form, "fileSortBy", "general.sidebar.fileSortBy.title", [(T("general.sidebar.fileSortBy.creationTime"), "created"), (T("general.sidebar.fileSortBy.modificationTime"), "modified"), (T("general.sidebar.fileSortBy.filename"), "title")]);
        Choice(form, "fileSortOrder", "general.sidebar.fileSortOrder.title", [($"{T("general.sidebar.fileSortOrder.aToZ")} / {T("general.sidebar.fileSortOrder.oldestFirst")}", "asc"), ($"{T("general.sidebar.fileSortOrder.zToA")} / {T("general.sidebar.fileSortOrder.newestFirst")}", "desc")]);
        var patterns = new TextBox { Width = 220, MinHeight = 66, AcceptsReturn = true, VerticalContentAlignment = VerticalAlignment.Top, Text = string.Join('\n', P.List("treePathExcludePatterns")) };
        patterns.LostKeyboardFocus += (_, _) => P.Set("treePathExcludePatterns", patterns.Text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        form.Row(T("general.sidebar.excludePatterns"), patterns, T("general.sidebar.patternExample"));
    }

    private void Appearance(Form form)
    {
        form.Title(T("theme.title"));
        FrameworkElement? single = null, light = null, dark = null;
        form.Row(T("theme.followSystemTheme"), form.Switch(P.Is("followSystemTheme"), value =>
        {
            P.Set("followSystemTheme", value);
            Update();
        }), T("theme.followSystemNote"));
        single = form.Row(T("theme.title"), Themes("theme", [.. Theme.Light, .. Theme.Dark]));
        light = form.Row(T("theme.lightModeTheme"), Themes("lightModeTheme", [.. Theme.Light, .. Theme.Dark]));
        dark = form.Row(T("theme.darkModeTheme"), Themes("darkModeTheme", [.. Theme.Dark, .. Theme.Light]));
        Update();
        form.Row(_services["revive.typoraThemes"], Ui.Button(_services["revive.openThemeFolder"], () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_services.Themes.Create()) { UseShellExecute = true })?.Dispose()), _services["revive.typoraThemesNote"]);
        var css = new TextBox { Width = 320, Height = 88, AcceptsReturn = true, AcceptsTab = true, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = Editor.Fonts.Family(P.String("codeFontFamily"), "DejaVu Sans Mono", isCode: true), FontSize = 12, Text = P.String("customCss") };
        css.LostKeyboardFocus += (_, _) => P.Set("customCss", css.Text);
        form.Row(T("theme.customCss"), css, _services["revive.customCssNote"]);

        form.Title(T("general.window.title"));
        if (Backdrop.IsSupported) form.Row(_services["revive.mica"], form.Switch(P.Is("mica"), value => P.Set("mica", value)), _services["revive.micaNote"]);
        Choice(form, "titleBarStyle", "general.window.titleBarStyle.title", [(T("general.window.titleBarStyle.custom"), "custom"), (T("general.window.titleBarStyle.native"), "native")], "general.window.requiresRestart");
        form.Row(_services["revive.titleBarPath"], form.Choice([(_services["revive.titleBarPathFull"], "full"), (_services["revive.titleBarPathName"], "name"), (_services["revive.titleBarPathAuto"], "auto")], P.String("titleBarPath"), value => P.Set("titleBarPath", value)), _services["revive.titleBarPathNote"]);
        form.Row(T("general.window.zoom"), form.Choice([.. Enumerable.Range(4, 13).Select(static i => ((i * 12.5).ToString("0.#", CultureInfo.CurrentCulture) + "%", i / 8.0))], Math.Round(P.Number("zoom") * 8) / 8, value => P.Set("zoom", value)));
        Switch(form, "hideScrollbar", "general.window.hideScrollbars");
        form.Row(T("general.window.smoothScrolling"), form.Switch(P.Is("smoothScrolling"), value => P.Set("smoothScrolling", value)));

        form.Title(T("editor.textEditor.title"));
        form.Row(T("editor.textEditor.fontFamily"), form.Font(P.String("editorFontFamily"), "Open Sans", value => P.Set("editorFontFamily", value)));
        Number(form, "fontSize", "editor.textEditor.fontSize", 12, 32);
        Number(form, "lineHeight", "editor.textEditor.lineHeight", 1.2, 2);
        form.Row(T("editor.textEditor.codeFontFamily"), form.Font(P.String("codeFontFamily"), "DejaVu Sans Mono", value => P.Set("codeFontFamily", value)), T("editor.textEditor.codeFontFamilyNotes"));
        Number(form, "codeFontSize", "editor.codeBlock.fontSize", 12, 28);
        form.Row(T("editor.textEditor.maxWidth"), form.Text(P.String("editorLineWidth"), value => P.Set("editorLineWidth", value.Trim()), 110, static text => System.Text.RegularExpressions.Regex.IsMatch(text.Trim(), @"^(?:$|[0-9]+(?:\.[0-9]+)?(?:ch|px|%)$)")), T("editor.textEditor.maxWidthNotes"));

        ComboBox Themes(string key, string[] ids) => form.Choice([.. ids.Select(id => (_services[Theme.Get(id).TranslationKey], id)), .. _services.Themes.All.Select(static t => ($"Typora: {t.Name}", t.Id))], P.String(key), value => P.Set(key, value));

        void Update()
        {
            bool follows = P.Is("followSystemTheme");
            single!.Visibility = follows ? Visibility.Collapsed : Visibility.Visible;
            light!.Visibility = dark!.Visibility = follows ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void Editing(Form form)
    {
        form.Title(T("editor.writingBehavior.title"));
        Switch(form, "autoPairBracket", "editor.writingBehavior.autoCloseBrackets");
        Switch(form, "autoPairMarkdownSyntax", "editor.writingBehavior.autoCompleteMarkdown", "explanations.markdownPairs");
        Switch(form, "autoPairQuote", "editor.writingBehavior.autoCloseQuotes");
        form.Row(_services["revive.smartPunctuation"], form.Switch(P.Is("smartPunctuation"), value => P.Set("smartPunctuation", value)), _services["revive.smartPunctuationNote"]);
        Switch(form, "autoCheck", "editor.misc.autoCheck", "explanations.taskCascade");
        form.Row(T("editor.fileRepresentation.tabWidth"), form.Choice([.. Enumerable.Range(1, 4).Select(static i => (i.ToString(CultureInfo.CurrentCulture), i))], P.Int("tabSize"), value => P.Set("tabSize", value)));

        form.Title(T("editor.codeBlock.title"));
        Switch(form, "codeBlockLineNumbers", "editor.codeBlock.showLineNumbers");
        Switch(form, "wrapCodeBlocks", "editor.misc.wrapCodeBlocks");
        Switch(form, "trimUnnecessaryCodeBlockEmptyLines", "editor.codeBlock.removeEmptyLines");
        Switch(form, "sourceCodeLineNumbers", "editor.misc.sourceCodeLineNumbers");

        form.Title(T("editor.misc.title"));
        Choice(form, "textDirection", "editor.misc.textDirection.title", [(T("editor.misc.textDirection.ltr"), "ltr"), (T("editor.misc.textDirection.rtl"), "rtl")]);
        Switch(form, "hideQuickInsertHint", "editor.misc.hideQuickInsertHint");
        Switch(form, "hideLinkPopup", "editor.misc.hideLinkPopup");

        form.Title(T("spellchecker.title"));
        Switch(form, "spellcheckerEnabled", "spellchecker.enableSpellChecking");
        Switch(form, "spellcheckerNoUnderline", "spellchecker.hideMarksForErrors");
        var languages = _services.Spelling.Languages().Append(P.String("spellcheckerLanguage")).Where(static l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order();
        Choice(form, "spellcheckerLanguage", "spellchecker.defaultLanguage", [.. languages.Select(static l => (SpellChecker.NameOf(l), l))]);
    }

    private void Files(Form form)
    {
        form.Title(T("general.autoSave.title"));
        Switch(form, "autoSave", "general.autoSave.description");
        form.Row(T("general.autoSave.delayDescription"), form.Choice([.. ((double[])[1, 2, 3, 5, 10, 30, 60]).Append(P.Int("autoSaveDelay") / 1000.0).Distinct().Order().Select(static s => ($"{s:0.#} s", (int)(s * 1000)))], P.Int("autoSaveDelay"), value => P.Set("autoSaveDelay", value)));

        form.Title(T("editor.fileRepresentation.title"));
        Choice(form, "endOfLine", "editor.fileRepresentation.lineSeparator", [(T("editor.fileRepresentation.endOfLine.default"), "default"), (T("editor.fileRepresentation.endOfLine.crlf"), "crlf"), (T("editor.fileRepresentation.endOfLine.lf"), "lf")], "explanations.lineEndings");
        Choice(form, "defaultEncoding", "editor.fileRepresentation.defaultEncoding", [.. Encodings.All.Select(static e => (e.Name, e.Id))]);
        Switch(form, "autoGuessEncoding", "editor.fileRepresentation.autoDetectEncoding");
        Switch(form, "autoNormalizeLineEndings", "editor.misc.autoNormalizeLineEndings");
        form.Row(T("editor.fileRepresentation.trailingNewlines.title"), form.Choice(
            [(T("editor.fileRepresentation.trailingNewlines.trimAll"), 0), (T("editor.fileRepresentation.trailingNewlines.ensureOne"), 1), (T("editor.fileRepresentation.trailingNewlines.preserve"), 2), (T("editor.fileRepresentation.trailingNewlines.doNothing"), 3)], P.Int("trimTrailingNewline"), value => P.Set("trimTrailingNewline", value)));

        HistoryPart(form);
    }

    private void HistoryPart(Form form)
    {
        form.Title(_services["revive.historyTitle"], _services["revive.historyNote"]);
        form.Row(_services["revive.historyKeep"], form.Switch(P.Is("history"), value => P.Set("history", value)));
        (string, int)[] ages = [(_services.Texts.Format("revive.days", ("count", "30")), 30), (_services.Texts.Format("revive.days", ("count", "90")), 90), (_services.Texts.Format("revive.days", ("count", "365")), 365), (_services["revive.unlimited"], 0)];
        form.Row(_services["revive.historyDays"], form.Choice(ages, P.Int("historyDays"), value => P.Set("historyDays", value)));
        form.Row(_services["revive.historySize"], form.Choice([("100 MB", 100), ("500 MB", 500), ("2 GB", 2048)], P.Int("historyMegabytes"), value => P.Set("historyMegabytes", value)));
        var size = Ui.Text("", 12, "editorColor60");
        size.Margin = new Thickness(0, 0, 12, 0);
        size.VerticalAlignment = VerticalAlignment.Center;
        var clear = Ui.Button(_services["revive.historyClear"], async () =>
        {
            if (Dialogs.Ask(this, _services["revive.historyTitle"], _services["revive.historyClearQuestion"], null, [_services["revive.historyClear"], _services["common.cancel"]], 1, "warning") != 0) return;
            await _services.History.Enqueue(_services.History.Clear);
            Measure();
        });
        form.Row(_services["revive.historyUsed"], new StackPanel { Orientation = Orientation.Horizontal }.Add(size, clear));
        Measure();

        async void Measure() => size.Text = (await _services.History.Ask(_services.History.Size, 0) / 1048576.0).ToString("0.0", CultureInfo.CurrentCulture) + " MB";
    }

    private void MarkdownPage(Form form)
    {
        form.Title(T("markdown.lists.title"));
        Switch(form, "preferLooseListItem", "markdown.lists.preferLooseListItem");
        Choice(form, "bulletListMarker", "markdown.lists.bulletListMarker", [("-", "-"), ("*", "*"), ("+", "+")]);
        Choice(form, "orderListDelimiter", "markdown.lists.orderListDelimiter", [(".", "."), (")", ")")]);
        Choice(form, "listIndentation", "markdown.lists.listIndentation.title",
            [(T("markdown.lists.listIndentation.dfm"), "dfm"), (T("markdown.lists.listIndentation.tab"), "tab"), (T("markdown.lists.listIndentation.oneSpace"), "1"), (T("markdown.lists.listIndentation.twoSpaces"), "2"), (T("markdown.lists.listIndentation.threeSpaces"), "3"), (T("markdown.lists.listIndentation.fourSpaces"), "4")]);

        form.Title(T("markdown.extensions.title"));
        Choice(form, "frontmatterType", "markdown.extensions.frontmatterType.title", [("YAML (---)", "-"), ("TOML (+++)", "+"), (T("markdown.extensions.frontmatterType.jsonSemicolon"), ";"), (T("markdown.extensions.frontmatterType.jsonBrace"), "{")]);
        foreach (string key in (string[])["superSubScript", "footnote", "texMathDollars", "texMathGfm", "texMathSingleBackslash", "texMathDoubleBackslash", "fancyLists", "highlightSyntax", "inlineDiff", "githubAlerts", "multilineBlockquote"]) Switch(form, key, "markdown.extensions." + key);

        form.Title(T("markdown.compatibility.title"));
        Switch(form, "isHtmlEnabled", "markdown.compatibility.enableHtml");
        Switch(form, "softNewlineAsSpace", "markdown.compatibility.softNewlineAsSpace");

        form.Title(T("markdown.diagrams.title"));
        (string, string)[] themes = [.. s_mermaidThemes.Select(static t => (t, t))];
        Choice(form, "sequenceTheme", "markdown.diagrams.sequenceTheme.title", [(T("markdown.diagrams.sequenceTheme.handDrawn"), "hand"), (T("markdown.diagrams.sequenceTheme.simple"), "simple")]);
        Choice(form, "mermaidLightTheme", "markdown.diagrams.mermaidLightTheme.title", themes);
        Choice(form, "mermaidDarkTheme", "markdown.diagrams.mermaidDarkTheme.title", themes);
        form.Row(T("markdown.diagrams.plantumlServer.title"), form.Text(P.String("plantumlServer"), value => P.Set("plantumlServer", value), 280, static text => Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"), _services["revive.plantUmlNote"]);

        form.Title(T("markdown.misc.title"));
        Choice(form, "preferHeadingStyle", "markdown.misc.preferHeadingStyle.title", [(T("markdown.misc.preferHeadingStyle.atx"), "atx"), (T("markdown.misc.preferHeadingStyle.setext"), "setext")]);
    }

    private void Images(Form form)
    {
        form.Title(T("image.title"));
        Choice(form, "imageInsertAction", "image.defaultBehavior", [(T("image.actions.upload"), "upload"), (T("image.actions.folder"), "folder"), (T("image.actions.path"), "path")]);
        form.Row(_services["revive.loadRemoteImages"], form.Switch(P.Is("loadRemoteImages"), value => P.Set("loadRemoteImages", value)), _services["revive.loadRemoteImagesNote"]);

        form.Title(T("image.folderSetting.title"));
        form.Row(T("image.folderSetting.globalFolder"), FolderBox(form, "imageFolderPath", ImageTools.GlobalFolder(_services)));
        Switch(form, "imagePreferRelativeDirectory", "image.folderSetting.preferRelative");
        Choice(form, "imageRelativeDirectoryBase", "image.folderSetting.relativeCopyLocation", [(T("image.folderSetting.copyRelativeToFile"), "file"), (T("image.folderSetting.copyRelativeToFolder"), "folder")]);
        form.Row(T("image.folderSetting.relativeFolderName"), form.Text(P.String("imageRelativeDirectoryName"), value => P.Set("imageRelativeDirectoryName", value)), T("image.folderSetting.filenameNote"));

        form.Title(T("image.uploader.title"));
        FrameworkElement? script = null;
        form.Row(T("image.uploader.title"), form.Choice([(T("image.uploader.services.picgo"), "picgo"), (T("image.uploader.services.cliScript"), "cliScript")], P.String("currentUploader"), value =>
        {
            P.Set("currentUploader", value);
            script!.Visibility = value == "cliScript" ? Visibility.Visible : Visibility.Collapsed;
        }));
        script = form.Row(T("image.uploader.scriptPath"), form.Text(P.String("cliScript"), value => P.Set("cliScript", value.Trim()), 280, static path => path.Trim().Length == 0 || File.Exists(path.Trim())), T("image.uploader.invalidScript"));
        script.Visibility = P.String("currentUploader") == "cliScript" ? Visibility.Visible : Visibility.Collapsed;

        form.Title(T("general.pandoc.title"));
        string? found = Pandoc.Find();
        form.Row(T("general.pandoc.description"), form.Switch(P.Is("showPandocConvert"), value => P.Set("showPandocConvert", value)), $"{T("general.pandoc.detailedDescription")}\n{(found is null ? T("general.pandoc.notFound") : _services.Texts.Format("preferences.general.pandoc.found", ("path", found)))}");
    }

    private FrameworkElement FolderBox(Form form, string key, string? shown = null)
    {
        var box = form.Text(shown ?? P.String(key), value => P.Set(key, value.Trim()), 230, static path => path.Trim().Length == 0 || Path.IsPathFullyQualified(path.Trim()));
        var choose = Ui.IconButton("folder-open", T("image.folderSetting.open"), () =>
        {
            var dialog = new OpenFolderDialog { InitialDirectory = Directory.Exists(box.Text) ? box.Text : "" };
            if (dialog.ShowDialog(this) != true) return;
            box.Text = dialog.FolderName;
            P.Set(key, dialog.FolderName);
        });
        return new StackPanel { Orientation = Orientation.Horizontal }.Add(box, choose);
    }

    // ---- Shortcuts ---------------------------------------------------------------------------------------------

    private void Shortcuts(Form form)
    {
        form.Title(T("keybindings.title"), T("keybindings.description"));
        var reset = Ui.Button(T("keybindings.restoreDefaults"), () =>
        {
            _services.Keybindings.Reset();
            Rebuild();
        });
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        form.Panel.Children.Add(new Border { Child = reset, Margin = new Thickness(0, 4, 0, 8) });
        if (Owner is not MainWindow window) return;
        var boxes = new List<(string Command, TextBox Box)>();
        foreach (string id in Keybindings.Commands)
        {
            if (!window.Commands.ContainsKey(id)) continue;
            string name = window.NameOf(id);
            var box = new TextBox { Width = 190, IsReadOnly = true, Text = Shown(id), ToolTip = T("keybindings.recorder.placeholder") };
            box.PreviewKeyDown += (_, e) => Record(e, id, box);
            boxes.Add((id, box));
            form.Row(name, box);
        }

        string Shown(string id) => _services.Keybindings[id] is { IsEmpty: false } shortcut ? shortcut.Display : T("keybindings.unbound");

        void Record(KeyEventArgs e, string id, TextBox box)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.Tab && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift) return;
            e.Handled = true;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
            if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
            {
                _host.Focus();
                return;
            }
            var shortcut = key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None ? default : MainWindow.ShortcutOf(key, Keyboard.Modifiers);
            if (!shortcut.IsEmpty)
            {
                // A key that types something cannot start a command.
                if ((shortcut.Modifiers & ~KeyModifiers.Shift) == 0 && !(key is >= Key.F1 and <= Key.F24)) return;
                if (_services.Keybindings.CommandFor(shortcut) is { } other && other != id)
                {
                    string text = _services.Texts.Format("preferences.keybindings.shortcutInUseMessage", ("accelerator", shortcut.Display), ("commands", window.NameOf(other)));
                    if (Dialogs.Ask(this, T("keybindings.shortcutInUse"), text, null, [_services["common.cancel"], T("keybindings.viewConflict").Replace("{name}", window.NameOf(other), StringComparison.Ordinal)], icon: "warning") == 1) boxes.Find(b => b.Command == other).Box?.BringIntoView();
                    return;
                }
            }
            _services.Keybindings.Set(id, shortcut);
            box.Text = Shown(id);
        }
    }
}
