using System.Collections.ObjectModel;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Threading;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Core.Search;

namespace MarkText.Revive.Shell;

internal sealed class TreeNode(string path, bool isFolder, TreeNode? parent)
{
    public string Path { get; set; } = path;
    public string Name => Parent is null && System.IO.Path.GetFileName(Path) is "" ? Path : System.IO.Path.GetFileName(Path);
    public bool IsFolder { get; } = isFolder;
    public TreeNode? Parent { get; } = parent;
    public int Depth { get; } = parent is null ? 0 : parent.Depth + 1;
    public bool IsExpanded { get; set; }
    public bool IsMissing { get; set; }
    public List<TreeNode>? Children { get; set; }
    public DateTime Created { get; init; }
    public DateTime Modified { get; init; }

    /// <summary>The name is being typed, for a new entry or a new name.</summary>
    public bool IsEditing { get; set; }
    public bool IsNew { get; init; }
}

/// <summary>Folders and Markdown files as one flat list of the visible rows, so that only rows in view cost anything.</summary>
internal sealed class FileTree : ListBox
{
    private readonly MainWindow _window;
    private readonly ObservableCollection<TreeNode> _rows = [];
    private readonly List<TreeNode> _roots = [];
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _changed = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _refresh = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
    private string? _wanted;
    private (string Path, bool IsCut)? _clipboard;
    private Point _pressed;

    public FileTree(MainWindow window)
    {
        _window = window;
        SetResourceReference(StyleProperty, typeof(ListBox));
        ItemsSource = _rows;
        SelectionMode = SelectionMode.Single;
        AllowDrop = true;
        this.Style(ForegroundProperty, "sideBarColor");
        ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(FileRow)) };
        _refresh.Tick += (_, _) => RefreshChanged();
        window.Services.Preferences.Changed += OnPreferenceChanged;
        AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler(OnClick), true);
        MouseDoubleClick += (_, e) =>
        {
            if (NodeAt(e.OriginalSource) is { IsFolder: false } node) window.OpenPaths([node.Path]);
        };
        PreviewMouseLeftButtonDown += (_, e) => _pressed = e.GetPosition(this);
        PreviewMouseRightButtonDown += (_, e) =>
        {
            if (NodeAt(e.OriginalSource) is { } node) SelectedItem = node;
        };
        MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            OpenMenu(NodeAt(e.OriginalSource) ?? _roots.FirstOrDefault());
        };
        PreviewMouseMove += OnMove;
        DragOver += OnTreeDragOver;
        Drop += OnTreeDrop;
    }

    public MainWindow Window => _window;
    public string? ActivePath => _window.ActiveTab?.Path;

    private static TreeNode? NodeAt(object source)
    {
        for (var element = source as DependencyObject; element is not null; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
            if (element is FileRow { DataContext: TreeNode node }) return node;
        return null;
    }

    private void OnPreferenceChanged(string? key)
    {
        if (key is null or "fileSortBy" or "fileSortOrder" or "treePathExcludePatterns") foreach (var root in _roots) _ = LoadAsync(root, deep: true);
    }

    public void Release()
    {
        _window.Services.Preferences.Changed -= OnPreferenceChanged;
        foreach (var watcher in _watchers.Values) watcher.Dispose();
        _watchers.Clear();
    }

    // ---- Content -----------------------------------------------------------------------------------------------

    public void UpdateRoots()
    {
        _roots.RemoveAll(r => !_window.Folders.Contains(r.Path));
        foreach (string folder in _window.Folders)
        {
            if (_roots.Exists(r => r.Path == folder)) continue;
            var root = new TreeNode(folder, true, null) { IsExpanded = true };
            _roots.Add(root);
            _ = LoadAsync(root);
        }
        foreach (string path in _watchers.Keys.Where(p => !_window.Folders.Contains(p) || _window.UsesPolling(p)).ToList())
        {
            _watchers[path].Dispose();
            _watchers.Remove(path);
        }
        foreach (string folder in _window.Folders) Watch(folder);
        ShowRows();
    }

    private void Watch(string folder)
    {
        if (_watchers.ContainsKey(folder) || _window.UsesPolling(folder) || !Directory.Exists(folder)) return;
        try
        {
            var watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = true, InternalBufferSize = 64 * 1024, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
            watcher.Created += (_, e) => Note(e.FullPath);
            watcher.Deleted += (_, e) => Note(e.FullPath);
            watcher.Renamed += (_, e) =>
            {
                Note(e.OldFullPath);
                Note(e.FullPath);
            };
            // Too many changes at once. Everything that is open is read again.
            watcher.Error += (_, _) => Note(System.IO.Path.Combine(folder, "*"));
            watcher.EnableRaisingEvents = true;
            _watchers[folder] = watcher;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }

        void Note(string path) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (path.EndsWith('*')) _changed.Add("*");
            else if (System.IO.Path.GetDirectoryName(path) is { } parent) _changed.Add(parent);
            if (!_refresh.IsEnabled) _refresh.Start();
        });
    }

    private void RefreshChanged()
    {
        _refresh.Stop();
        bool all = _changed.Contains("*");
        foreach (var node in LoadedFolders(_roots).ToList()) if (all || _changed.Contains(node.Path)) _ = LoadAsync(node);
        _changed.Clear();
    }

    /// <summary>Reads the folders that are open in the tree again, where nothing reports changes.</summary>
    public async Task PollAsync()
    {
        if (!IsVisible) return;
        foreach (var node in LoadedFolders(_roots).Where(n => n.IsExpanded && _window.UsesPolling(n.Path)).ToList()) await LoadAsync(node);
    }

    private static IEnumerable<TreeNode> LoadedFolders(List<TreeNode> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.Children is null) continue;
            yield return node;
            foreach (var inner in LoadedFolders(node.Children)) yield return inner;
        }
    }

    private TreeNode RootOf(TreeNode node)
    {
        while (node.Parent is not null) node = node.Parent;
        return node;
    }

    private async Task LoadAsync(TreeNode folder, bool deep = false)
    {
        var preferences = _window.Services.Preferences;
        var patterns = preferences.List("treePathExcludePatterns").Where(static p => p.Trim().Length > 0).Select(static p => new GlobPattern(p.Trim())).ToArray();
        string root = RootOf(folder).Path, sortBy = preferences.String("fileSortBy");
        bool isDescending = preferences.String("fileSortOrder") == "desc";
        var children = await Task.Run(() => Read(folder, root, patterns, sortBy, isDescending));
        folder.IsMissing = children is null;
        var known = folder.Children?.Where(static c => !c.IsNew).ToDictionary(static c => c.Path, StringComparer.OrdinalIgnoreCase) ?? [];
        var editing = folder.Children?.Find(static c => c.IsNew);
        folder.Children = [.. (children ?? []).Select(c => known.TryGetValue(c.Path, out var old) && old.IsFolder == c.IsFolder ? old : c)];
        if (editing is not null) folder.Children.Insert(0, editing);
        if (deep) foreach (var child in folder.Children.Where(static c => c.Children is not null).ToList()) await LoadAsync(child, true);
        ShowRows();
        if (_wanted is not null) Reveal(_wanted);
    }

    private static List<TreeNode>? Read(TreeNode folder, string root, GlobPattern[] patterns, string sortBy, bool isDescending)
    {
        FileSystemInfo[] entries;
        try { entries = new DirectoryInfo(folder.Path).GetFileSystemInfos(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
        var nodes = new List<TreeNode>();
        foreach (var entry in entries)
        {
            bool isFolder = entry is DirectoryInfo;
            if (entry.Name.StartsWith('.') || entry.Attributes.HasFlag(FileAttributes.Hidden) || !isFolder && !TextFile.IsMarkdown(entry.Name)) continue;
            string relative = System.IO.Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
            if (Array.Exists(patterns, p => p.Matches(relative, isFolder))) continue;
            nodes.Add(new TreeNode(entry.FullName, isFolder, folder) { Created = entry.CreationTimeUtc, Modified = entry.LastWriteTimeUtc });
        }
        var names = StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering);
        nodes.Sort((a, b) =>
        {
            if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
            int order = sortBy switch { "created" => a.Created.CompareTo(b.Created), "modified" => a.Modified.CompareTo(b.Modified), _ => 0 };
            if (order == 0) order = names.Compare(a.Name, b.Name);
            return isDescending ? -order : order;
        });
        return nodes;
    }

    /// <summary>Brings the list in line with the tree. Rows that stay are not touched, which keeps the place in the list.</summary>
    private void ShowRows()
    {
        var wanted = new List<TreeNode>();
        foreach (var root in _roots) Add(root);
        int start = 0;
        while (start < wanted.Count && start < _rows.Count && wanted[start] == _rows[start]) start++;
        int end = 0;
        while (end < wanted.Count - start && end < _rows.Count - start && wanted[^(end + 1)] == _rows[^(end + 1)]) end++;
        for (int i = _rows.Count - end - 1; i >= start; i--) _rows.RemoveAt(i);
        for (int i = start; i < wanted.Count - end; i++) _rows.Insert(i, wanted[i]);
        foreach (var row in VisibleRows()) row.Update();

        void Add(TreeNode node)
        {
            wanted.Add(node);
            if (node.IsExpanded && node.Children is not null) foreach (var child in node.Children) Add(child);
        }
    }

    private IEnumerable<FileRow> VisibleRows()
    {
        for (int i = 0; i < _rows.Count; i++)
            if (ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem { IsVisible: true } item && Find(item) is { } row) yield return row;

        static FileRow? Find(DependencyObject element)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            {
                var child = VisualTreeHelper.GetChild(element, i);
                if (child is FileRow row || (row = Find(child)!) is not null) return row;
            }
            return null;
        }
    }

    public void UpdateActive()
    {
        foreach (var row in VisibleRows()) row.Update();
    }

    public void CollapseAll()
    {
        foreach (var root in _roots) if (root.Children is not null) Collapse(root.Children);
        ShowRows();

        static void Collapse(List<TreeNode> nodes)
        {
            foreach (var node in nodes)
            {
                node.IsExpanded = false;
                if (node.Children is not null) Collapse(node.Children);
            }
        }
    }

    public void Toggle(TreeNode node)
    {
        node.IsExpanded = !node.IsExpanded;
        if (node.IsExpanded) _ = LoadAsync(node);
        ShowRows();
    }

    /// <summary>Opens the folders above a file, loading them step by step, and scrolls to it.</summary>
    public bool Reveal(string path)
    {
        _wanted = null;
        var node = _roots.Find(r => path.StartsWith(r.Path + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        if (node is null) return false;
        while (true)
        {
            if (string.Equals(node.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                ShowRows();
                SelectedItem = node;
                ScrollIntoView(node);
                return true;
            }
            node.IsExpanded = true;
            if (node.Children is null)
            {
                _wanted = path;
                _ = LoadAsync(node);
                return true;
            }
            var next = node.Children.Find(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase) || path.StartsWith(c.Path + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            if (next is null) return true;
            node = next;
        }
    }

    // ---- Actions -----------------------------------------------------------------------------------------------

    private void OnClick(object sender, MouseButtonEventArgs e)
    {
        if (NodeAt(e.OriginalSource) is not { IsEditing: false } node || e.OriginalSource is DependencyObject source && FindButton(source)) return;
        if (node.IsFolder) Toggle(node);
        else _window.OpenPaths([node.Path], isPreview: _window.Services.Preferences.Is("openFilesInPreviewMode"));

        static bool FindButton(DependencyObject element)
        {
            for (; element is not null and not FileRow; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element)) if (element is Button or TextBox) return true;
            return false;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (SelectedItem is TreeNode { IsEditing: false } node)
        {
            bool control = Keyboard.Modifiers == ModifierKeys.Control;
            switch (e.Key)
            {
                case Key.Enter when node.IsFolder: Toggle(node); e.Handled = true; break;
                case Key.Enter: _window.OpenPaths([node.Path]); e.Handled = true; break;
                case Key.Space when !node.IsFolder: _window.OpenPaths([node.Path], true); e.Handled = true; break;
                case Key.Right when node is { IsFolder: true, IsExpanded: false }: Toggle(node); e.Handled = true; break;
                case Key.Left when node is { IsFolder: true, IsExpanded: true }: Toggle(node); e.Handled = true; break;
                case Key.Left when node.Parent is not null: SelectedItem = node.Parent; e.Handled = true; break;
                case Key.F2 when node.Parent is not null: BeginRename(node); e.Handled = true; break;
                case Key.Delete when node.Parent is not null: Delete(node); e.Handled = true; break;
                case Key.C when control: _clipboard = (node.Path, false); e.Handled = true; break;
                case Key.X when control && node.Parent is not null: _clipboard = (node.Path, true); e.Handled = true; break;
                case Key.V when control: Paste(node); e.Handled = true; break;
            }
        }
        if (!e.Handled) base.OnKeyDown(e);
    }

    public void BeginNew(bool isFolder, TreeNode? near = null)
    {
        near ??= SelectedItem as TreeNode ?? _roots.FirstOrDefault();
        var folder = near is { IsFolder: false } ? near.Parent : near;
        if (folder is null) return;
        folder.IsExpanded = true;
        var node = new TreeNode(System.IO.Path.Combine(folder.Path, isFolder ? "" : ".md"), isFolder, folder) { IsNew = true, IsEditing = true };
        (folder.Children ??= []).Insert(0, node);
        ShowRows();
        ScrollIntoView(node);
    }

    private void BeginRename(TreeNode node)
    {
        node.IsEditing = true;
        foreach (var row in VisibleRows()) row.Update();
    }

    /// <summary>Takes the typed name, or gives up when it is null.</summary>
    public void EndEditing(TreeNode node, string? name)
    {
        if (!node.IsEditing) return;
        node.IsEditing = false;
        name = name?.Trim();
        var folder = node.Parent!;
        if (node.IsNew) folder.Children?.Remove(node);
        if (string.IsNullOrEmpty(name) || name == ".md" || !node.IsNew && name == node.Name)
        {
            ShowRows();
            return;
        }
        if (name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
        {
            _window.Notify($"{name}: {_window.Services["revive.invalidName"]}", isError: true);
            ShowRows();
            return;
        }
        if (!node.IsFolder && System.IO.Path.GetExtension(name).Length == 0) name += ".md";
        string path = System.IO.Path.Combine(folder.Path, name);
        if (!node.IsNew)
        {
            if (_window.MoveFile(node.Path, path)) node.Path = path;
            _ = LoadAsync(folder);
            return;
        }
        try
        {
            if (File.Exists(path) || Directory.Exists(path)) throw new IOException(_window.Services["sideBar.move.conflict"]);
            if (node.IsFolder) Directory.CreateDirectory(path);
            else using (File.Create(path)) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _window.Notify(e.Message, isError: true);
            ShowRows();
            return;
        }
        _wanted = path;
        _ = LoadAsync(folder);
        if (!node.IsFolder) _window.OpenPaths([path]);
    }

    private void Delete(TreeNode node)
    {
        var services = _window.Services;
        if (Dialogs.Ask(_window, services["contextMenu.sideBar.moveToTrash"], services.Texts.Format("dialog.moveToTrash", ("name", node.Name)), node.Path, [services["contextMenu.sideBar.moveToTrash"], services["dialog.cancel"]], 0, "warning") != 0) return;
        if (!RecycleBin.Delete(node.Path)) _window.Notify(services["sideBar.move.permission"], isError: true);
        else if (node.Parent is not null) _ = LoadAsync(node.Parent);
    }

    private async void Paste(TreeNode node)
    {
        if (_clipboard is not { } source) return;
        var folder = node.IsFolder ? node : node.Parent!;
        string name = System.IO.Path.GetFileName(source.Path), target = System.IO.Path.Combine(folder.Path, name);
        if (source.IsCut)
        {
            _clipboard = null;
            Move(source.Path, folder);
            return;
        }
        if ((folder.Path + System.IO.Path.DirectorySeparatorChar).StartsWith(source.Path + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            _window.Notify(_window.Services["sideBar.move.invalidTarget"], isError: true);
            return;
        }
        for (int n = 1; File.Exists(target) || Directory.Exists(target); n++)
            target = System.IO.Path.Combine(folder.Path, $"{System.IO.Path.GetFileNameWithoutExtension(name)} - {n}{System.IO.Path.GetExtension(name)}");
        try { await Task.Run(() => Copy(source.Path, target)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _window.Notify(e.Message, isError: true); }
        folder.IsExpanded = true;
        await LoadAsync(folder);

        static void Copy(string from, string to)
        {
            if (File.Exists(from))
            {
                File.Copy(from, to);
                return;
            }
            Directory.CreateDirectory(to);
            foreach (string entry in Directory.EnumerateFileSystemEntries(from)) Copy(entry, System.IO.Path.Combine(to, System.IO.Path.GetFileName(entry)));
        }
    }

    private void Move(string source, TreeNode folder)
    {
        var services = _window.Services;
        string name = System.IO.Path.GetFileName(source), target = System.IO.Path.Combine(folder.Path, name);
        if (string.Equals(System.IO.Path.GetDirectoryName(source), folder.Path, StringComparison.OrdinalIgnoreCase)) return;
        if ((folder.Path + System.IO.Path.DirectorySeparatorChar).StartsWith(source + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            _window.Notify(services["sideBar.move.invalidTarget"], isError: true);
            return;
        }
        if (File.Exists(target) || Directory.Exists(target))
        {
            _window.Notify(services["sideBar.move.conflict"], isError: true);
            return;
        }
        string detail = services.Texts.Format("sideBar.move.detail", ("source", source), ("destination", target)) + (Directory.Exists(source) ? "\n" + services["sideBar.move.directoryContents"] : "");
        if (Dialogs.Ask(_window, services["sideBar.move.title"], services.Texts.Format("sideBar.move.question", ("name", name)), detail, [services["sideBar.move.confirm"], services["dialog.cancel"]]) != 0) return;
        if (_window.MoveFile(source, target)) _window.Notify(services["sideBar.move.completed"]);
        _changed.Add(System.IO.Path.GetDirectoryName(source)!);
        folder.IsExpanded = true;
        _changed.Add(folder.Path);
        RefreshChanged();
    }

    private void OpenMenu(TreeNode? node)
    {
        var texts = _window.Services;
        var menu = new ContextMenu();
        if (node is null)
        {
            menu.Items.Add(Ui.MenuItem(texts["sideBar.tree.openFolder"], () => _window.ShowFolderDialog(add: true), "folder-add"));
            menu.IsOpen = true;
            return;
        }
        bool isRoot = node.Parent is null;
        menu.Items.Add(Ui.MenuItem(texts["contextMenu.sideBar.newFile"], () => BeginNew(false, node), "file-add"));
        menu.Items.Add(Ui.MenuItem(texts["contextMenu.sideBar.newDirectory"], () => BeginNew(true, node), "folder-add"));
        Line();
        menu.Items.Add(Ui.MenuItem(texts["contextMenu.sideBar.copy"], () => _clipboard = (node.Path, false), "copy", !isRoot));
        menu.Items.Add(Ui.MenuItem(texts["contextMenu.sideBar.cut"], () => _clipboard = (node.Path, true), null, !isRoot));
        menu.Items.Add(Ui.MenuItem(texts["contextMenu.sideBar.paste"], () => Paste(node), null, _clipboard is not null));
        Line();
        menu.Items.Add(Ui.MenuItem(texts["contextMenu.sideBar.rename"], () => BeginRename(node), "edit", !isRoot, gesture: "F2"));
        menu.Items.Add(Ui.MenuItem(texts["contextMenu.sideBar.moveToTrash"], () => Delete(node), "trash", !isRoot, gesture: "Del"));
        Line();
        if (node.IsFolder) menu.Items.Add(Ui.MenuItem(texts["sideBar.search.searchInFolders"], () => _window.SideBar.ShowSearch(null, node.Path), "search"));
        menu.Items.Add(Ui.MenuItem(texts["contextMenu.sideBar.copyPath"], () => ClipboardTools.SetText(node.Path)));
        menu.Items.Add(Ui.MenuItem(texts["contextMenu.sideBar.showInFolder"], () => _window.ShowInExplorer(node.Path), "external"));
        if (isRoot)
        {
            Line();
            menu.Items.Add(Ui.MenuItem(texts["sideBar.tree.removeFolder"], () => _window.RemoveFolder(node.Path), "close"));
        }
        menu.IsOpen = true;

        void Line() => menu.Items.Add(new Separator { Style = (Style)FindResource(MenuItem.SeparatorStyleKey) });
    }

    // ---- Drag and drop -----------------------------------------------------------------------------------------

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || NodeAt(e.OriginalSource) is not { IsEditing: false, Parent: not null } node) return;
        var moved = e.GetPosition(this) - _pressed;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        DragDrop.DoDragDrop(this, new DataObject("MarkTextRevivePath", node.Path), DragDropEffects.Move);
    }

    private void OnTreeDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent("MarkTextRevivePath")) return;
        e.Handled = true;
        var target = NodeAt(e.OriginalSource);
        e.Effects = target is null ? DragDropEffects.None : DragDropEffects.Move;
        if (target is not null) SelectedItem = target.IsFolder ? target : target.Parent;
    }

    private void OnTreeDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("MarkTextRevivePath") is not string source || NodeAt(e.OriginalSource) is not { } target) return;
        e.Handled = true;
        var folder = target.IsFolder ? target : target.Parent!;
        Dispatcher.BeginInvoke(() => Move(source, folder));
    }
}

/// <summary>One row of the file tree. Rows are recycled while scrolling, so everything follows the data context.</summary>
internal sealed class FileRow : Grid
{
    private readonly Rectangle _accent = new() { Width = 2, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Icon _arrow = new("chevron-right", 12) { Margin = new Thickness(0, 0, 4, 0) }, _icon = new("file", 16) { Margin = new Thickness(0, 0, 7, 0) };
    private readonly TextBlock _name = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
    private readonly DockPanel _body = new();
    private TextBox? _box;

    public FileRow()
    {
        Height = 30;
        Background = Brushes.Transparent;
        _accent.Style(Shape.FillProperty, "themeColor");
        foreach (var icon in (Icon[])[_arrow, _icon])
        {
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "sideBarIconColor");
        }
        _body.Add(_arrow.Docked(Dock.Left), _icon.Docked(Dock.Left), _name);
        this.Add(_body, _accent);
        DataContextChanged += (_, _) => Update();
        Loaded += (_, _) => Update();
    }

    public void Update()
    {
        if (DataContext is not TreeNode node || ItemsControl.ItemsControlFromItemContainer(VisualTreeHelperEx.Container(this)) is not FileTree tree) return;
        bool isActive = !node.IsFolder && string.Equals(node.Path, tree.ActivePath, StringComparison.OrdinalIgnoreCase);
        _body.Margin = new Thickness(10 + node.Depth * 14, 0, 10, 0);
        _arrow.Visibility = node.IsFolder ? Visibility.Visible : Visibility.Hidden;
        _arrow.Name_ = node.IsExpanded ? "chevron-down" : "chevron-right";
        _icon.Name_ = node.IsFolder ? node.IsExpanded ? "folder-open" : "folder" : "file";
        _name.Text = node.IsMissing ? $"{node.Name} – {tree.Window.Services["sideBar.tree.unavailableFolder"]}" : node.Name;
        _name.FontWeight = node.Parent is null ? FontWeights.SemiBold : FontWeights.Normal;
        _name.Style(TextBlock.ForegroundProperty, isActive ? "themeColor" : node.Parent is null ? "sideBarTitleColor" : "sideBarColor");
        _accent.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
        ToolTip = node.Path;
        System.Windows.Automation.AutomationProperties.SetName(this, node.Name);
        if (node.IsEditing == _box is not null) return;
        if (!node.IsEditing)
        {
            _body.Children.Remove(_box);
            _box = null;
            _name.Visibility = Visibility.Visible;
            return;
        }
        _name.Visibility = Visibility.Collapsed;
        var box = _box = new TextBox { Text = node.IsNew ? node.IsFolder ? "" : ".md" : node.Name, MinHeight = 22, Height = 22, Padding = new Thickness(3, 0, 3, 0) };
        _body.Children.Remove(_name);
        _body.Children.Add(box);
        _body.Children.Add(_name);
        box.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            tree.EndEditing(node, e.Key == Key.Enter ? box.Text : null);
        };
        box.LostKeyboardFocus += (_, _) => tree.EndEditing(node, node.IsNew ? null : box.Text);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            box.Focus();
            box.Select(0, node.IsNew || node.IsFolder ? node.IsNew ? 0 : box.Text.Length : System.IO.Path.GetFileNameWithoutExtension(node.Name).Length);
        });
    }
}

internal static class VisualTreeHelperEx
{
    public static ListBoxItem? Container(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent)) if (parent is ListBoxItem item) return item;
        return null;
    }
}

internal static class RecycleBin
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct FileOperation
    {
        public nint Window;
        public uint Function;
        public string From;
        public string? To;
        public ushort Flags;
        public int IsAborted;
        public nint Mappings;
        public string? Title;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHFileOperationW(ref FileOperation operation);

    public static bool Delete(string path)
    {
        // Allow undo, no confirmation (the user was already asked), no progress window, no error window.
        var operation = new FileOperation { Function = 3, From = path + "\0\0", Flags = 0x0040 | 0x0010 | 0x0004 | 0x0400 };
        return SHFileOperationW(ref operation) == 0 && operation.IsAborted == 0;
    }
}
