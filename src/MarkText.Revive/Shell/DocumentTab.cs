using System.ComponentModel;
using System.Windows.Threading;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Core.Search;
using MarkText.Revive.Editor;

namespace MarkText.Revive.Shell;

/// <summary>A document with its editor, its file and the draft that protects unsaved text.</summary>
internal sealed class DocumentTab : INotifyPropertyChanged
{
    private readonly AppServices _services;
    private readonly DispatcherTimer _draftTimer, _saveTimer, _countTimer;
    private bool _wasModified, _hasDraft;
    private Task _writing = Task.CompletedTask;
    private SessionTab? _unloaded;
    private CancellationTokenSource? _counting;

    /// <summary>The text in the file as this program last saw it, and the one that went into the history last.</summary>
    private Rope? _onDisk, _inHistory;

    /// <summary>A tab whose text is read when it is shown for the first time.</summary>
    public DocumentTab(AppServices services, SessionTab stored)
    {
        _services = services;
        _unloaded = stored;
        Id = stored.Id;
        Path = stored.Path;
        Title = stored.Path is null ? stored.Title ?? "Untitled" : System.IO.Path.GetFileName(stored.Path);
        Format = stored.Format;
        Baseline = stored.Baseline;
        _hasDraft = _wasModified = stored.HasDraft;
        IsReadOnly = stored.IsReadOnly;
        _draftTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1.5) };
        _draftTimer.Tick += (_, _) => SaveDraft();
        _saveTimer = new DispatcherTimer(DispatcherPriority.Background);
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); AutoSaveDue?.Invoke(this); };
        _countTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _countTimer.Tick += (_, _) => Count();
    }

    public DocumentTab(AppServices services, string title) : this(services, new SessionTab(NewId(), null, title, services.Preferences.NewFile, false, 0, 0, DiskBaseline.Missing)) =>
        Attach(new TextDocument(), null);

    private static string NewId() => Guid.NewGuid().ToString("N")[..16];

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<DocumentTab>? AutoSaveDue;
    public event Action<DocumentTab>? Loaded;

    public string Id { get; }
    public string? Path { get; private set; }
    public string Title { get; private set; }
    public FileFormat Format { get; private set; }
    public DiskBaseline Baseline { get; set; }
    public EditorPane? Pane { get; private set; }
    public EditorView? View => Pane?.View;
    public EditorSession? Session => Pane?.View.Session;
    public string? Folder => Path is null ? null : System.IO.Path.GetDirectoryName(Path);
    public bool IsLoaded => Pane is not null;
    public bool IsModified => Session?.Document.IsModified ?? _hasDraft;
    public WordCount Statistics { get; private set; }

    /// <summary>Shown while files are only looked at. The next such file replaces it.</summary>
    public bool IsPreview
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Raise(nameof(IsPreview));
        }
    }

    public bool IsReadOnly
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (Session is { } session) session.IsReadOnly = value;
            Raise(nameof(IsReadOnly));
        }
    }

    /// <summary>The file was changed or removed by another program while the text here has unsaved edits.</summary>
    public bool HasConflict { get; set; }

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // ---- Loading -----------------------------------------------------------------------------------------------

    public static async Task<DocumentTab> OpenAsync(AppServices services, string path, string? encoding = null)
    {
        var tab = new DocumentTab(services, new SessionTab(NewId(), path, null, services.Preferences.NewFile, false, 0, 0, DiskBaseline.Missing, -1, services.Preferences.String("defaultOpenMode") == "read"));
        await tab.EnsureLoadedAsync(encoding);
        return tab;
    }

    /// <summary>Reads and parses off the UI thread, so that large files do not stop the window.</summary>
    public async Task EnsureLoadedAsync(string? encoding = null)
    {
        if (_unloaded is not { } stored || IsLoaded) return;
        var preferences = _services.Preferences;
        var options = preferences.Markdown;
        bool guess = preferences.Is("autoGuessEncoding"), normalize = preferences.Is("autoNormalizeLineEndings");
        var defaults = preferences.NewFile;
        var (text, saved, format, baseline, blocks) = await Task.Run(() =>
        {
            if (stored.HasDraft && _services.Sessions.ReadDraft(stored.Id) is { } draft) return (draft.Text, (Rope?)null, stored.Format, stored.Baseline, BlockParser.ParseAll(draft.Text, options));
            if (stored.Path is null) return (Rope.Empty, null, stored.Format, stored.Baseline, BlockParser.ParseAll(Rope.Empty, options));
            var file = TextFile.Load(stored.Path, defaults, guess, normalize, encoding);
            return (file.Text, file.Text, file.Format, file.Baseline, BlockParser.ParseAll(file.Text, options));
        });
        if (IsLoaded) return;
        Format = format;
        Baseline = baseline;
        _onDisk = saved;
        var document = new TextDocument(text);
        if (saved is null && stored.HasDraft) document.MarkUnsaved();
        Attach(document, blocks);
        if (preferences.Is("restoreViewState") && stored.Caret > 0)
        {
            int length = document.Length;
            Session!.Select(Math.Min(stored.Anchor < 0 ? stored.Caret : stored.Anchor, length), Math.Min(stored.Caret, length));
        }
        if (preferences.Is("restoreViewState") && stored.Scroll > 0) Pane!.ScrollWhenReady(stored.Scroll);
        Loaded?.Invoke(this);
    }

    private void Attach(TextDocument document, IReadOnlyList<TopBlock>? blocks)
    {
        _unloaded = null;
        var dispatcher = Dispatcher.CurrentDispatcher;
        var markdown = new MarkdownDocument(document, _services.Preferences.Markdown, action => dispatcher.BeginInvoke(DispatcherPriority.Background, action), blocks);
        var session = new EditorSession(markdown, _services.Preferences.Editor) { IsReadOnly = IsReadOnly, SourceMode = _services.Preferences.Is("sourceCodeModeEnabled") };
        Pane = new EditorPane(_services, session) { BaseFolder = Folder };
        document.Changed += (_, _) => OnEdited();
        _wasModified = document.IsModified;
        Raise(nameof(IsLoaded));
        Count();
    }

    private void OnEdited()
    {
        IsPreview = false;
        if (IsModified != _wasModified)
        {
            _wasModified = IsModified;
            Raise(nameof(IsModified));
            _services.SessionChanged();
        }
        // Undoing back to the saved text leaves nothing to protect.
        if (!IsModified) DropDraft();
        else if (!_draftTimer.IsEnabled) _draftTimer.Start();
        _countTimer.Stop();
        _countTimer.Start();
        if (!_services.Preferences.Is("autoSave") || Path is null) return;
        _saveTimer.Stop();
        _saveTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_services.Preferences.Int("autoSaveDelay"), 500, 600_000));
        _saveTimer.Start();
    }

    private async void Count()
    {
        _countTimer.Stop();
        if (Session is not { } session) return;
        _counting?.Cancel();
        var cancellation = _counting = new CancellationTokenSource();
        var text = session.Text;
        TopBlock[] blocks = [.. session.Markdown.Blocks];
        try
        {
            Statistics = text.Length < 20_000 ? DocumentStatistics.Count(text, blocks) : await Task.Run(() => DocumentStatistics.Count(text, blocks, cancellation.Token), cancellation.Token);
            Raise(nameof(Statistics));
        }
        catch (OperationCanceledException) { }
    }

    // ---- Drafts ------------------------------------------------------------------------------------------------

    public SessionTab Describe()
    {
        if (_unloaded is { } stored) return stored with { Path = Path };
        var selection = Session!.Selection;
        return new SessionTab(Id, Path, Title, Format, IsModified, selection.Active, View!.VerticalOffset, Baseline, selection.Anchor, IsReadOnly);
    }

    private void SaveDraft()
    {
        _draftTimer.Stop();
        if (!IsModified || Session is not { } session) return;
        var (description, text) = (Describe(), session.Text);
        _hasDraft = true;
        // One after the other, or an older text could win.
        _writing = _writing.ContinueWith(_ =>
        {
            try { _services.Sessions.SaveDraft(description, text); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }, TaskScheduler.Default);
    }

    /// <summary>Writes a pending draft at once, before the application ends.</summary>
    public void FlushDraft()
    {
        if (_draftTimer.IsEnabled || IsModified && !_hasDraft) SaveDraft();
        _writing.Wait(TimeSpan.FromSeconds(10));
    }

    public void DropDraft()
    {
        _draftTimer.Stop();
        if (!_hasDraft) return;
        _hasDraft = false;
        _writing = _writing.ContinueWith(_ => _services.Sessions.DeleteDraft(Id), TaskScheduler.Default);
    }

    // ---- Saving ------------------------------------------------------------------------------------------------

    /// <summary>Writes the file off the UI thread. Edits made meanwhile stay unsaved edits.</summary>
    public async Task SaveAsync(string path, bool isExplicit)
    {
        await EnsureLoadedAsync();
        var session = Session!;
        _saveTimer.Stop();
        // Not while the user is in the middle of writing the code.
        if (isExplicit && _services.Preferences.Is("trimUnnecessaryCodeBlockEmptyLines")) session.TrimCodeBlocks();
        int trailing = _services.Preferences.Int("trimTrailingNewline");
        var adjusted = TextFile.AdjustTrailingNewlines(session.Text, trailing);
        if (adjusted != session.Text)
        {
            int kept = Math.Min(adjusted.Length, session.Text.Length);
            var selection = session.Selection;
            if (session.Text.Length > kept) session.Document.Delete(kept, session.Text.Length - kept);
            else session.Document.Insert(kept, adjusted.ToString(kept, adjusted.Length - kept));
            session.Select(Math.Min(selection.Anchor, adjusted.Length), Math.Min(selection.Active, adjusted.Length));
        }
        var (text, format, baseline, before) = (session.Text, Format, Baseline, path == Path ? _onDisk : null);
        var defaults = _services.Preferences.NewFile;
        bool keepsHistory = _services.Preferences.Is("history");
        var found = DateTime.UtcNow;
        Baseline = await Task.Run(() =>
        {
            if (keepsHistory) (before, found) = Replaced(path, before, baseline, defaults);
            return TextFile.Save(path, text, format);
        });
        _onDisk = text;
        if (before is not null && before != _inHistory) Remember(path, before, VersionKind.Found, found);
        Remember(path, text, isExplicit ? VersionKind.Saved : VersionKind.Automatic, DateTime.UtcNow);
        session.Document.MarkSaved(text);
        HasConflict = false;
        SetPath(path);
        if (!IsModified) DropDraft();
        _wasModified = IsModified;
        Raise(nameof(IsModified));
        _services.SessionChanged();
    }

    // ---- History -----------------------------------------------------------------------------------------------

    /// <summary>What a file contains before it is written, from the disk when somebody else has changed it.</summary>
    private static (Rope? Text, DateTime Written) Replaced(string path, Rope? known, DiskBaseline baseline, FileFormat defaults)
    {
        try
        {
            if (!File.Exists(path)) return (null, default);
            if (known is not null && baseline.IsUnchanged(path)) return (known, baseline.WrittenUtc);
            var file = TextFile.Load(path, defaults);
            return (file.Text, file.Baseline.WrittenUtc);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (null, default); }
    }

    private void Remember(string path, Rope text, VersionKind kind, DateTime utc)
    {
        if (!_services.Preferences.Is("history")) return;
        _inHistory = text;
        int days = _services.Preferences.Int("historyDays");
        _services.History.Enqueue(() => _services.History.Add(path, text, kind, utc, days));
    }

    /// <summary>Keeps a text that is given up without being saved.</summary>
    public void RememberUnsaved()
    {
        if (Path is not null && IsModified && Session is { } session) Remember(Path, session.Text, VersionKind.Unsaved, DateTime.UtcNow);
    }

    /// <summary>Takes over an old text as one edit, which can be undone and is not saved yet.</summary>
    public void Restore(string text)
    {
        if (Session is not { } session) return;
        if (!Format.IsMixed) text = EditorSession.NormalizeNewlines(text);
        if (Difference(session.Text.ToString(), text) is { } edit) Take(session, edit);
    }

    private static void Take(EditorSession session, (int Start, int Removed, string Inserted) edit)
    {
        var selection = session.Selection;
        session.Document.SealUndo();
        session.Document.Replace(edit.Start, edit.Removed, edit.Inserted);
        session.Document.SealUndo();
        var moved = new TextChange(edit.Start, edit.Removed, edit.Inserted.Length);
        session.Select(Math.Clamp(moved.Map(selection.Anchor), 0, session.Text.Length), Math.Clamp(moved.Map(selection.Active), 0, session.Text.Length));
    }

    public void SetPath(string path)
    {
        if (Path == path) return;
        Path = path;
        Title = System.IO.Path.GetFileName(path);
        if (Pane is not null) Pane.BaseFolder = Folder;
        Raise(nameof(Path));
        _services.SessionChanged();
    }

    public void SetFormat(FileFormat format)
    {
        if (Format == format || Session is not { } session) return;
        // Leaving the mixed state changes what the text itself contains.
        if (Format.IsMixed && !format.IsMixed)
        {
            string text = session.Text.ToString(), normalized = EditorSession.NormalizeNewlines(text);
            if (text != normalized) session.Document.Replace(0, text.Length, normalized);
        }
        Format = format;
        session.Document.MarkUnsaved();
        OnEdited();
        Raise(nameof(Format));
    }

    // ---- Changes by others -------------------------------------------------------------------------------------

    /// <summary>Takes over the text on disk as one undoable edit, so the place in the document is kept.</summary>
    public async Task ReloadAsync(string? encoding = null)
    {
        if (Path is null) return;
        if (Session is not { } session)
        {
            return;
        }
        var preferences = _services.Preferences;
        var (path, defaults, guess, normalize) = (Path, preferences.NewFile, preferences.Is("autoGuessEncoding"), preferences.Is("autoNormalizeLineEndings"));
        var before = session.Text;
        var (file, change) = await Task.Run(() =>
        {
            var loaded = TextFile.Load(path, defaults, guess, normalize, encoding);
            return (loaded, Difference(before.ToString(), loaded.Text.ToString()));
        });
        if (session.Text != before && encoding is null) return;
        if (change is { } edit)
        {
            if (IsModified) RememberUnsaved();
            else if (before != _inHistory) Remember(path, before, VersionKind.Found, Baseline.WrittenUtc);
            Take(session, edit);
        }
        _onDisk = session.Text;
        Format = file.Format;
        Baseline = file.Baseline;
        HasConflict = false;
        session.Document.MarkSaved();
        DropDraft();
        _wasModified = false;
        View!.Invalidate();
        Raise(nameof(IsModified));
        Raise(nameof(Format));
    }

    public static (int Start, int Removed, string Inserted)? Difference(string from, string to)
    {
        if (from == to) return null;
        int start = from.AsSpan().CommonPrefixLength(to), end = 0, most = Math.Min(from.Length, to.Length) - start;
        while (end < most && from[from.Length - 1 - end] == to[to.Length - 1 - end]) end++;
        return (start, from.Length - start - end, to[start..(to.Length - end)]);
    }

    /// <summary>The file vanished. The text is all that is left of it, so it counts as unsaved.</summary>
    public void MarkRemoved()
    {
        Baseline = DiskBaseline.Missing;
        Session?.Document.MarkUnsaved();
        OnEdited();
    }

    public void Close()
    {
        _draftTimer.Stop();
        _saveTimer.Stop();
        _countTimer.Stop();
        _counting?.Cancel();
        DropDraft();
    }
}
