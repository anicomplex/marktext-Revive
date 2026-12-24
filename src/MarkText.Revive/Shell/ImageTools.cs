using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using MarkText.Revive.Editor;
using Microsoft.Win32;

namespace MarkText.Revive.Shell;

/// <summary>Inserting, storing and changing pictures.</summary>
internal static partial class ImageTools
{
    private static readonly string[] s_extensions = [".jpeg", ".jpg", ".png", ".gif", ".svg", ".webp", ".bmp", ".ico", ".tif", ".tiff", ".avif", ".jfif"];

    public static bool IsPicture(string path) => s_extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>The picture of a screenshot tool or browser. PNG keeps transparency, the older formats do not.</summary>
    public static BitmapSource? FromClipboard(IDataObject data)
    {
        try
        {
            if (data.GetDataPresent("PNG") && data.GetData("PNG") is Stream png) return BitmapFrame.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        }
        catch (Exception e) when (e is FileFormatException or NotSupportedException or IOException) { }
        return data.GetDataPresent(DataFormats.Bitmap) ? data.GetData(DataFormats.Bitmap, true) as BitmapSource : null;
    }

    // ---- Storing -----------------------------------------------------------------------------------------------

    public static string GlobalFolder(AppServices services) => services.Preferences.String("imageFolderPath") is { Length: > 0 } folder ? folder : Path.Combine(services.DataFolder, "images");

    /// <summary>Folder for the pictures of a document, following the preferences, and the folder that addresses are relative to.</summary>
    private static (string Folder, string? Base) FolderFor(MainWindow window, DocumentTab tab)
    {
        var preferences = window.Services.Preferences;
        string name = tab.Path is null ? "" : Path.GetFileNameWithoutExtension(tab.Path);
        string Fill(string path) => path.Replace("${filename}", name, StringComparison.Ordinal);
        if (preferences.String("imageInsertAction") != "folder" || !preferences.Is("imagePreferRelativeDirectory") || tab.Folder is not { } documents) return (Fill(GlobalFolder(window.Services)), null);
        string from = documents;
        if (preferences.String("imageRelativeDirectoryBase") != "file" && window.Folders.FirstOrDefault(f => tab.Path!.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) is { } root) from = root;
        return (Path.GetFullPath(Path.Combine(from, Fill(preferences.String("imageRelativeDirectoryName")))), documents);
    }

    private static string Address(string path, string? relativeTo) => (relativeTo is null ? path : Path.GetRelativePath(relativeTo, path)).Replace('\\', '/');

    /// <summary>Copies a picture under the hash of its content, so the same picture is stored once.</summary>
    private static async Task<string> StoreAsync(byte[] bytes, string extension, string folder)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, Convert.ToHexStringLower(SHA1.HashData(bytes)) + extension.ToLowerInvariant());
        if (!File.Exists(path)) await File.WriteAllBytesAsync(path, bytes);
        return path;
    }

    /// <summary>Address to write into the document for a picture file.</summary>
    private static async Task<string> PlaceAsync(MainWindow window, DocumentTab tab, string path)
    {
        var preferences = window.Services.Preferences;
        switch (preferences.String("imageInsertAction"))
        {
            case "upload":
                try { return await UploadAsync(preferences, path); }
                catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { window.Notify($"{window.Services["preferences.image.uploader.title"]}: {e.Message}", isError: true); }
                break;
            case "folder": break;
            default: return Address(path, null);
        }
        var (folder, relativeTo) = FolderFor(window, tab);
        if (string.Equals(Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase)) return Address(path, relativeTo);
        return Address(await StoreAsync(await File.ReadAllBytesAsync(path), Path.GetExtension(path), folder), relativeTo);
    }

    /// <summary>Hands a picture to the program the user configured. The last address it prints is the result.</summary>
    private static async Task<string> UploadAsync(Preferences preferences, string path)
    {
        bool isScript = preferences.String("currentUploader") == "cliScript";
        ProcessStartInfo start;
        if (isScript) start = new ProcessStartInfo(preferences.String("cliScript"), [path]);
        else
        {
            // "picgo" is a batch file of npm. The command interpreter would act on these characters in the name.
            if (path.AsSpan().ContainsAny("\"%&|<>^!")) throw new IOException($"\"{path}\"");
            start = new ProcessStartInfo("cmd.exe") { Arguments = $"/d /s /c \"picgo u \"{path}\"\"" };
        }
        (start.UseShellExecute, start.CreateNoWindow, start.RedirectStandardOutput, start.RedirectStandardError) = (false, true, true, true);
        using var process = Process.Start(start) ?? throw new IOException(start.FileName);
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); }
        string text = AnsiColors().Replace(await output, "");
        if (isScript && process.ExitCode == 0 && text.Trim().Length > 0) return text.Trim().Split('\n')[^1].Trim();
        return Addresses().Matches(text) is { Count: > 0 } found ? found[^1].Value : throw new IOException((await errors).Trim() is { Length: > 0 } error ? error : text.Trim());
    }

    [GeneratedRegex(@"https?://[^\s""'<>\])]+")] private static partial Regex Addresses();
    [GeneratedRegex(@"\x1b\[[0-9;]*m")] private static partial Regex AnsiColors();

    // ---- Inserting ---------------------------------------------------------------------------------------------

    public static async void InsertFiles(MainWindow window, DocumentTab tab, string[] paths)
    {
        var images = new List<string>();
        foreach (string path in paths)
        {
            try { images.Add(EditorSession.ImageMarkdown(await PlaceAsync(window, tab, path), Path.GetFileNameWithoutExtension(path), "")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { window.Notify($"{window.Services["editor.imageDrop.failed"]}: {e.Message}", isError: true); }
        }
        if (images.Count > 0) tab.View!.Execute(s => s.TypeText(string.Join(' ', images), EditKind.Other));
    }

    public static async void InsertBitmap(MainWindow window, DocumentTab tab, BitmapSource picture)
    {
        try
        {
            picture.Freeze();
            byte[] bytes = await Task.Run(() => ToPng(picture));
            var (folder, relativeTo) = FolderFor(window, tab);
            string path = await StoreAsync(bytes, ".png", folder), address = Address(path, relativeTo);
            if (window.Services.Preferences.String("imageInsertAction") == "upload") address = await PlaceAsync(window, tab, path);
            tab.View!.Execute(s => s.TypeText(EditorSession.ImageMarkdown(address, "", ""), EditKind.Other));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { window.Notify($"{window.Services["editor.imageDrop.failed"]}: {e.Message}", isError: true); }
    }

    public static byte[] ToPng(BitmapSource picture)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    // ---- Editing -----------------------------------------------------------------------------------------------

    /// <summary>Asks for address, description and title of a new or an existing picture.</summary>
    public static void ShowEditor(MainWindow window, DocumentTab tab, EditorTarget? target)
    {
        var services = window.Services;
        string T(string key) => services[key];
        var view = tab.View!;
        var existing = target is null ? null : ImageAttributes.Read(target.Run.Node);
        var (start, end) = target is null ? (view.Session.Selection.Start, view.Session.Selection.End) : (target.Start, target.End);
        var source = new TextBox { Text = existing?.Source ?? "", Tag = T("Image link or local path") };
        var alt = new TextBox { Text = existing?.Alt ?? (target is null && view.Session.Selection.Length < 200 ? view.Session.SelectedText.ReplaceLineEndings(" ") : ""), Tag = T("Alt text"), Margin = new Thickness(0, 8, 0, 0) };
        var title = new TextBox { Text = target?.Run.Node?.Title ?? "", Tag = T("Image title"), Margin = new Thickness(0, 8, 0, 0) };
        var popup = new Popup { PlacementTarget = view, Placement = PlacementMode.Relative, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade };
        var choose = Ui.IconButton("folder", T("Choose Image"), () => { }).Docked(Dock.Right);
        choose.Margin = new Thickness(6, 0, 0, 0);
        choose.Click += async (_, _) =>
        {
            popup.StaysOpen = true;
            var dialog = new OpenFileDialog { Filter = $"{T("Image")}|*{string.Join(";*", s_extensions)}", InitialDirectory = tab.Folder ?? "" };
            bool chosen = dialog.ShowDialog(window) == true;
            popup.StaysOpen = false;
            if (!chosen) return;
            try
            {
                source.Text = await PlaceAsync(window, tab, dialog.FileName);
                if (alt.Text.Length == 0) alt.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { window.Notify(e.Message, isError: true); }
        };
        var embed = Ui.Button(T(target is null ? "Embed Image" : "common.ok"), Apply, isPrimary: true);
        embed.Margin = new Thickness(0, 10, 0, 0);
        var panel = new StackPanel { Width = 380 }.Add(new DockPanel().Add(choose, source), alt, title, embed);
        popup.Child = Ui.Card(panel, 8, new Thickness(12));
        popup.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Apply();
            else if (e.Key == Key.Escape) popup.IsOpen = false;
            else return;
            e.Handled = true;
        };
        popup.Closed += (_, _) => window.FocusEditor();
        var anchor = target?.Bounds ?? view.CaretBounds(view.Session.Caret) ?? new Rect(40, 40, 0, 20);
        popup.HorizontalOffset = Math.Clamp(anchor.Left - 8, 0, Math.Max(0, view.ActualWidth - 430));
        popup.VerticalOffset = Math.Clamp(anchor.Bottom + 4, 0, Math.Max(0, view.ActualHeight - 210));
        popup.IsOpen = true;
        view.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            source.Focus();
            source.SelectAll();
        });

        void Apply()
        {
            popup.IsOpen = false;
            if (source.Text.Trim().Length == 0) return;
            string address = source.Text.Trim();
            string markdown = target?.Run.Node is { Kind: InlineKind.Html } node && HtmlTag.Parse(node.Literal) is { } tag
                ? WriteTag(tag, ("src", address), ("alt", alt.Text), ("title", title.Text.Length == 0 ? null : title.Text)) : EditorSession.ImageMarkdown(address, alt.Text, title.Text);
            view.Execute(s => s.ReplaceRange(start, end, markdown));
        }
    }

    /// <summary>Writes an HTML tag again with some attributes changed, or removed where the value is null.</summary>
    public static string WriteTag(HtmlTag tag, params ReadOnlySpan<(string Name, string? Value)> changes)
    {
        var attributes = tag.Attributes.Select(static a => (a.Key, (string?)a.Value)).ToList();
        foreach (var (name, value) in changes)
        {
            int at = attributes.FindIndex(a => a.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (at >= 0) attributes[at] = (name, value);
            else attributes.Add((name, value));
        }
        return "<" + tag.Name + string.Concat(attributes.Where(static a => a.Item2 is not null).Select(static a => $" {a.Item1}=\"{HtmlRenderer.Escape(a.Item2!)}\"")) + ">";
    }

    /// <summary>Gives a picture a width or an alignment, which only the HTML form can express.</summary>
    public static void SetAttribute(EditorView view, EditorTarget target, string name, string? value)
    {
        var node = target.Run.Node!;
        string markdown;
        if (node.Kind == InlineKind.Html && HtmlTag.Parse(node.Literal) is { } tag)
        {
            markdown = WriteTag(tag, (name, value));
            // Back to Markdown once nothing is left that needs HTML.
            if (HtmlTag.Parse(markdown) is { } left && left.Attributes.All(static a => a.Key is "src" or "alt" or "title")) markdown = EditorSession.ImageMarkdown(left["src"] ?? "", left["alt"] ?? "", left["title"] ?? "");
        }
        else
        {
            if (value is null) return;
            var image = ImageAttributes.Read(node)!;
            markdown = $"<img src=\"{HtmlRenderer.Escape(image.Source)}\" alt=\"{HtmlRenderer.Escape(image.Alt)}\"{(string.IsNullOrEmpty(node.Title) ? "" : $" title=\"{HtmlRenderer.Escape(node.Title)}\"")} {name}=\"{HtmlRenderer.Escape(value)}\">";
        }
        view.Execute(s => s.ReplaceRange(target.Start, target.End, markdown, select: true));
    }

    public static IEnumerable<MenuItem> MenuItems(MainWindow window, DocumentTab tab, EditorTarget target)
    {
        var services = window.Services;
        var view = tab.View!;
        string address = ImageStore.Resolve(ImageAttributes.Read(target.Run.Node)?.Source ?? "", tab.Folder);
        yield return Ui.MenuItem(services["readingMode.viewImage"], () => MediaViewer.Show(window, services.Editor.Images.Get(address)), "zoom-in", services.Editor.Images.Get(address).State == ImageState.Ready);
        if (File.Exists(address)) yield return Ui.MenuItem(services["contextMenu.tabs.showInFolder"], () => window.ShowInExplorer(address), "external");
        if (tab.IsReadOnly || target.End <= target.Start) yield break;
        yield return Ui.MenuItem(services["Edit Image"], () => ShowEditor(window, tab, target), "edit");
        yield return Ui.MenuItem(services["Remove Image"], () => view.Execute(s => s.ReplaceRange(target.Start, target.End, "")), "trash");
    }
}
