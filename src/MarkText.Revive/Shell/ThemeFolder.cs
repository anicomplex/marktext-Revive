using System.Globalization;

namespace MarkText.Revive.Shell;

/// <summary>Themes for Typora that are on this computer: in the data folder, and in the one of Typora when it is installed.</summary>
internal sealed class ThemeFolder(string folder)
{
    private static readonly HashSet<string> s_parts = new(StringComparer.OrdinalIgnoreCase) { ".css", ".ttf", ".otf", ".ttc", ".woff", ".woff2", ".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp", ".txt", ".md" };
    private const long MostBytes = 300_000_000;

    /// <summary>Where Typora keeps its own.</summary>
    public string Typora { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Typora", "themes");

    /// <summary>Names with their identifiers. A theme in the own folder goes before one of Typora with the same name.</summary>
    public List<(string Id, string Name)> All
    {
        get
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string place in (string[])[folder, Typora])
            {
                try
                {
                    if (!Directory.Exists(place)) continue;
                    // These two hold additions of the user to the themes and are none themselves.
                    foreach (string file in Directory.EnumerateFiles(place, "*.css"))
                        if (Path.GetFileNameWithoutExtension(file) is { Length: > 0 } name && !name.EndsWith(".user", StringComparison.OrdinalIgnoreCase)) names.Add(name);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return [.. names.Order(StringComparer.CurrentCultureIgnoreCase).Select(static n => (Theme.TyporaPrefix + n, CultureInfo.InvariantCulture.TextInfo.ToTitleCase(n.Replace('-', ' ').Replace('_', ' '))))];
        }
    }

    public string? FileOf(string id)
    {
        string name = id[Theme.TyporaPrefix.Length..];
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        return Array.Find([Path.Combine(folder, name + ".css"), Path.Combine(Typora, name + ".css")], File.Exists);
    }

    public DateTime TimeOf(string id) => id.StartsWith(Theme.TyporaPrefix, StringComparison.Ordinal) && FileOf(id) is { } file ? File.GetLastWriteTimeUtc(file) : default;

    public string Create()
    {
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Copies a theme with the folders that its style sheet speaks of. Returns the identifier.</summary>
    public string Import(string file)
    {
        string source = Path.GetDirectoryName(Path.GetFullPath(file))!, name = Path.GetFileName(file);
        Create();
        if (string.Equals(Path.TrimEndingDirectorySeparator(source), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), StringComparison.OrdinalIgnoreCase)) return Theme.TyporaPrefix + Path.GetFileNameWithoutExtension(name);
        string css = File.ReadAllText(file);
        long left = MostBytes;
        foreach (string directory in Directory.EnumerateDirectories(source))
        {
            string part = Path.GetFileName(directory);
            if (css.Contains(part + "/", StringComparison.OrdinalIgnoreCase)) Copy(new DirectoryInfo(directory), Path.Combine(folder, part), 0);
        }
        File.Copy(file, Path.Combine(folder, name), overwrite: true);
        return Theme.TyporaPrefix + Path.GetFileNameWithoutExtension(name);

        void Copy(DirectoryInfo from, string to, int depth)
        {
            if (depth > 6 || from.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            Directory.CreateDirectory(to);
            foreach (var part in from.EnumerateFiles())
            {
                if (!s_parts.Contains(part.Extension) || (left -= part.Length) < 0) continue;
                part.CopyTo(Path.Combine(to, part.Name), overwrite: true);
            }
            foreach (var inner in from.EnumerateDirectories()) Copy(inner, Path.Combine(to, inner.Name), depth + 1);
        }
    }
}
