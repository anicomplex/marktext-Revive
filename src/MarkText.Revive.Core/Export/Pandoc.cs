using System.Diagnostics;
using System.Text;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Export;

/// <param name="Label">Name of the format, which is not translated.</param>
/// <param name="LinksMedia">Pictures cannot be inside of the file and are copied next to it.</param>
public sealed record PandocFormat(string Label, string Target, string Extension, bool LinksMedia = false);

/// <summary>Converts documents with the Pandoc that the user installed.</summary>
public static class Pandoc
{
    public static readonly PandocFormat[] Formats =
    [
        new("Word", "docx", ".docx"), new("OpenDocument", "odt", ".odt"), new("RTF", "rtf", ".rtf"), new("EPUB", "epub3", ".epub"),
        new("LaTeX", "latex", ".tex", true), new("reStructuredText", "rst", ".rst", true), new("Org", "org", ".org", true), new("MediaWiki", "mediawiki", ".wiki", true), new("Textile", "textile", ".textile", true),
    ];

    /// <summary>Extensions of files that Pandoc turns into Markdown.</summary>
    public static readonly string[] ImportExtensions = [".html", ".docx", ".odt", ".latex", ".tex", ".ltx", ".rst", ".rest", ".org", ".wiki", ".dokuwiki", ".textile", ".opml", ".epub"];

    private static readonly HashSet<string> s_commonMark =
    [
        "all_symbols_escapable", "backtick_code_blocks", "escaped_line_breaks", "fenced_code_blocks", "intraword_underscores", "lists_without_preceding_blankline", "shortcut_reference_links", "space_in_atx_header", "startnum",
    ];

    private static (Dictionary<string, bool> Gfm, Dictionary<string, bool> Markdown)? s_extensions;

    /// <summary>The program that would run, or null. The installer does not always add itself to the search path.</summary>
    public static string? Find()
    {
        if (Environment.GetEnvironmentVariable("MARKTEXT_PANDOC") is { Length: > 0 } chosen && File.Exists(chosen)) return chosen;
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (string root in (string[])["ProgramFiles", "ProgramFiles(x86)", "LOCALAPPDATA"])
            if (Environment.GetEnvironmentVariable(root) is { Length: > 0 } folder) folders.Add(Path.Combine(folder, "Pandoc"));
        string name = OperatingSystem.IsWindows() ? "pandoc.exe" : "pandoc";
        foreach (string folder in folders)
        {
            try
            {
                string path = Path.Combine(folder.Trim('"'), name);
                if (Path.IsPathRooted(path) && File.Exists(path)) return path;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    private static async Task<(string Output, string Errors)> RunAsync(string program, IEnumerable<string> arguments, string? input, string? folder, bool isOnline)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false), WorkingDirectory = folder ?? "",
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        // Pandoc fetches remote pictures unasked and has no switch against it, but it honours a proxy that is not there.
        if (!isOnline) foreach (string variable in (string[])["http_proxy", "https_proxy"]) start.Environment[variable] = "http://127.0.0.1:9";
        using var process = Process.Start(start) ?? throw new IOException(program);
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        // A program that ends early does not read its input.
        try
        {
            if (input is not null) await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
        }
        catch (IOException) { }
        await process.WaitForExitAsync();
        string message = (await errors).Trim();
        if (process.ExitCode != 0) throw new IOException(message.Length > 0 ? message : $"pandoc: {process.ExitCode}");
        return (await output, message);
    }

    private static async Task<Dictionary<string, bool>> ListAsync(string program, string format)
    {
        var result = new Dictionary<string, bool>();
        string output = (await RunAsync(program, [$"--list-extensions={format}"], null, null, false)).Output;
        foreach (string line in output.Split('\n', StringSplitOptions.TrimEntries)) if (line is ['+' or '-', _, ..]) result[line[1..]] = line[0] == '+';
        return result;
    }

    public static async Task<string> ImportAsync(string program, string path, bool isOnline) => (await RunAsync(program, ["-s", path, "-t", "markdown"], null, Path.GetDirectoryName(path), isOnline)).Output;

    /// <returns>Warnings of a successful conversion.</returns>
    public static async Task<string> ExportAsync(string program, PandocFormat format, string markdown, string output, string? folder, MarkdownOptions options, string title, string language, bool isOnline)
    {
        if (s_extensions is null)
        {
            // Without the lists every reader keeps its defaults.
            try { s_extensions = (await ListAsync(program, "gfm"), await ListAsync(program, "markdown")); }
            catch (IOException) { }
        }
        var arguments = new List<string> { "-f", Reader(options, s_extensions), "-t", format.Target, "-s", $"--metadata=title:{title}", $"--metadata=lang:{Language(language)}" };
        if (format.LinksMedia)
        {
            arguments.Add("--extract-media=.");
            if (folder is not null) arguments.Add("--resource-path=" + folder);
        }
        arguments.AddRange(["-o", output]);
        return (await RunAsync(program, arguments, markdown, format.LinksMedia ? Path.GetDirectoryName(output) : folder, isOnline)).Errors;
    }

    /// <summary>The input format that reads a document the way the editor does.</summary>
    public static string Reader(MarkdownOptions options, (Dictionary<string, bool> Gfm, Dictionary<string, bool> Markdown)? known)
    {
        var flags = new StringBuilder();
        if (options.TexMathSingleBackslash || options.TexMathDoubleBackslash)
        {
            // Only "markdown" knows these formulas. Everything else is switched to what "gfm" does.
            foreach (var (name, isOn) in known?.Markdown ?? [])
            {
                bool wanted = name switch
                {
                    "superscript" or "subscript" => options.SuperSubScript,
                    "alerts" => options.GitHubAlerts,
                    "footnotes" => options.Footnotes,
                    "tex_math_dollars" => options.TexMathDollars,
                    "tex_math_single_backslash" => options.TexMathSingleBackslash,
                    "tex_math_double_backslash" => options.TexMathDoubleBackslash,
                    _ => s_commonMark.Contains(name) || known!.Value.Gfm.GetValueOrDefault(name),
                };
                if (wanted != isOn) flags.Append(wanted ? '+' : '-').Append(name);
            }
            if (known is null)
            {
                if (!options.TexMathDollars) flags.Append("-tex_math_dollars");
                if (options.TexMathSingleBackslash) flags.Append("+tex_math_single_backslash");
                if (options.TexMathDoubleBackslash) flags.Append("+tex_math_double_backslash");
            }
            return "markdown" + flags;
        }
        if (known?.Gfm.ContainsKey("alerts") == true) flags.Append(options.GitHubAlerts ? "+alerts" : "-alerts");
        if (options.SuperSubScript) flags.Append("+superscript+subscript");
        if (!options.Footnotes) flags.Append("-footnotes");
        if (!options.TexMathDollars) flags.Append("-tex_math_dollars");
        if (known?.Gfm.ContainsKey("tex_math_gfm") == true) flags.Append(options.TexMathGfm ? "+tex_math_gfm" : "-tex_math_gfm");
        return "gfm" + flags;
    }

    private static string Language(string locale) => locale switch { "zh-CN" => "zh-Hans", "zh-TW" => "zh-Hant", _ => locale };
}
