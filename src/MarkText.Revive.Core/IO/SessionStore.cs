using System.Text;
using System.Text.Json;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.IO;

/// <summary>A tab as it is kept between runs. Unsaved text lives in a draft file named after <paramref name="Id"/>.</summary>
public sealed record SessionTab(string Id, string? Path, string? Title, FileFormat Format, bool HasDraft, int Caret, double Scroll, DiskBaseline Baseline, int Anchor = -1, bool IsReadOnly = false);

public sealed record WindowPlacement(double Left, double Top, double Width, double Height, bool IsMaximized);

/// <summary>One window with its tabs and the folders in its sidebar.</summary>
public sealed record Session(IReadOnlyList<SessionTab> Tabs, int Active, IReadOnlyList<string> Folders, WindowPlacement? Window);

/// <summary>
/// Keeps open tabs and unsaved text on disk. Drafts are written while the user works, so a crash loses at most the last
/// seconds, and they are removed only once the document was saved or the user discarded it.
/// </summary>
public sealed class SessionStore(string folder)
{
    private readonly Lock _lock = new();
    private readonly string _session = Path.Combine(folder, "session.json");
    private readonly string _drafts = Path.Combine(folder, "drafts");

    private string DraftPath(string id) => Path.Combine(_drafts, id + ".draft");

    public IReadOnlyList<Session> Load()
    {
        lock (_lock)
        {
            List<Session> windows;
            try { windows = File.Exists(_session) ? JsonSerializer.Deserialize<List<Session>>(File.ReadAllBytes(_session)) ?? [] : []; }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { windows = []; }
            // Drafts the session does not mention stem from a crash between two writes. They are offered as tabs, never dropped.
            var known = windows.SelectMany(static w => w.Tabs).Select(static t => t.Id).ToHashSet();
            var orphans = new List<SessionTab>();
            if (Directory.Exists(_drafts))
                foreach (string file in Directory.EnumerateFiles(_drafts, "*.draft"))
                    if (!known.Contains(Path.GetFileNameWithoutExtension(file)) && ReadDraft(Path.GetFileNameWithoutExtension(file)) is { } draft) orphans.Add(draft.Tab);
            if (orphans.Count == 0) return windows;
            if (windows.Count == 0) return [new Session(orphans, 0, [], null)];
            windows[0] = windows[0] with { Tabs = [.. windows[0].Tabs, .. orphans] };
            return windows;
        }
    }

    public void Save(IReadOnlyList<Session> windows)
    {
        lock (_lock) TextFile.WriteAtomic(_session, JsonSerializer.SerializeToUtf8Bytes(windows));
    }

    public void SaveDraft(SessionTab tab, Rope text)
    {
        byte[] header = JsonSerializer.SerializeToUtf8Bytes(tab with { HasDraft = true });
        string content = text.ToString();
        byte[] bytes = new byte[header.Length + 1 + Encoding.UTF8.GetByteCount(content)];
        header.CopyTo(bytes, 0);
        bytes[header.Length] = (byte)'\n';
        Encoding.UTF8.GetBytes(content, bytes.AsSpan(header.Length + 1));
        lock (_lock) TextFile.WriteAtomic(DraftPath(tab.Id), bytes);
    }

    public (SessionTab Tab, Rope Text)? ReadDraft(string id)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(DraftPath(id));
            int end = Array.IndexOf(bytes, (byte)'\n');
            if (end < 0 || JsonSerializer.Deserialize<SessionTab>(bytes.AsSpan(0, end)) is not { } tab) return null;
            return (tab, Rope.From(Encoding.UTF8.GetString(bytes, end + 1, bytes.Length - end - 1)));
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    public void DeleteDraft(string id)
    {
        lock (_lock)
        {
            try { File.Delete(DraftPath(id)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

/// <summary>Recently used files and folders, newest first.</summary>
public sealed class RecentList(string path)
{
    private List<string>? _items;

    public IReadOnlyList<string> Items => _items ??= Read();
    public event Action? Changed;

    private List<string> Read()
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllBytes(path)) ?? [] : []; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    public void Add(string item, int limit)
    {
        var items = Items.Where(i => !i.Equals(item, StringComparison.OrdinalIgnoreCase)).Prepend(item).Take(Math.Max(1, limit)).ToList();
        Write(items);
    }

    public void Remove(string item) => Write(Items.Where(i => !i.Equals(item, StringComparison.OrdinalIgnoreCase)).ToList());
    public void Clear() => Write([]);

    private void Write(List<string> items)
    {
        _items = items;
        try { TextFile.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(items)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        Changed?.Invoke();
    }
}
