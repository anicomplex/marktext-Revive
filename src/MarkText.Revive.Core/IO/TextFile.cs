using System.Security.Cryptography;
using System.Text;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Core.IO;

public enum LineEnding { Lf, CrLf }

/// <summary>How a document is stored on disk. Everything here round-trips when a file is opened and saved.</summary>
public sealed record FileFormat
{
    public string Encoding { get; init; } = "utf8";
    public bool HasBom { get; init; }
    public LineEnding LineEnding { get; init; } = LineEnding.Lf;

    /// <summary>Both kinds of line breaks occur. The document then keeps every "\r" as text, so each line keeps its own.</summary>
    public bool IsMixed { get; init; }
}

/// <summary>Identifies the content of a file at the time it was read or written, to notice changes made by others.</summary>
public readonly record struct DiskBaseline(bool Exists, long Length, DateTime WrittenUtc, string Hash)
{
    public static DiskBaseline Missing { get; } = new(false, 0, default, string.Empty);

    public bool IsUnchanged(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return !Exists;
        if (!Exists) return false;
        if (info.Length == Length && info.LastWriteTimeUtc == WrittenUtc) return true;
        // A touched file with the same bytes is no conflict.
        if (info.Length != Length) return false;
        using var stream = info.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream)) == Hash;
    }

    /// <summary>The same content with the date it has now, so that a file somebody only touched is not read again on every check.</summary>
    public DiskBaseline? Check(string path)
    {
        var written = File.GetLastWriteTimeUtc(path);
        return !IsUnchanged(path) ? null : Exists ? this with { WrittenUtc = written } : this;
    }
}

public sealed record LoadedFile(string Path, Rope Text, FileFormat Format, DiskBaseline Baseline);

public sealed class EncodingLossException(string encoding, string sample)
    : IOException($"Some characters ({sample}) cannot be represented in {encoding}.")
{
    public string EncodingName { get; } = encoding;
    public string Sample { get; } = sample;
}

public static class TextFile
{
    public static LoadedFile Load(string path, FileFormat? defaults = null, bool guessEncoding = true, bool normalizeLineEndings = false, string? encoding = null)
    {
        byte[] bytes;
        DateTime written;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
        {
            if (stream.Length > int.MaxValue / 2) throw new IOException("The file is too large.");
            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            written = File.GetLastWriteTimeUtc(stream.SafeFileHandle);
        }
        var baseline = new DiskBaseline(true, bytes.Length, written, Convert.ToHexString(SHA256.HashData(bytes)));
        var (text, format) = Decode(bytes, defaults ?? new FileFormat(), guessEncoding, normalizeLineEndings, encoding);
        return new LoadedFile(path, Rope.From(text), format, baseline);
    }

    public static (string Text, FileFormat Format) Decode(byte[] bytes, FileFormat defaults, bool guessEncoding = true, bool normalizeLineEndings = false, string? encoding = null)
    {
        var (id, bomLength) = encoding is null ? Encodings.Detect(bytes, guessEncoding) : (encoding, Encodings.BomLength(bytes, encoding));
        string text = Encodings.Get(id).GetString(bytes, bomLength, bytes.Length - bomLength);
        var (crlf, lf) = CountLineEndings(text);
        bool mixed = crlf > 0 && lf > 0 && !normalizeLineEndings;
        var format = new FileFormat
        {
            Encoding = id, HasBom = bomLength > 0, IsMixed = mixed,
            LineEnding = crlf == 0 && lf == 0 ? defaults.LineEnding : crlf > lf ? LineEnding.CrLf : LineEnding.Lf,
        };
        if (crlf > 0 && !mixed) text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        return (text, format);
    }

    private static (int CrLf, int Lf) CountLineEndings(string text)
    {
        int crlf = 0, lf = 0;
        for (int at = text.IndexOf('\n'); at >= 0; at = text.IndexOf('\n', at + 1))
        {
            if (at > 0 && text[at - 1] == '\r') crlf++;
            else lf++;
        }
        return (crlf, lf);
    }

    public static byte[] Encode(Rope text, FileFormat format)
    {
        var encoding = Encodings.Get(format.Encoding);
        string content = text.ToString();
        if (format is { LineEnding: LineEnding.CrLf, IsMixed: false }) content = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);
        byte[] bom = format.HasBom ? Encodings.Bom(format.Encoding) : [];
        byte[] result = new byte[bom.Length + encoding.GetByteCount(content)];
        bom.CopyTo(result, 0);
        encoding.GetBytes(content, result.AsSpan(bom.Length));
        // Legacy encodings replace what they cannot store without a word, which would destroy text.
        if (!Encodings.IsUnicode(format.Encoding) && encoding.GetString(result, bom.Length, result.Length - bom.Length) != content)
            throw new EncodingLossException(Encodings.NameOf(format.Encoding), LostCharacters(content, encoding));
        return result;
    }

    private static string LostCharacters(string content, Encoding encoding)
    {
        var lost = new List<string>();
        var seen = new HashSet<int>();
        foreach (var rune in content.EnumerateRunes())
        {
            if (!seen.Add(rune.Value)) continue;
            string s = rune.ToString();
            if (encoding.GetString(encoding.GetBytes(s)) == s) continue;
            lost.Add($"“{s}”");
            if (lost.Count == 8) break;
        }
        return string.Join(", ", lost);
    }

    /// <summary>
    /// Writes a complete new file next to the old one and swaps them, so a crash or a full disk never leaves half a document.
    /// </summary>
    public static DiskBaseline Save(string path, Rope text, FileFormat format) => WriteAtomic(path, Encode(text, format));

    public static DiskBaseline WriteAtomic(string path, byte[] bytes)
    {
        path = ResolveLink(Path.GetFullPath(path));
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Environment.ProcessId:x}{Random.Shared.Next():x}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) Swap(temporary, path);
            else File.Move(temporary, path);
        }
        catch
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
        return new DiskBaseline(true, bytes.Length, File.GetLastWriteTimeUtc(path), Convert.ToHexString(SHA256.HashData(bytes)));
    }

    private static void Swap(string temporary, string path)
    {
        if (OperatingSystem.IsWindows())
        {
            // ReplaceFile keeps the attributes, the access rights and the creation time of the original.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Replace(temporary, path, null, ignoreMetadataErrors: true);
                    return;
                }
                catch (IOException) when (attempt < 4)
                {
                    // Virus scanners and sync clients hold new files open for a moment.
                    Thread.Sleep(20 << attempt);
                }
                catch (IOException)
                {
                    break;
                }
            }
        }
        else File.SetUnixFileMode(temporary, File.GetUnixFileMode(path));
        File.Move(temporary, path, overwrite: true);
    }

    private static string ResolveLink(string path)
    {
        try { return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path; }
        catch (IOException) { return path; }
    }

    /// <summary>Applies the "trailing newlines" preference: 0 removes them, 1 keeps exactly one, other values change nothing.</summary>
    public static Rope AdjustTrailingNewlines(Rope text, int mode)
    {
        if (mode is not (0 or 1) || text.Length == 0) return text;
        int end = text.Length;
        while (end > 0 && text[end - 1] is '\n' or '\r') end--;
        string wanted = mode == 1 && end > 0 ? "\n" : string.Empty;
        return text.Length - end == wanted.Length ? text : text.Replace(end, text.Length - end, wanted);
    }

    private static readonly string[] s_markdownExtensions = [".markdown", ".mdown", ".mkdn", ".md", ".mkd", ".mdwn", ".mdtxt", ".mdtext", ".mdx", ".text", ".txt"];

    public static IReadOnlyList<string> MarkdownExtensions => s_markdownExtensions;

    public static bool IsMarkdown(string path) => s_markdownExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());
}
