using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.IO;

public enum VersionKind
{
    /// <summary>The user saved it.</summary>
    Saved,
    /// <summary>It was saved without being asked for.</summary>
    Automatic,
    /// <summary>It was on the disk before it was replaced from here, or by another program.</summary>
    Found,
    /// <summary>It was given up without being saved.</summary>
    Unsaved,
}

/// <summary>An old version of a document. All that a list shows is in the name of its file.</summary>
public sealed record DocumentVersion(string File, DateTime Utc, VersionKind Kind, int Length, string Hash);

/// <summary>
/// Old versions of documents, as packed text files in the data folder. They hold text only, so encoding and line breaks stay
/// those of the document. Nothing here may ever keep a document from being saved: the work is done later, on another thread.
/// </summary>
public sealed partial class HistoryStore(string folder)
{
    /// <summary>A text beyond this would fill the store after a few versions.</summary>
    private const int LargestText = 50_000_000;
    private const string Kinds = "safu", TimeFormat = "yyyyMMdd-HHmmss-fff", PathFile = "document.txt";
    private static readonly TimeSpan s_slot = TimeSpan.FromMinutes(5);

    private readonly Lock _lock = new();
    private Task _work = Task.CompletedTask;

    [GeneratedRegex(@"^(\d{8}-\d{6}-\d{3})_([safu])_(\d{1,9})_([0-9a-f]{16})\.md\.gz$")] private static partial Regex NamePattern();

    private string FolderOf(string path) => Path.Combine(folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..24]);

    private static bool IsFileError(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException;

    // ---- Work in the background --------------------------------------------------------------------------------

    /// <summary>Does something after everything that was asked for before. What fails is left out.</summary>
    public Task Enqueue(Action work) => Ask<object?>(() =>
    {
        work();
        return null;
    }, null);

    /// <param name="otherwise">The answer when it cannot be found out.</param>
    public Task<T> Ask<T>(Func<T> question, T otherwise)
    {
        lock (_lock)
        {
            var answer = _work.ContinueWith(_ =>
            {
                try { return question(); }
                catch (Exception e) when (IsFileError(e)) { return otherwise; }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            _work = answer;
            return answer;
        }
    }

    public void Wait(TimeSpan time)
    {
        Task work;
        lock (_lock) work = _work;
        work.Wait(time);
    }

    // ---- Versions ----------------------------------------------------------------------------------------------

    /// <summary>Keeps a text, unless it is the newest version already.</summary>
    /// <param name="days">Age at which versions of this document are dropped, or zero to keep them.</param>
    public void Add(string path, Rope text, VersionKind kind, DateTime utc, int days = 0)
    {
        if (text.Length is 0 or > LargestText) return;
        byte[] bytes = Encoding.UTF8.GetBytes(text.ToString());
        string hash = Convert.ToHexStringLower(SHA256.HashData(bytes))[..16], place = FolderOf(path);
        var versions = VersionsOf(path);
        var newest = versions.FirstOrDefault();
        if (newest?.Hash == hash)
        {
            // Saved by hand after it was saved by itself: now it is one that the user wanted.
            if (kind == VersionKind.Saved && newest.Kind == VersionKind.Automatic) File.Move(newest.File, Path.Combine(place, NameOf(newest.Utc, kind, text.Length, hash)), overwrite: true);
            return;
        }
        // A file can have any date. In the list it comes where it was found.
        if (newest is not null && utc <= newest.Utc) utc = newest.Utc.AddMilliseconds(1);
        Directory.CreateDirectory(place);
        if (!File.Exists(Path.Combine(place, PathFile))) File.WriteAllText(Path.Combine(place, PathFile), path);
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true)) gzip.Write(bytes);
        string file = Path.Combine(place, NameOf(utc, kind, text.Length, hash));
        TextFile.WriteAtomic(file, packed.ToArray());
        versions.Insert(0, new DocumentVersion(file, utc, kind, text.Length, hash));
        foreach (var version in Superfluous(versions, DateTime.UtcNow, days)) File.Delete(version.File);
    }

    private static string NameOf(DateTime utc, VersionKind kind, int length, string hash) =>
        string.Create(CultureInfo.InvariantCulture, $"{utc.ToString(TimeFormat, CultureInfo.InvariantCulture)}_{Kinds[(int)kind]}_{length}_{hash}.md.gz");

    /// <summary>The versions of a document, newest first.</summary>
    public List<DocumentVersion> VersionsOf(string path) => VersionsIn(FolderOf(path));

    private static List<DocumentVersion> VersionsIn(string place)
    {
        var versions = new List<DocumentVersion>();
        if (!Directory.Exists(place)) return versions;
        foreach (string file in Directory.EnumerateFiles(place, "*.md.gz"))
            if (NamePattern().Match(Path.GetFileName(file)) is { Success: true } match
                && DateTime.TryParseExact(match.Groups[1].ValueSpan, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
                versions.Add(new DocumentVersion(file, utc, (VersionKind)Kinds.IndexOf(match.Groups[2].Value, StringComparison.Ordinal), int.Parse(match.Groups[3].ValueSpan, CultureInfo.InvariantCulture), match.Groups[4].Value));
        versions.Sort(static (a, b) => b.Utc.CompareTo(a.Utc));
        return versions;
    }

    /// <summary>The text of a version, or null when its file is gone or damaged.</summary>
    public static string? Read(DocumentVersion version)
    {
        try
        {
            using var gzip = new GZipStream(File.OpenRead(version.File), CompressionMode.Decompress);
            using var bytes = new MemoryStream();
            gzip.CopyTo(bytes);
            byte[] text = bytes.ToArray();
            return Convert.ToHexStringLower(SHA256.HashData(text)).StartsWith(version.Hash, StringComparison.Ordinal) ? Encoding.UTF8.GetString(text) : null;
        }
        catch (Exception e) when (IsFileError(e)) { return null; }
    }

    public static void Delete(DocumentVersion version)
    {
        try { File.Delete(version.File); }
        catch (Exception e) when (IsFileError(e)) { }
    }

    /// <summary>
    /// The versions that say little next to others. Of those that nobody asked for, one stays for five minutes. After a day one
    /// stays for an hour, and after a month one for a day.
    /// </summary>
    /// <param name="versions">Newest first.</param>
    public static List<DocumentVersion> Superfluous(IReadOnlyList<DocumentVersion> versions, DateTime now, int days)
    {
        var slots = new HashSet<(VersionKind Kind, long Length, long Slot)>();
        var result = new List<DocumentVersion>();
        foreach (var version in versions)
        {
            var age = now - version.Utc;
            var slot = age.TotalDays >= 30 ? TimeSpan.FromDays(1) : age.TotalDays >= 1 ? TimeSpan.FromHours(1) : version.Kind is VersionKind.Automatic or VersionKind.Found ? s_slot : TimeSpan.Zero;
            // What was never saved exists nowhere else.
            bool isOne = slot == TimeSpan.Zero || version.Kind == VersionKind.Unsaved || slots.Add((slot == s_slot ? version.Kind : default, slot.Ticks, version.Utc.Ticks / slot.Ticks));
            if (!isOne || days > 0 && age.TotalDays >= days) result.Add(version);
        }
        return result;
    }

    // ---- Documents ---------------------------------------------------------------------------------------------

    private IEnumerable<string> Places() => Directory.Exists(folder) ? Directory.GetDirectories(folder).Where(static p => File.Exists(Path.Combine(p, PathFile))) : [];

    /// <summary>All documents with old versions, also those whose file is gone.</summary>
    public List<string> Documents()
    {
        try { return [.. Places().Where(static p => VersionsIn(p).Count > 0).Select(static p => File.ReadAllText(Path.Combine(p, PathFile))).Where(p => Path.IsPathFullyQualified(p)).Order(StringComparer.CurrentCultureIgnoreCase)]; }
        catch (Exception e) when (IsFileError(e)) { return []; }
    }

    /// <summary>Lets the versions follow a file or folder that was renamed.</summary>
    public void Move(string from, string to)
    {
        foreach (string place in Places().ToList())
        {
            string path = File.ReadAllText(Path.Combine(place, PathFile));
            bool isInside = path.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            if (!isInside && !string.Equals(path, from, StringComparison.OrdinalIgnoreCase)) continue;
            string moved = isInside ? to + path[from.Length..] : to, target = FolderOf(moved);
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, PathFile), moved);
            if (target == place) continue;
            foreach (var version in VersionsIn(place)) File.Move(version.File, Path.Combine(target, Path.GetFileName(version.File)), overwrite: true);
            DeleteEmpty(place);
        }
    }

    private static void DeleteEmpty(string place)
    {
        if (Directory.EnumerateFileSystemEntries(place).Any(static e => Path.GetFileName(e) != PathFile)) return;
        File.Delete(Path.Combine(place, PathFile));
        Directory.Delete(place);
    }

    public long Size()
    {
        try { return Places().SelectMany(static p => VersionsIn(p)).Sum(static v => new FileInfo(v.File).Length); }
        catch (Exception e) when (IsFileError(e)) { return 0; }
    }

    /// <summary>Drops what is too old, and then the oldest versions until the rest is small enough.</summary>
    public void Clean(DateTime now, int days, long most)
    {
        var kept = new List<(DocumentVersion Version, bool IsNewest, long Size)>();
        foreach (string place in Places().ToList())
        {
            var versions = VersionsIn(place);
            foreach (var version in Superfluous(versions, now, days))
            {
                Delete(version);
                versions.Remove(version);
            }
            for (int i = 0; i < versions.Count; i++) kept.Add((versions[i], i == 0, new FileInfo(versions[i].File).Length));
        }
        long size = kept.Sum(static v => v.Size);
        foreach (var (version, _, length) in kept.OrderBy(static v => v.IsNewest).ThenBy(static v => v.Version.Utc))
        {
            if (size <= most) break;
            Delete(version);
            size -= length;
        }
        foreach (string place in Places().ToList()) DeleteEmpty(place);
    }

    /// <summary>Drops all versions of all documents, and nothing else that may lie there.</summary>
    public void Clear()
    {
        foreach (string place in Places().ToList())
        {
            foreach (var version in VersionsIn(place)) Delete(version);
            DeleteEmpty(place);
        }
    }
}
