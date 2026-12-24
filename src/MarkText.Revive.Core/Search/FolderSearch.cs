using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using MarkText.Revive.Core.IO;

namespace MarkText.Revive.Core.Search;

public sealed record FolderSearchOptions
{
    public IReadOnlyList<string> Exclusions { get; init; } = [];
    public long MaxFileSize { get; init; } = 32 << 20;
    public bool IncludeHidden { get; init; }
    public bool UseIgnoreFiles { get; init; } = true;
    public bool FollowLinks { get; init; } = true;
    public int MaxMatchesPerFile { get; init; } = 500;

    /// <summary>Parses sizes such as "50M" from the preferences.</summary>
    public static long ParseSize(string text, long fallback)
    {
        var match = Regex.Match(text.Trim(), @"^(\d+)\s*([KMG]?)B?$", RegexOptions.IgnoreCase);
        if (!match.Success || !long.TryParse(match.Groups[1].Value, out long size)) return fallback;
        return size << (match.Groups[2].Value.ToUpperInvariant() switch { "K" => 10, "M" => 20, "G" => 30, _ => 0 });
    }
}

/// <param name="Preview">The line of the match, shortened around it when it is long.</param>
public readonly record struct LineMatch(int Line, int Start, int Length, string Preview, int PreviewStart);

public sealed record FileMatches(string Path, IReadOnlyList<LineMatch> Matches);

public static class FolderSearch
{
    /// <summary>Reports files as they are found. The callback runs on worker threads.</summary>
    public static void Run(string root, SearchQuery query, FolderSearchOptions options, Action<FileMatches> report, CancellationToken cancellation)
    {
        var search = new TextSearch(query);
        if (search.Error is not null || query.Pattern.Length == 0) return;
        Parallel.ForEach(Partitioner.Create(Files(root, options, cancellation), EnumerablePartitionerOptions.NoBuffering),
            new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, path =>
            {
                if (SearchFile(path, search, options, cancellation) is { } found) report(found);
            });
    }

    private static FileMatches? SearchFile(string path, TextSearch search, FolderSearchOptions options, CancellationToken cancellation)
    {
        string text;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > options.MaxFileSize || info.Length == 0) return null;
            byte[] bytes = File.ReadAllBytes(path);
            text = TextFile.Decode(bytes, new FileFormat()).Text;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        var matches = search.FindAll(text, cancellation, options.MaxMatchesPerFile);
        if (matches.Count == 0) return null;
        var lines = new List<LineMatch>(matches.Count);
        int line = 0, scanned = 0;
        foreach (var match in matches)
        {
            line += text.AsSpan(scanned, match.Start - scanned).Count('\n');
            scanned = match.Start;
            int start = match.Start == 0 ? 0 : text.LastIndexOf('\n', match.Start - 1) + 1, end = text.IndexOf('\n', match.Start);
            if (end < 0) end = text.Length;
            int from = Math.Max(start, match.Start - 40), to = Math.Min(end, match.Start + Math.Min(match.Length, 200) + 160);
            string preview = text[from..to].TrimEnd('\r');
            int trimmed = preview.Length - preview.TrimStart().Length;
            if (from > start || trimmed > match.Start - from) trimmed = 0;
            lines.Add(new LineMatch(line, match.Start - start, match.Length, (from > start ? "…" : "") + preview[trimmed..], match.Start - from - trimmed + (from > start ? 1 : 0)));
        }
        return new FileMatches(path, lines);
    }

    /// <summary>Markdown files below a folder, skipping hidden, excluded and ignored ones.</summary>
    public static IEnumerable<string> Files(string root, FolderSearchOptions options, CancellationToken cancellation)
    {
        var excluded = options.Exclusions.Where(static e => e.Length > 0).Select(static e => new GlobPattern(e)).ToArray();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<(string Path, IgnoreRules? Rules)>();
        stack.Push((root, null));
        while (stack.Count > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            var (folder, rules) = stack.Pop();
            if (options.UseIgnoreFiles)
            {
                rules = IgnoreRules.Read(Path.Combine(folder, ".gitignore"), folder, rules);
                rules = IgnoreRules.Read(Path.Combine(folder, ".ignore"), folder, rules);
            }
            FileSystemInfo[] entries;
            try { entries = new DirectoryInfo(folder).GetFileSystemInfos(); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            foreach (var entry in entries)
            {
                bool isFolder = entry is DirectoryInfo;
                if (!options.IncludeHidden && (entry.Name.StartsWith('.') || entry.Attributes.HasFlag(FileAttributes.Hidden))) continue;
                string relative = Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
                if (Array.Exists(excluded, e => e.Matches(relative, isFolder)) || rules?.IsIgnored(entry.FullName, isFolder) == true) continue;
                if (!isFolder)
                {
                    if (TextFile.IsMarkdown(entry.Name)) yield return entry.FullName;
                    continue;
                }
                if (entry.LinkTarget is not null)
                {
                    if (!options.FollowLinks || entry.ResolveLinkTarget(true) is not { Exists: true } target || !visited.Add(target.FullName)) continue;
                }
                else if (!visited.Add(entry.FullName)) continue;
                stack.Push((entry.FullName, rules));
            }
        }
    }

    private sealed class IgnoreRules(string folder, List<GlobPattern> patterns, IgnoreRules? parent)
    {
        public static IgnoreRules? Read(string path, string folder, IgnoreRules? parent)
        {
            try
            {
                if (!File.Exists(path)) return parent;
                var patterns = File.ReadLines(path).Select(static l => l.TrimEnd()).Where(static l => l.Length > 0 && l[0] != '#').Select(static l => new GlobPattern(l)).ToList();
                return patterns.Count == 0 ? parent : new IgnoreRules(folder, patterns, parent);
            }
            catch (IOException) { return parent; }
        }

        public bool IsIgnored(string path, bool isFolder)
        {
            for (var rules = this; rules is not null; rules = rules.Parent)
            {
                string relative = Path.GetRelativePath(rules.Folder, path).Replace('\\', '/');
                for (int i = rules.Patterns.Count - 1; i >= 0; i--)
                    if (rules.Patterns[i].Matches(relative, isFolder)) return !rules.Patterns[i].IsNegated;
            }
            return false;
        }

        private string Folder { get; } = folder;
        private List<GlobPattern> Patterns { get; } = patterns;
        private IgnoreRules? Parent { get; } = parent;
    }
}

/// <summary>A pattern in the notation of .gitignore files, for relative paths with forward slashes.</summary>
public sealed class GlobPattern
{
    private readonly Regex _regex;
    private readonly bool _foldersOnly;

    public GlobPattern(string pattern)
    {
        IsNegated = pattern.StartsWith('!');
        if (IsNegated) pattern = pattern[1..];
        _foldersOnly = pattern.EndsWith('/');
        pattern = pattern.TrimEnd('/');
        bool anchored = pattern.Contains('/');
        string body = Regex.Escape(pattern.TrimStart('/')).Replace(@"\*\*/", "(?:.*/)?").Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]").Replace(@"\[", "[").Replace(@"\]", "]");
        var flags = OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None;
        try { _regex = new Regex((anchored ? "^" : "(?:^|/)") + body.Replace("[!", "[^") + "$", flags); }
        // A bracket that is never closed stands for itself.
        catch (ArgumentException) { _regex = new Regex((anchored ? "^" : "(?:^|/)") + Regex.Escape(pattern) + "$", flags); }
    }

    public bool IsNegated { get; }
    public bool Matches(string relative, bool isFolder) => (isFolder || !_foldersOnly) && _regex.IsMatch(relative);
}
