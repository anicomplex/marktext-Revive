using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Threading;
using MarkText.Revive.Core.IO;
using Microsoft.Win32;

namespace MarkText.Revive.Shell;

internal sealed partial class MainWindow
{
    private static readonly HashSet<string> s_programs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".msi", ".msp", ".scr", ".pif", ".lnk", ".url", ".reg", ".hta", ".cpl", ".jar", ".py", ".pyw", ".sh", ".appref-ms", ".application", ".msc", ".inf", ".chm", ".gadget", ".scf", ".library-ms", ".search-ms", ".settingcontent-ms",
    };

    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _poll = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private bool _isClosing;

    private static bool IsFileError(Exception e) => e is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException or ArgumentException;

    private void InitializeFiles()
    {
        Activated += (_, _) =>
        {
            Services.CheckTheme();
            if (ActiveTab is { IsLoaded: true } tab) CheckOnDisk(tab);
        };
        Drop += OnDrop;
        DragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        Tabs.CollectionChanged += (_, _) => UpdateWatchers();
        _poll.Tick += async (_, _) =>
        {
            // The next round begins after this one, however slow the drive is.
            _poll.Stop();
            await Task.WhenAll(Tabs.Where(t => t is { IsLoaded: true, Path: { } path } && UsesPolling(path)).Select(CheckOnDiskAsync).Append(_sideBar.PollAsync()));
            UpdatePolling();
        };
    }

    // ---- Opening -----------------------------------------------------------------------------------------------

    public void ShowOpenDialog()
    {
        string all = "*" + string.Join(";*", TextFile.MarkdownExtensions);
        var dialog = new OpenFileDialog { Multiselect = true, Filter = $"Markdown|{all}|{Services["revive.allFiles"]}|*.*", InitialDirectory = ActiveTab?.Folder ?? Folders.FirstOrDefault() ?? string.Empty };
        if (dialog.ShowDialog(this) == true) OpenPaths(dialog.FileNames);
    }

    public void ShowFolderDialog(bool add)
    {
        var dialog = new OpenFolderDialog { Multiselect = add, InitialDirectory = Folders.FirstOrDefault() ?? ActiveTab?.Folder ?? string.Empty };
        if (dialog.ShowDialog(this) != true) return;
        if (add) foreach (string folder in dialog.FolderNames) AddFolder(folder);
        else OpenFolder(dialog.FolderName);
    }

    /// <summary>Opens files as tabs and folders in the sidebar.</summary>
    public async void OpenPaths(IEnumerable<string> paths, bool isPreview = false)
    {
        foreach (string path in paths)
        {
            string full;
            try { full = Path.GetFullPath(path); }
            catch (Exception e) when (IsFileError(e)) { Notify($"{path}: {e.Message}", isError: true); continue; }
            if (Directory.Exists(full)) OpenFolder(full);
            else await OpenFileAsync(full, isPreview);
        }
    }

    public void OpenFolder(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(folder);
        if (Services.Preferences.Is("openFolderInNewWindow") && Folders.Count > 0)
        {
            var window = new MainWindow(Services);
            window.Show();
            window.SetFolders([folder]);
            return;
        }
        SetFolders([folder]);
    }

    private void SetFolders(string[] folders)
    {
        Folders.Clear();
        foreach (string folder in folders) Folders.Add(folder);
        FoldersChanged();
    }

    public void AddFolder(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(folder);
        if (Folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            Notify(Services["sideBar.tree.folderAlreadyAdded"]);
            return;
        }
        Folders.Add(folder);
        FoldersChanged();
    }

    public void RemoveFolder(string folder)
    {
        Folders.Remove(folder);
        FoldersChanged(false);
    }

    private void FoldersChanged(bool show = true)
    {
        _sideBar.UpdateFolders();
        UpdatePolling();
        if (show)
        {
            Services.Preferences.Set("sideBarPanel", "files");
            Services.Preferences.Set("sideBarVisible", true);
            if (Folders.Count > 0) Services.Recent.Add(Folders[^1], Services.Preferences.Int("recentLimit"));
        }
        Services.SessionChanged();
    }

    /// <summary>Shows a file, in the tab that already has it if there is one.</summary>
    public async Task<DocumentTab?> OpenFileAsync(string path, bool isPreview = false, string? encoding = null)
    {
        path = Path.GetFullPath(path);
        foreach (var window in Services.Windows)
            if (window.Tabs.FirstOrDefault(t => string.Equals(t.Path, path, StringComparison.OrdinalIgnoreCase)) is { } open)
            {
                if (window != this) window.Activate();
                if (!isPreview) open.IsPreview = false;
                window.Activate(open, focus: !isPreview);
                return open;
            }
        if (!File.Exists(path))
        {
            Notify($"{Services["store.editor.errorLoadingTabTitle"]}: {path}", isError: true);
            Services.Recent.Remove(path);
            return null;
        }
        if (Services.Preferences.Is("openFilesInNewWindow") && !isPreview && Tabs.Count > 0)
        {
            var window = new MainWindow(Services);
            window.Show();
            return await window.OpenFileAsync(path);
        }
        DocumentTab tab;
        try { tab = await DocumentTab.OpenAsync(Services, path, encoding); }
        catch (Exception e) when (IsFileError(e))
        {
            Notify($"{Path.GetFileName(path)}: {e.Message}", isError: true);
            return null;
        }
        // An untouched new document or the last file that was only looked at makes room.
        var replaced = Tabs.FirstOrDefault(static t => t.IsPreview) is { } preview && isPreview ? preview
            : Tabs is [{ Path: null, IsModified: false, IsLoaded: true } blank] && blank.Session!.Text.Length == 0 ? blank : null;
        tab.IsPreview = isPreview;
        int index = replaced is null ? ActiveTab is null ? Tabs.Count : Tabs.IndexOf(ActiveTab) + 1 : Tabs.IndexOf(replaced);
        AddTab(tab, index);
        Activate(tab, focus: !isPreview);
        if (replaced is not null) RemoveTab(replaced);
        if (Services.Preferences.Is("autoNormalizeLineEndings") && tab.IsModified) Notify(Services.Texts.Format("store.editor.mixedLineEndingsNormalized", ("name", tab.Title), ("lineEnding", tab.Format.LineEnding == LineEnding.CrLf ? "CRLF" : "LF")));
        Services.Recent.Add(path, Services.Preferences.Int("recentLimit"));
        return tab;
    }

    /// <summary>Opens the tabs of the last run. Only the active one is read now.</summary>
    public void RestoreTabs(Session session)
    {
        foreach (var stored in session.Tabs)
        {
            if (stored.Path is not null && !stored.HasDraft && !File.Exists(stored.Path)) continue;
            AddTab(new DocumentTab(Services, stored));
        }
        if (Tabs.Count == 0) return;
        string? active = session.Active >= 0 && session.Active < session.Tabs.Count ? session.Tabs[session.Active].Id : null;
        Activate(Tabs.FirstOrDefault(t => t.Id == active) ?? Tabs[0]);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        e.Handled = true;
        Activate();
        var pictures = paths.Where(ImageTools.IsPicture).ToArray();
        if (pictures.Length > 0 && ActiveTab is { IsLoaded: true, IsReadOnly: false } tab)
        {
            tab.View!.Execute(s => s.MoveTo(tab.View.HitTest(e.GetPosition(tab.View)).Offset));
            ImageTools.InsertFiles(this, tab, pictures);
        }
        OpenPaths(paths.Except(pictures));
    }

    // ---- Saving ------------------------------------------------------------------------------------------------

    public Task<bool> SaveAsync(DocumentTab tab) => tab.Path is null ? SaveAsAsync(tab) : WriteAsync(tab, tab.Path, isExplicit: true);

    private string SuggestName(DocumentTab tab)
    {
        if (tab.Path is not null) return Path.GetFileName(tab.Path);
        string? heading = tab.Session?.Markdown.Outline().FirstOrDefault()?.Text;
        string name = string.Concat((heading ?? tab.Title).Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
        return (name.Length == 0 ? "Untitled" : name[..Math.Min(80, name.Length)]) + ".md";
    }

    public async Task<bool> SaveAsAsync(DocumentTab tab)
    {
        await tab.EnsureLoadedAsync();
        var dialog = new SaveFileDialog
        {
            FileName = SuggestName(tab), InitialDirectory = tab.Folder ?? Folders.FirstOrDefault() ?? string.Empty, DefaultExt = ".md", AddExtension = true,
            Filter = $"Markdown (*.md)|*.md|Markdown (*.markdown)|*.markdown|{Services["revive.allFiles"]}|*.*",
        };
        if (dialog.ShowDialog(this) != true) return false;
        bool isSame = string.Equals(dialog.FileName, tab.Path, StringComparison.OrdinalIgnoreCase);
        if (!await WriteAsync(tab, dialog.FileName, isExplicit: isSame)) return false;
        Services.Recent.Add(dialog.FileName, Services.Preferences.Int("recentLimit"));
        UpdateWatchers();
        return true;
    }

    /// <param name="isExplicit">The user asked to write this file, so a conflict may be asked about.</param>
    private async Task<bool> WriteAsync(DocumentTab tab, string path, bool isExplicit)
    {
        if (tab.IsReadOnly && tab.IsModified && isExplicit)
        {
            if (Dialogs.Ask(this, tab.Title, Services["readingMode.unsaved"], null, [Services["readingMode.closeSave"], Services["dialog.cancel"]]) != 0) return false;
            tab.IsReadOnly = false;
        }
        if (string.Equals(path, tab.Path, StringComparison.OrdinalIgnoreCase) && !await Task.Run(() => IsUnchanged(tab)))
        {
            // Somebody else wrote the file since it was read. Never replace that without asking.
            int answer = Dialogs.Ask(this, tab.Title, Services["revive.conflictTitle"], Services["revive.conflictDetail"], [Services["revive.overwrite"], Services["revive.reload"], Services["dialog.cancel"]], 2, "warning");
            if (answer == 1) await ReloadAsync(tab);
            if (answer != 0) return false;
        }
        try
        {
            await tab.SaveAsync(path, isExplicit: true);
            return true;
        }
        catch (EncodingLossException e)
        {
            int answer = Dialogs.Ask(this, tab.Title, Services.Texts.Format("revive.encodingTitle", ("encoding", e.EncodingName)), Services.Texts.Format("revive.encodingDetail", ("characters", e.Sample)), [Services["revive.saveUtf8"], Services["dialog.cancel"]], 0, "warning");
            if (answer != 0) return false;
            tab.SetFormat(tab.Format with { Encoding = "utf8" });
            return await WriteAsync(tab, path, isExplicit);
        }
        catch (Exception e) when (IsFileError(e))
        {
            Notify(Services.Texts.Format("store.editor.errorWhileSaving", ("msg", e.Message)), isError: true);
            return false;
        }
    }

    private static bool IsUnchanged(DocumentTab tab)
    {
        try { return tab.Path is null || !tab.Baseline.Exists || tab.Baseline.IsUnchanged(tab.Path) || !File.Exists(tab.Path); }
        catch (Exception e) when (IsFileError(e)) { return true; }
    }

    private async void OnAutoSaveDue(DocumentTab tab)
    {
        if (tab.Path is null || !tab.IsModified || tab.IsReadOnly || tab.HasConflict) return;
        if (!await Task.Run(() => IsUnchanged(tab)))
        {
            ReportConflict(tab);
            return;
        }
        try { await tab.SaveAsync(tab.Path, isExplicit: false); }
        catch (Exception e) when (IsFileError(e)) { Notify(Services.Texts.Format("store.editor.errorWhileSaving", ("msg", e.Message)), isError: true); }
    }

    public async Task SaveAllAsync()
    {
        foreach (var tab in Tabs.Where(static t => t.IsModified).ToList()) if (!await SaveAsync(tab)) return;
    }

    public async void MoveTo()
    {
        if (ActiveTab is not { } tab) return;
        if (tab.Path is null)
        {
            await SaveAsAsync(tab);
            return;
        }
        var dialog = new SaveFileDialog { FileName = Path.GetFileName(tab.Path), InitialDirectory = tab.Folder, Filter = $"{Services["revive.allFiles"]}|*.*" };
        if (dialog.ShowDialog(this) == true) MoveFile(tab.Path, dialog.FileName);
    }

    public async void Rename(DocumentTab tab)
    {
        if (tab.Path is null)
        {
            await SaveAsAsync(tab);
            return;
        }
        string name = Path.GetFileName(tab.Path);
        if (Dialogs.Prompt(this, Services["contextMenu.tabs.rename"], name, Path.GetFileNameWithoutExtension(name).Length)?.Trim() is not { Length: > 0 } wanted || wanted == name) return;
        if (Path.GetExtension(wanted).Length == 0) wanted += Path.GetExtension(name);
        MoveFile(tab.Path, Path.Combine(tab.Folder!, wanted));
    }

    /// <summary>Moves a file or folder on disk. Open documents follow it.</summary>
    public bool MoveFile(string from, string to)
    {
        try
        {
            bool isSame = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
            if (!isSame && (File.Exists(to) || Directory.Exists(to)))
            {
                if (Directory.Exists(to) || Dialogs.Ask(this, Path.GetFileName(to), Services.Texts.Format("dialog.fileExists", ("filename", Path.GetFileName(to))), null, [Services["dialog.replace"], Services["dialog.cancel"]], 1, "warning") != 0) return false;
                File.Move(from, to, overwrite: true);
            }
            else if (Directory.Exists(from)) Directory.Move(from, to);
            else File.Move(from, to);
        }
        catch (Exception e) when (IsFileError(e))
        {
            Notify(e.Message, isError: true);
            return false;
        }
        Services.History.Enqueue(() => Services.History.Move(from, to));
        foreach (var tab in Services.Windows.SelectMany(static w => w.Tabs))
        {
            if (tab.Path is null) continue;
            if (string.Equals(tab.Path, from, StringComparison.OrdinalIgnoreCase)) tab.SetPath(to);
            else if (tab.Path.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) tab.SetPath(to + tab.Path[from.Length..]);
        }
        foreach (var window in Services.Windows) window.UpdateWatchers();
        return true;
    }

    // ---- Changes by other programs -----------------------------------------------------------------------------

    /// <summary>Whether a place is looked at from time to time, because Windows reports nothing from there: network paths, and all if the user wants it.</summary>
    internal bool UsesPolling(string path) => Services.Preferences.Is("watcherUsePolling") || path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\", StringComparison.Ordinal);

    private void UpdatePolling() => _poll.IsEnabled = !_isClosing && Tabs.Select(static t => t.Path).OfType<string>().Concat(Folders).Any(UsesPolling);

    private void UpdateWatchers()
    {
        UpdatePolling();
        var wanted = Tabs.Select(static t => t.Folder).OfType<string>().Where(f => !UsesPolling(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in _watchers.Keys.Where(f => !wanted.Contains(f)).ToList())
        {
            _watchers[folder].Dispose();
            _watchers.Remove(folder);
        }
        foreach (string folder in wanted)
        {
            if (_watchers.ContainsKey(folder) || !Directory.Exists(folder)) continue;
            try
            {
                var watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
                FileSystemEventHandler changed = (_, e) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => OnFileEvent(e.FullPath));
                watcher.Changed += changed;
                watcher.Created += changed;
                watcher.Deleted += changed;
                watcher.Renamed += (_, e) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    OnFileEvent(e.OldFullPath);
                    OnFileEvent(e.FullPath);
                });
                watcher.EnableRaisingEvents = true;
                _watchers[folder] = watcher;
            }
            catch (Exception e) when (IsFileError(e)) { }
        }
    }

    private async void OnFileEvent(string path)
    {
        if (Tabs.FirstOrDefault(t => string.Equals(t.Path, path, StringComparison.OrdinalIgnoreCase)) is not { IsLoaded: true } tab) return;
        // Other editors write in several steps, for example by swapping files.
        await Task.Delay(250);
        CheckOnDisk(tab);
    }

    private async void CheckOnDisk(DocumentTab tab) => await CheckOnDiskAsync(tab);

    private async Task CheckOnDiskAsync(DocumentTab tab)
    {
        if (tab.Path is not { } path || !tab.Baseline.Exists || tab.HasConflict || _isClosing) return;
        bool exists = false;
        var baseline = tab.Baseline;
        var current = await Task.Run(() =>
        {
            exists = File.Exists(path);
            try { return exists ? baseline.Check(path) : null; }
            catch (Exception e) when (IsFileError(e)) { return baseline; }
        });
        if (tab.Path != path || tab.Baseline != baseline || !Tabs.Contains(tab)) return;
        if (current is { } same)
        {
            tab.Baseline = same;
            return;
        }
        if (!exists)
        {
            tab.MarkRemoved();
            Notify(Services.Texts.Format("store.editor.fileRemovedOnDisk", ("name", tab.Title)), isError: true);
        }
        else if (tab.IsModified) ReportConflict(tab);
        else await ReloadAsync(tab);
    }

    private void ReportConflict(DocumentTab tab)
    {
        if (tab.HasConflict) return;
        tab.HasConflict = true;
        Notify(Services.Texts.Format("store.editor.fileChangedOnDisk", ("name", tab.Title)), true, (Services["revive.reload"], () => _ = ReloadAsync(tab)), (Services["dialog.cancel"], () => { }));
    }

    public async Task ReloadAsync(DocumentTab tab, string? encoding = null)
    {
        try { await tab.ReloadAsync(encoding); }
        catch (Exception e) when (IsFileError(e)) { Notify($"{tab.Title}: {e.Message}", isError: true); }
    }

    // ---- Closing -----------------------------------------------------------------------------------------------

    /// <summary>Asks what to do with unsaved text. Returns false when the user wants to stay.</summary>
    private async Task<bool> ConfirmLossAsync(IReadOnlyList<DocumentTab> tabs)
    {
        var modified = tabs.Where(static t => t.IsModified && (t.Path is not null || t.Session is null || t.Session.Text.Length > 0)).ToList();
        if (modified.Count == 0) return true;
        string names = string.Join("\n", modified.Take(12).Select(static t => t.Path ?? t.Title)) + (modified.Count > 12 ? "\n…" : "");
        int answer = Dialogs.Ask(this, "MarkText Revive", Services["dialog.saveChanges"], names + "\n\n" + Services["dialog.changesWillBeLost"], [Services["dialog.save"], Services["dialog.dontSave"], Services["dialog.cancel"]], 0, "warning");
        if (answer == 1) foreach (var tab in modified) tab.RememberUnsaved();
        if (answer == 1) return true;
        if (answer != 0) return false;
        foreach (var tab in modified) if (!await SaveAsync(tab)) return false;
        return true;
    }

    public async void CloseTab(DocumentTab tab)
    {
        if (await ConfirmLossAsync([tab])) RemoveTab(tab);
    }

    public async void CloseTabs(Func<DocumentTab, bool> which)
    {
        var tabs = Tabs.Where(which).ToList();
        if (!await ConfirmLossAsync(tabs)) return;
        foreach (var tab in tabs) RemoveTab(tab);
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_isClosing) return;
        if (Tabs.Any(static t => t.IsModified))
        {
            e.Cancel = true;
            await System.Windows.Threading.Dispatcher.Yield();
            if (!await ConfirmLossAsync(Tabs)) return;
            // What the user decided not to save must not come back as a draft.
            foreach (var tab in Tabs.Where(static t => t.IsModified && t.Path is null).ToList()) RemoveTab(tab);
            foreach (var tab in Tabs) tab.DropDraft();
            _isClosing = true;
            _ = Dispatcher.BeginInvoke(Close);
            return;
        }
        _isClosing = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        // Files whose changes were given up open with the text on disk.
        Services.SaveSession(this);
        Services.Windows.Remove(this);
        _poll.Stop();
        foreach (var watcher in _watchers.Values) watcher.Dispose();
        foreach (var tab in Tabs) tab.Pane?.Detach();
        _sideBar.Release();
        // The program ends with its last window, and what was just saved is still being packed.
        if (Services.Windows.Count == 0) Services.History.Wait(TimeSpan.FromSeconds(10));
        base.OnClosed(e);
    }

    /// <summary>Keeps everything for the next start without asking, when Windows shuts down.</summary>
    public void Preserve()
    {
        foreach (var tab in Tabs) if (tab.IsModified) tab.FlushDraft();
        _isClosing = true;
    }

    // ---- Links -------------------------------------------------------------------------------------------------

    public async void OpenLink(string url)
    {
        if (url.StartsWith('#'))
        {
            GoToHeading(Uri.UnescapeDataString(url[1..]));
            return;
        }
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !uri.IsFile)
        {
            if (uri.Scheme is "http" or "https" or "mailto") Start(url);
            else Notify(Services.Texts.Format("revive.linkRefused", ("url", url)), isError: true);
            return;
        }
        string path = ImageStoreResolve(url.Split('#')[0]);
        string fragment = url.Contains('#') ? url[(url.IndexOf('#') + 1)..] : "";
        if (Directory.Exists(path)) Start(path);
        else if (!File.Exists(path)) Notify($"{Services["store.editor.errorLoadingTabTitle"]}: {path}", isError: true);
        else if (TextFile.IsMarkdown(path))
        {
            if (await OpenFileAsync(path) is not null && fragment.Length > 0) GoToHeading(Uri.UnescapeDataString(fragment));
        }
        else if (!s_programs.Contains(Path.GetExtension(path)) || Dialogs.Ask(this, Services["dialog.unsafeFileTitle"], Services["dialog.unsafeFileMessage"], Services.Texts.Format("dialog.unsafeFileDetail", ("name", path)), [Services["dialog.openAnyway"], Services["dialog.cancel"]], 1, "warning") == 0)
            Start(path);
    }

    private string ImageStoreResolve(string url) => Editor.ImageStore.Resolve(url, ActiveTab?.Folder);

    private void GoToHeading(string slug)
    {
        if (ActiveTab?.Session is not { } session || session.Markdown.Outline().FirstOrDefault(h => h.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase)) is not { } heading) return;
        GoTo(heading.Offset);
    }

    public void GoTo(int offset, int length = 0)
    {
        if (View is not { } view) return;
        view.Session.Select(offset, offset + length);
        view.RevealCaret(center: true);
        view.Focus();
    }

    public void Start(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException) { Notify(e.Message, isError: true); }
    }

    public void ShowInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""))?.Dispose(); }
        catch (Exception e) when (e is Win32Exception or IOException) { Notify(e.Message, isError: true); }
    }
}
