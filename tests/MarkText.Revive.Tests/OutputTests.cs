using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MarkText.Revive.Core.Export;
using MarkText.Revive.Core.Html;
using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Search;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Tests;

/// <summary>What leaves the editor: clipboard, HTML, PDF and Pandoc.</summary>
public class OutputTests
{
    // ---- Clipboard ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("<p>plain</p>")]
    [InlineData("<p>中文与 😀 emoji</p>")]
    public void TheClipboardHeaderCountsBytes(string html)
    {
        byte[] data = Encoding.UTF8.GetBytes(ClipboardHtml.Wrap(html, false));
        string text = Encoding.UTF8.GetString(data);
        int Offset(string name) => int.Parse(Regex.Match(text, name + ":(\\d+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(html, Encoding.UTF8.GetString(data, Offset("StartFragment"), Offset("EndFragment") - Offset("StartFragment")));
        Assert.StartsWith("<html>", Encoding.UTF8.GetString(data, Offset("StartHTML"), 20), StringComparison.Ordinal);
        Assert.Equal(data.Length, Offset("EndHTML"));
        Assert.Equal(html, ClipboardHtml.Unwrap(text));
        Assert.False(ClipboardHtml.HasMarkdownSource(text));
        Assert.True(ClipboardHtml.HasMarkdownSource(ClipboardHtml.Wrap(html, true)));
    }

    [Fact]
    public void PastedTextIsRecognized()
    {
        Assert.True(ClipboardHtml.IsUrl("https://example.com/a?b=c"));
        Assert.False(ClipboardHtml.IsUrl("see https://example.com"));
        Assert.False(ClipboardHtml.IsUrl("file:///c:/secret"));
        Assert.True(ClipboardHtml.IsTable(" <table><tr><td>1</td></tr></table>\n"));
        Assert.False(ClipboardHtml.IsTable("<table><tr><td>1</td></tr></table><p>x</p><table></table>"));
        Assert.True(ClipboardHtml.IsSourceCode("<meta charset='utf-8'><div style=\"color: #000;white-space: pre;\"><div><span>int a;</span></div></div>"));
        Assert.False(ClipboardHtml.IsSourceCode("<div><p>text</p></div>"));
    }

    // ---- Search patterns ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("*.md", "a/b.md", false, true)]
    [InlineData("*.md", "a/b.txt", false, false)]
    [InlineData("build/", "a/build", true, true)]
    [InlineData("build/", "a/build", false, false)]
    [InlineData("/build", "a/build", true, false)]
    [InlineData("docs/**/x.md", "docs/a/b/x.md", false, true)]
    [InlineData("docs/**/x.md", "docs/x.md", false, true)]
    [InlineData("docs/*.md", "docs/a/x.md", false, false)]
    [InlineData("n[!0-9].md", "nx.md", false, true)]
    [InlineData("n[!0-9].md", "n1.md", false, false)]
    [InlineData("a[b", "a[b", false, true)]
    [InlineData("?.md", "ab.md", false, false)]
    public void PatternsWorkAsInGit(string pattern, string path, bool isFolder, bool matches) => Assert.Equal(matches, new GlobPattern(pattern).Matches(path, isFolder));

    // ---- HTML --------------------------------------------------------------------------------------------------

    private static string Export(string markdown, ExportSettings? settings = null, HtmlExportOptions? options = null)
    {
        var document = new MarkdownDocument(new TextDocument(Rope.From(markdown)), MarkdownOptions.Default);
        return HtmlExport.Build(document.Text, document.Blocks, options ?? new HtmlExportOptions { Settings = settings ?? new ExportSettings(), Syntax = MarkdownOptions.Default, Title = "A <b> & c" });
    }

    private static string Body(string html) => html[(html.IndexOf("<article", StringComparison.Ordinal))..];

    [Fact]
    public void ExportedPagesNeedNothingElse()
    {
        string html = Export("# Title\n\nText <script>alert(1)</script> <img src=x onerror=alert(1)>\n\n$$\nx^2\n$$\n\n```js\nlet a = 1 < 2\n```\n");
        Assert.Contains("<title>A &lt;b&gt; &amp; c</title>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"(?i)(<link|@import|url\(\s*['""]?https?:)", html);
        Assert.Contains("<math", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"token keyword\">let</span>", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"token operator\">&lt;</span>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void StyleSettingsCannotLeaveTheStyleSheet()
    {
        string html = Export("x", new ExportSettings { FontSettingsOverwrite = true, FontFamily = "A\"</style><script>x" });
        Assert.DoesNotContain("<script", Body(html), StringComparison.Ordinal);
        Assert.Equal(html.IndexOf("</style>", StringComparison.Ordinal), html.LastIndexOf("</style>", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("# a\n\n## b\n\n### c\n\n## d\n\n# e\n")]
    [InlineData("### a\n\n# b\n\n### c\n\n## d\n\n#### e\n\n# f\n")]
    [InlineData("## a\n")]
    public void TheTableOfContentsIsWellFormed(string headings)
    {
        string html = Export("[TOC]\n\n" + headings);
        var match = Regex.Match(html, "<div class=\"toc-container\">.*?</ul></div>", RegexOptions.Singleline);
        Assert.True(match.Success);
        var toc = XElement.Parse(match.Value);
        Assert.Equal(headings.Split('\n').Count(static l => l.StartsWith('#')), toc.Descendants("a").Count());
        Assert.All(toc.Descendants("ul"), static list => Assert.All(list.Elements(), static item => Assert.Equal("li", item.Name.LocalName)));
        Assert.All(toc.Descendants("a"), link => Assert.Contains($"id=\"{link.Attribute("href")!.Value[1..]}\"", html, StringComparison.Ordinal));
    }

    [Fact]
    public void LocalAddressesWorkFromAnotherFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "with space");
        var options = new HtmlExportOptions { Settings = new ExportSettings(), Syntax = MarkdownOptions.Default, DocumentFolder = folder, OutputFolder = folder };
        const string Source = "![a](pics/a%20b.png) [web](https://example.com/x) [here](#y)\n";
        Assert.Contains("src=\"pics/a%20b.png\"", Export(Source, options: options), StringComparison.Ordinal);
        string moved = Export(Source, options: options with { OutputFolder = Path.GetTempPath() });
        Assert.Contains($"src=\"{new Uri(Path.Combine(folder, "pics", "a b.png")).AbsoluteUri}\"", moved, StringComparison.Ordinal);
        Assert.Contains("href=\"https://example.com/x\"", moved, StringComparison.Ordinal);
        Assert.Contains("href=\"#y\"", moved, StringComparison.Ordinal);
    }

    // ---- PDF ---------------------------------------------------------------------------------------------------

    [Fact]
    public void ThePdfTableOfObjectsIsRight()
    {
        var stream = new MemoryStream();
        var pdf = new PdfFile(stream);
        int later = pdf.Reserve(), first = pdf.Write("<</Type/Catalog>>"), data = pdf.WriteStream("/Kind/Test", "some bytes"u8);
        pdf.Write("<</Title" + PdfFile.Text("(a\\b)") + ">>", later);
        pdf.Finish(first, later);
        byte[] bytes = stream.ToArray();
        string text = Encoding.Latin1.GetString(bytes);
        int table = int.Parse(Regex.Match(text, @"startxref\n(\d+)\n%%EOF\n$").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("xref\n0 4\n", text.Substring(table, 9));
        for (int id = 1; id <= 3; id++)
        {
            string entry = text.Substring(table + 9 + 20 * id, 20);
            Assert.EndsWith(" 00000 n \n", entry, StringComparison.Ordinal);
            Assert.StartsWith($"{id} 0 obj\n", text[int.Parse(entry[..10], System.Globalization.CultureInfo.InvariantCulture)..], StringComparison.Ordinal);
        }
        var packed = Regex.Match(text, @"/Kind/Test/Filter/FlateDecode/Length (\d+)>>\nstream\n");
        using var zlib = new ZLibStream(new MemoryStream(bytes, packed.Index + packed.Length, int.Parse(packed.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)), CompressionMode.Decompress);
        Assert.Equal("some bytes", new StreamReader(zlib).ReadToEnd());
        Assert.Equal(3, data);
        Assert.Contains(@"(\(a\\b\))", text, StringComparison.Ordinal);
    }

    [Fact]
    public void PdfValuesDoNotDependOnTheLanguage()
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            Assert.Equal("1.5", PdfFile.Number(1.5));
            Assert.Equal("0", PdfFile.Number(-0.00001));
            Assert.Equal("0.0001", PdfFile.Number(0.0001));
            Assert.Equal("0", PdfFile.Number(double.NaN));
            Assert.Equal("<FEFF4E2DD83DDE00>", PdfFile.Text("中😀"));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void FontsAreCutToTheGlyphsInUse()
    {
        byte[] font = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Data", "DejaVuSansMono.ttf"));
        byte[] cut = TrueTypeSubset.Create(font, 0, [36, 37, 200])!;
        Assert.InRange(cut.Length, 1000, font.Length / 5);
        // Every table lies inside of the file, on a multiple of four, and has the right checksum.
        int count = BinaryPrimitives.ReadUInt16BigEndian(cut.AsSpan(4));
        for (int i = 0; i < count; i++)
        {
            var entry = cut.AsSpan(12 + 16 * i, 16);
            string tag = Encoding.ASCII.GetString(entry[..4]);
            int offset = BinaryPrimitives.ReadInt32BigEndian(entry[8..]), length = BinaryPrimitives.ReadInt32BigEndian(entry[12..]);
            Assert.Equal(0, offset % 4);
            Assert.InRange(offset + length, 0, cut.Length);
            uint sum = 0;
            for (int at = 0; at < length; at += 4)
            {
                Span<byte> word = stackalloc byte[4];
                word.Clear();
                cut.AsSpan(offset + at, Math.Min(4, length - at)).CopyTo(word);
                sum += BinaryPrimitives.ReadUInt32BigEndian(word);
            }
            if (tag != "head") Assert.True(sum == BinaryPrimitives.ReadUInt32BigEndian(entry[4..]), tag);
        }
        Assert.Null(TrueTypeSubset.Create(font.AsSpan(0, 300).ToArray(), 0, [36]));
        Assert.Null(TrueTypeSubset.Create([1, 2, 3], 0, [36]));
    }

    // ---- Pandoc ------------------------------------------------------------------------------------------------

    [Fact]
    public void PandocReadsWhatTheEditorShows()
    {
        Assert.StartsWith("gfm", Pandoc.Reader(MarkdownOptions.Default, null), StringComparison.Ordinal);
        Assert.StartsWith("markdown", Pandoc.Reader(MarkdownOptions.Default with { TexMathSingleBackslash = true }, null), StringComparison.Ordinal);
        Assert.Contains("+tex_math_single_backslash", Pandoc.Reader(MarkdownOptions.Default with { TexMathSingleBackslash = true }, null), StringComparison.Ordinal);
        Assert.Contains("+superscript+subscript", Pandoc.Reader(MarkdownOptions.Default with { SuperSubScript = true }, null), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(7, 5)]
    [InlineData(300, 700)]
    public void PicturesHaveEveryPixel(int width, int height)
    {
        byte[] pixels = new byte[4 * width * height];
        var random = new Random(1);
        for (int i = 0; i < pixels.Length; i++) pixels[i] = i / 4 % 50 < 25 ? (byte)(i / 900) : (byte)random.Next(256);
        using var stream = new MemoryStream();
        using (var png = new PngWriter(stream, width, height, 2))
        {
            for (int y = 0; y < height; y += 3) png.Write(pixels.AsSpan(4 * width * y), 4 * width, Math.Min(3, height - y));
            png.Finish();
        }

        // Read again by the rules of the format.
        byte[] file = stream.ToArray();
        var data = new MemoryStream();
        var names = new List<string>();
        for (int at = 8; at < file.Length;)
        {
            int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            names.Add(System.Text.Encoding.ASCII.GetString(file, at + 4, 4));
            uint sum = uint.MaxValue;
            foreach (byte value in file.AsSpan(at + 4, length + 4))
            {
                sum ^= value;
                for (int bit = 0; bit < 8; bit++) sum = (sum & 1) != 0 ? 0xEDB88320 ^ sum >> 1 : sum >> 1;
            }
            Assert.Equal(~sum, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 8 + length)));
            if (names[^1] == "IDAT") data.Write(file, at + 8, length);
            at += length + 12;
        }
        Assert.Equal(("IHDR", "IEND"), (names[0], names[^1]));
        data.Position = 0;
        using var unpacked = new System.IO.Compression.ZLibStream(data, System.IO.Compression.CompressionMode.Decompress);
        byte[] above = new byte[3 * width], row = new byte[3 * width];
        for (int y = 0; y < height; y++)
        {
            int filter = unpacked.ReadByte();
            unpacked.ReadExactly(row);
            for (int i = 0; i < row.Length; i++)
            {
                row[i] += filter switch { 0 => 0, 1 => i < 3 ? (byte)0 : row[i - 3], 2 => above[i], _ => throw new InvalidDataException() };
                Assert.Equal(pixels[4 * (width * y + i / 3) + 2 - i % 3], row[i]);
            }
            (above, row) = (row, above);
        }
        Assert.Equal(-1, unpacked.ReadByte());
    }

    [Fact]
    public void PresetsComeBackAndKnowTheirFiles()
    {
        string folder = Directory.CreateTempSubdirectory("revive-presets-").FullName, file = Path.Combine(folder, "presets.json"), document = Path.Combine(folder, "a.b.md");
        try
        {
            var presets = new ExportPresets(file);
            var preset = new ExportPreset { Name = "微信", Format = ExportFormat.Image, Settings = new ExportSettings { ImageWidth = 600, Folder = ".", After = "open" } };
            presets.Set(preset);
            Assert.Equal(Path.Combine(folder, "a.b.png"), preset.PathFor(document));
            Assert.Null(preset.PathFor(null));
            Assert.Null((preset with { Settings = new ExportSettings() }).PathFor(document));
            preset.Remember(Path.Combine(folder, "a.b.png"));
            presets.Save();
            var read = Assert.Single(new ExportPresets(file).Items);
            Assert.Equal((preset.Name, preset.Format, preset.Settings), (read.Name, read.Format, read.Settings));
            Assert.True(read.HasWritten(Path.Combine(folder, "a.b.png")) && !read.HasWritten(document));
            presets.Set(new ExportPreset { Name = "微信", Format = ExportFormat.Pdf });
            Assert.Equal(ExportFormat.Pdf, Assert.Single(new ExportPresets(file).Items).Format);

            // A damaged file is kept, and does not keep anything from starting.
            File.WriteAllText(file, "[{");
            Assert.Empty(new ExportPresets(file).Items);
            Assert.True(File.Exists(file + ".broken"));
        }
        finally { Directory.Delete(folder, true); }
    }
}
