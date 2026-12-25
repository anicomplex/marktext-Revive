using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Windows.Controls;
using MarkText.Revive.Core.Diagrams;
using MarkText.Revive.Core.Export;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Editor;
using MarkText.Revive.Printing;
using Microsoft.Win32;

namespace MarkText.Revive.Shell;

/// <summary>Everything that turns a document into something else: HTML, PDF, pictures, paper and the formats of Pandoc.</summary>
internal static class Exporting
{
    private static string TitleOf(DocumentTab tab)
    {
        // The first heading says more about a document than the name of its file.
        var session = tab.Session!;
        return session.Markdown.Outline().Find(static h => h.Level == 1)?.Text is { Length: > 0 } heading ? heading : Path.GetFileNameWithoutExtension(tab.Title);
    }

    private static string? AskPath(MainWindow window, DocumentTab tab, string label, string extension)
    {
        var dialog = new SaveFileDialog
        {
            Title = window.Services["menu.file.export"], Filter = $"{label}|*{extension}", DefaultExt = extension, AddExtension = true,
            FileName = Path.GetFileNameWithoutExtension(tab.Title) + extension, InitialDirectory = tab.Folder ?? "",
        };
        if (dialog.ShowDialog(window) != true) return null;
        if (!string.Equals(dialog.FileName, tab.Path, StringComparison.OrdinalIgnoreCase)) return dialog.FileName;
        window.Notify(window.Services["readingMode.exportSource"], isError: true);
        return null;
    }

    private static void Report(MainWindow window, string path, bool linksMedia = false, string after = "")
    {
        if (after == "open") window.Start(path);
        else if (after == "folder") window.ShowInExplorer(path);
        string text = window.Services.Texts.Format(linksMedia ? "store.editor.exportLinkedMediaMessage" : "store.editor.exportSuccessMessage", ("name", Path.GetFileName(path)));
        window.Notify(text, false, (window.Services["revive.openFile"], () => window.Start(path)), (window.Services["contextMenu.tabs.showInFolder"], () => window.ShowInExplorer(path)));
    }

    private static void Fail(MainWindow window, string type, Exception error) => window.Notify($"{window.Services.Texts.Format("editor.export.failed", ("type", type))}: {error.Message}", isError: true);

    private static bool IsExportError(Exception e) => e is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or OutOfMemoryException;

    // ---- One click ---------------------------------------------------------------------------------------------

    public static string LabelOf(AppServices services, ExportFormat format) => format switch { ExportFormat.Html => "HTML", ExportFormat.Pdf => "PDF", _ => services["revive.image"] };

    /// <summary>Exports with settings that were saved. Only a file that the same preset has written is replaced without a question.</summary>
    public static async void Run(MainWindow window, DocumentTab tab, ExportPreset preset)
    {
        var services = window.Services;
        string? path = preset.PathFor(tab.Path);
        if (path is not null && !preset.HasWritten(path) && File.Exists(path)
            && Dialogs.Ask(window, preset.Name, services.Texts.Format("revive.replaceFile", ("name", Path.GetFileName(path))), path, [services["revive.replace"], services["common.cancel"]], 1, "warning") != 0) return;
        if (await ExportAsync(window, tab, preset.Format, preset.Settings, path) is not { } written || preset.Settings.Folder.Length == 0) return;
        preset.Remember(written);
        try { services.Presets.Save(); }
        catch (Exception e) when (IsExportError(e)) { }
    }

    /// <summary>Writes the document into a file and says so. Without a path it asks for one. Returns the first file, or null when there is none.</summary>
    public static async Task<string?> ExportAsync(MainWindow window, DocumentTab tab, ExportFormat format, ExportSettings settings, string? path = null)
    {
        string label = LabelOf(window.Services, format);
        path ??= AskPath(window, tab, label, ExportPreset.ExtensionOf(format));
        if (path is null || string.Equals(path, tab.Path, StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (format == ExportFormat.Html)
            {
                // Style sheets of the user for HTML files, as the original has them.
                string? own = File.Exists(settings.Theme) ? await File.ReadAllTextAsync(settings.Theme) : null;
                await WriteHtmlAsync(window, tab, settings, own, path);
            }
            else if (format == ExportFormat.Pdf) await WithProgress(window, "menu.file.exportPdf", (progress, stop) => PagePrinter.ExportPdfAsync(JobOf(window, tab, settings), path, progress, stop));
            else
            {
                List<string> files = [];
                await WithProgress(window, "revive.exportImage", async (progress, stop) => files = await PagePrinter.ExportImagesAsync(JobOf(window, tab, settings with { Theme = settings.ImageTheme }), path, progress, stop));
                if (files.Count > 1) window.Notify(window.Services.Texts.Format("revive.severalImages", ("count", files.Count.ToString(System.Globalization.CultureInfo.CurrentCulture))));
                path = files[0];
            }
            Report(window, path, after: settings.After);
            return path;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (IsExportError(e)) { Fail(window, label, e); }
        return null;
    }

    /// <summary>Shows how far something is, with a button to stop it.</summary>
    private static async Task WithProgress(MainWindow window, string title, Func<IProgress<double>, CancellationToken, Task> work)
    {
        using var cancellation = new CancellationTokenSource();
        var services = window.Services;
        var bar = new ProgressBar { Height = 3, Maximum = 1, Width = 260, Margin = new Thickness(0, 10, 0, 10) };
        var card = Ui.Card(new StackPanel().Add(Ui.Text(services[title].TrimEnd('…', '.') + "…", 13, "floatFontColor"), bar, Ui.Button(services["common.cancel"], cancellation.Cancel)), 8, new Thickness(14));
        // A short document is finished before anybody could read this.
        var delay = Task.Delay(700).ContinueWith(_ => window.Notifications.Children.Add(card), cancellation.Token, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
        try { await work(new Progress<double>(value => bar.Value = value), cancellation.Token); }
        finally
        {
            await cancellation.CancelAsync();
            window.Notifications.Children.Remove(card);
        }
    }

    // ---- HTML --------------------------------------------------------------------------------------------------

    public static Task WriteHtmlAsync(MainWindow window, DocumentTab tab, ExportSettings settings, string? themeCss, string path)
    {
        var services = window.Services;
        var session = tab.Session!;
        var (text, syntax, diagrams) = (session.Text, session.Markdown.Options, services.Editor.Diagrams);
        // What a server drew can only be asked for here, everything else is drawn while the file is written.
        var answers = session.Markdown.Blocks.SelectMany(static b => b.Children).Any(static b => b.Kind == BlockKind.CodeBlock) ? CollectAnswers(session, diagrams) : [];
        var theme = ThemeOf(services, settings);
        var colors = new DiagramColors(theme?.Background.Hex6 ?? "#ffffff", theme?["editorColor"].Hex6 ?? "#1f2328", "Open Sans", services.Preferences.String(theme?.IsDark == true ? "mermaidDarkTheme" : "mermaidLightTheme"), Svg.MeasureHand, services.Preferences.String("sequenceTheme") == "simple");
        var options = new HtmlExportOptions
        {
            Settings = settings, Syntax = syntax, Title = TitleOf(tab), DocumentFolder = tab.Folder, OutputFolder = Path.GetDirectoryName(path), ThemeCss = themeCss ?? CssOf(services, settings), CodeFont = services.Preferences.String("codeFontFamily"),
            SoftBreakAsSpace = services.Preferences.Is("softNewlineAsSpace"), Direction = services.Preferences.String("textDirection"),
            Diagram = (language, code) =>
            {
                if (!UnitBuilder.IsDiagram(language)) return null;
                if (Diagram.NeedsServer(language)) return answers.GetValueOrDefault(code);
                try { return Diagram.ToSvg(language, code, colors); }
                catch (Exception) { return null; }
            },
        };
        return Task.Run(() => TextFile.WriteAtomic(path, Encoding.UTF8.GetBytes(HtmlExport.Build(text, BlockParser.ParseAll(text, syntax), options))));
    }

    /// <summary>The theme for an export, or null for those that only exports have.</summary>
    private static Theme? ThemeOf(AppServices services, ExportSettings settings) =>
        settings.Theme == ExportSettings.EditorTheme ? services.Theme : settings.Theme.StartsWith(Theme.TyporaPrefix, StringComparison.Ordinal) && services.Themes.FileOf(settings.Theme) is not null ? services.ThemeOf(settings.Theme, isPaper: true) : null;

    private static string? CssOf(AppServices services, ExportSettings settings)
    {
        if (ThemeOf(services, settings) is not { } theme) return null;
        if (settings.Theme != ExportSettings.EditorTheme) return theme.ToCss();
        // What the user has set for the editor goes before what the theme says.
        var preferences = services.Preferences;
        bool Uses(string key) => theme.Style is null || preferences.IsChanged(key);
        return theme.ToCss(Uses("editorFontFamily") ? preferences.String("editorFontFamily") : null, Uses("fontSize") ? preferences.Number("fontSize") : null, Uses("lineHeight") ? preferences.Number("lineHeight") : null);
    }

    private static Dictionary<string, string> CollectAnswers(EditorSession session, DiagramStore diagrams)
    {
        var answers = new Dictionary<string, string>();
        int at = 0;
        foreach (var top in session.Markdown.Blocks)
        {
            foreach (var block in top.Children)
            {
                if (block.Kind != BlockKind.CodeBlock || !Diagram.NeedsServer(UnitBuilder.LanguageOf(block, session.Text, at))) continue;
                string source = new UnitText(session.Text, at, block.Lines).Text;
                if (diagrams.AnswerFor(source) is { } svg) answers[source] = svg;
            }
            at += top.Length;
        }
        return answers;
    }

    // ---- Pages -------------------------------------------------------------------------------------------------

    public static PrintJob JobOf(MainWindow window, DocumentTab tab, ExportSettings settings)
    {
        var services = window.Services;
        var session = tab.Session!;
        return new PrintJob(session.Text, session.Markdown.Options, session.Settings, services.Preferences.Copy(), settings, services.Editor, TitleOf(tab), tab.Folder, services.Texts.Language, ThemeOf(services, settings));
    }

    public static async void Print(MainWindow window, DocumentTab tab)
    {
        var settings = ExportSettings.Load(ExportDialog.SettingsPath(window.Services));
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;
        // A dark theme would cost more ink than anybody wants to pay for.
        if (ThemeOf(window.Services, settings) is not { IsDark: false }) settings.Theme = settings.Theme is "academic" or "liber" ? settings.Theme : "default";
        // Paper and orientation come from the printer, the margins from the last export.
        settings.PageSize = "custom";
        settings.IsLandscape = false;
        (settings.PageSizeWidth, settings.PageSizeHeight) = (dialog.PrintableAreaWidth / 96 * 25.4, dialog.PrintableAreaHeight / 96 * 25.4);
        try
        {
            using var stream = dialog.PrintTicket.GetXmlStream();
            using var reader = new StreamReader(stream);
            await PagePrinter.PrintAsync(JobOf(window, tab, settings), dialog.PrintQueue.FullName, await reader.ReadToEndAsync());
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.Printing.PrintSystemException) { window.Notify($"{window.Services["editor.print.failed"]}: {e.Message}", isError: true); }
    }

    // ---- Pandoc ------------------------------------------------------------------------------------------------

    private static string? FindPandoc(MainWindow window)
    {
        if (Pandoc.Find() is { } program) return program;
        window.Notify(window.Services["dialog.installPandoc"], isError: true, ("pandoc.org", () => window.OpenLink("https://pandoc.org/installing.html")));
        return null;
    }

    public static void ImportDialog(MainWindow window)
    {
        if (FindPandoc(window) is null) return;
        var dialog = new OpenFileDialog { Filter = $"{window.Services["menu.file.import"]}|{string.Join(';', Pandoc.ImportExtensions.Select(static e => "*" + e))}" };
        if (dialog.ShowDialog(window) == true) Import(window, dialog.FileName);
    }

    public static async void Import(MainWindow window, string path)
    {
        if (FindPandoc(window) is not { } program) return;
        try
        {
            string markdown = await Pandoc.ImportAsync(program, path, window.Services.Preferences.Is("loadRemoteImages"));
            window.NewTab(EditorSession.NormalizeNewlines(markdown), Path.GetFileNameWithoutExtension(path) + ".md");
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { window.Notify($"{window.Services["dialog.importWarning"]}: {e.Message}", isError: true); }
    }

    public static async void ToFormat(MainWindow window, DocumentTab tab, PandocFormat format)
    {
        if (FindPandoc(window) is not { } program || AskPath(window, tab, format.Label, format.Extension) is not { } path) return;
        var session = tab.Session!;
        try
        {
            string warnings = await Pandoc.ExportAsync(program, format, session.Text.ToString(), path, tab.Folder, session.Markdown.Options, TitleOf(tab), window.Services.Texts.Language, window.Services.Preferences.Is("loadRemoteImages"));
            Report(window, path, format.LinksMedia);
            if (warnings.Length > 0) window.Notify($"{window.Services["dialog.exportWarning"]}: {string.Join('\n', warnings.Split('\n').Take(4))}", isError: true);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { Fail(window, format.Label, e); }
    }
}
