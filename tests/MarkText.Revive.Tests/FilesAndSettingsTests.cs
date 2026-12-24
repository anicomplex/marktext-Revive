using System.Text;
using MarkText.Revive.Core.Highlighting;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Core.Search;
using MarkText.Revive.Core.Settings;
using MarkText.Revive.Core.Text;
using MarkText.Revive.Core.Theming;

namespace MarkText.Revive.Tests;

public sealed class FilesAndSettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("marktext-revive").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private string File_(string name, byte[] content)
    {
        string path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    private static readonly UTF8Encoding s_utf8 = new(false);

    [Theory]
    [InlineData("# a\n\n\n\ntext  \n* x\n")]
    [InlineData("# a\r\n\r\ntext\r\n")]
    [InlineData("mixed\r\nlines\nhere\r\n")]
    [InlineData("no newline")]
    [InlineData("")]
    [InlineData("lone\rreturn\n")]
    [InlineData("\uFEFFwith a mark\n")]
    [InlineData("汉字与 emoji 😀\r\n")]
    public void OpeningAndSavingKeepsEveryByte(string content)
    {
        byte[] bytes = s_utf8.GetBytes(content);
        string path = File_("a.md", bytes);
        var loaded = TextFile.Load(path);
        TextFile.Save(path, loaded.Text, loaded.Format);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(["a.md"], Directory.EnumerateFileSystemEntries(_folder).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("gb18030", "这是一个用来测试编码检测的中文文档，内容足够长。\n第二行也是中文。")]
    [InlineData("big5", "這是一個用來測試編碼偵測的中文文件，內容足夠長。\n第二行也是中文。")]
    [InlineData("shiftjis", "これは文字コードの検出を確認するための日本語の文章です。\nカタカナもあります。")]
    [InlineData("eucjp", "これは文字コードの検出を確認するための日本語の文章です。\nカタカナもあります。")]
    [InlineData("euckr", "이것은 문자 인코딩 감지를 확인하기 위한 한국어 문서입니다.\n두 번째 줄입니다.")]
    [InlineData("utf16le", "Plain text and 中文 mixed together")]
    [InlineData("utf8", "Ünïcödé text")]
    public void LegacyEncodingsAreDetectedAndKept(string encoding, string content)
    {
        byte[] bytes = Encodings.Get(encoding).GetBytes(content);
        var (text, format) = TextFile.Decode(bytes, new FileFormat());
        Assert.Equal(encoding, format.Encoding);
        Assert.Equal(content, text);
        Assert.Equal(bytes, TextFile.Encode(Rope.From(text), format));
    }

    [Fact]
    public void SavingRefusesToLoseCharacters()
    {
        string path = File_("a.md", Encodings.Get("gb18030").GetBytes("中文"));
        var error = Assert.Throws<EncodingLossException>(() => TextFile.Save(path, Rope.From("caf\u00e9 \U0001F600"), new FileFormat { Encoding = "big5" }));
        Assert.Contains("\U0001F600", error.Sample);
        Assert.Equal("中文", Encodings.Get("gb18030").GetString(File.ReadAllBytes(path)));
    }

    [Fact]
    public void ChangesByOthersAreNoticed()
    {
        string path = File_("a.md", s_utf8.GetBytes("one"));
        var baseline = TextFile.Load(path).Baseline;
        Assert.True(baseline.IsUnchanged(path));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
        Assert.True(baseline.IsUnchanged(path));
        File.WriteAllText(path, "two");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(6));
        Assert.False(baseline.IsUnchanged(path));
        File.Delete(path);
        Assert.False(baseline.IsUnchanged(path));
    }

    [Theory]
    [InlineData("a\n\n\n", 1, "a\n")]
    [InlineData("a", 1, "a\n")]
    [InlineData("a\n\n", 0, "a")]
    [InlineData("a\n\n", 2, "a\n\n")]
    [InlineData("\n", 1, "")]
    public void TrailingNewlinesFollowThePreference(string text, int mode, string expected) =>
        Assert.Equal(expected, TextFile.AdjustTrailingNewlines(Rope.From(text), mode).ToString());

    [Fact]
    public void DraftsSurviveALostSession()
    {
        var store = new SessionStore(_folder);
        var tab = new SessionTab("t1", null, "Untitled-1", new FileFormat(), true, 3, 0, DiskBaseline.Missing);
        store.SaveDraft(tab, Rope.From("unsaved\ntext 汉字"));
        var session = Assert.Single(new SessionStore(_folder).Load());
        Assert.Equal("t1", Assert.Single(session.Tabs).Id);
        Assert.Equal("unsaved\ntext 汉字", store.ReadDraft("t1")!.Value.Text.ToString());
        store.Save([new Session([tab with { HasDraft = false }], 0, ["/x"], new WindowPlacement(1, 2, 3, 4, true))]);
        store.DeleteDraft("t1");
        session = Assert.Single(store.Load());
        Assert.False(Assert.Single(session.Tabs).HasDraft);
        Assert.Equal("/x", Assert.Single(session.Folders));
    }

    [Fact]
    public void PreferencesOfTheOriginalAreTakenOver()
    {
        string original = File_("original.json", s_utf8.GetBytes("""{ "theme": "dracula", "autoSave": true, "fontSize": 20, "tabSize": "broken", "somethingElse": [1], "footnote": true }"""));
        string path = Path.Combine(_folder, "preferences.json");
        var preferences = new Preferences(path);
        Assert.True(preferences.ImportFrom(original));
        Assert.Equal("dracula", preferences.String("theme"));
        Assert.Equal(4, preferences.Int("tabSize"));
        Assert.True(preferences.Markdown.Footnotes);
        string images = File_("dataCenter.json", s_utf8.GetBytes("""{ "imageFolderPath": "D:\\Pictures", "currentUploader": "cliScript", "webImages": [{ "url": "x" }] }"""));
        Assert.True(preferences.ImportFrom(images, "imageFolderPath", "currentUploader"));
        var reopened = new Preferences(path);
        Assert.Equal(@"D:\Pictures", reopened.String("imageFolderPath"));
        Assert.Equal("cliScript", reopened.String("currentUploader"));
        Assert.DoesNotContain("webImages", File.ReadAllText(path));
        Assert.Equal(20, reopened.Int("fontSize"));
        Assert.Contains("somethingElse", File.ReadAllText(path));
        string? changed = null;
        reopened.Changed += key => changed = key;
        reopened.Set("autoSave", false);
        Assert.Equal("autoSave", changed);
        Assert.DoesNotContain("autoSave", File.ReadAllText(path));
    }

    [Fact]
    public void ADamagedPreferenceFileIsKeptForInspection()
    {
        string path = File_("preferences.json", s_utf8.GetBytes("{ broken"));
        Assert.Equal(16, new Preferences(path).Int("fontSize"));
        Assert.True(File.Exists(path + ".broken"));
    }

    [Fact]
    public void KeybindingsHaveTheOriginalDefaultsAndCanBeChanged()
    {
        string path = Path.Combine(_folder, "keybindings.json");
        var keys = new Keybindings(path);
        Assert.Equal("edit.find", keys.CommandFor(Shortcut.Parse("Ctrl+F")));
        Assert.Equal("paragraph.upgrade-heading", keys.CommandFor(Shortcut.Parse("Ctrl+Plus")));
        Assert.Equal("Ctrl++", keys["paragraph.upgrade-heading"].Display);
        keys.Set("format.strong", Shortcut.Parse("Shift+Ctrl+f"));
        Assert.Equal("format.strong", keys.CommandFor(Shortcut.Parse("Ctrl+Shift+F")));
        Assert.Null(keys.CommandFor(Shortcut.Parse("Ctrl+B")));
        Assert.Equal("Ctrl+Shift+F", new Keybindings(path)["format.strong"].ToString());
        keys.Reset();
        Assert.Equal("edit.find-in-folder", keys.CommandFor(Shortcut.Parse("Ctrl+Shift+F")));
    }

    [Fact]
    public void EveryLanguageHasTheMenus()
    {
        foreach (var (code, _) in Localization.Languages) Assert.True(new Localization(code).Has("menu.file.save"), code);
        Assert.Equal("保存", new Localization("zh-CN")["menu.file.save"]);
        Assert.Equal("en", new Localization("xx").Language);
    }

    [Fact]
    public void EveryThemeHasColors()
    {
        foreach (string id in Theme.Light.Concat(Theme.Dark))
        {
            var theme = Theme.Get(id);
            Assert.Equal(theme.IsDark, theme.Background.Luminance < 0.5);
            Assert.True(Math.Abs(theme["editorColor"].Over(theme.Background).Luminance - theme.Background.Luminance) > 0.25, id);
            Assert.True(theme.TokenColors.ContainsKey("keyword"), id);
            Assert.True(new Localization("en").Has(theme.TranslationKey), theme.TranslationKey);
        }
        Assert.Equal(new Rgba(0x28, 0x2c, 0x34), Theme.Get("one-dark").Background);
    }

    [Theory]
    [InlineData("cat", false, false, false, 4)]
    [InlineData("cat", true, false, false, 3)]
    [InlineData("cat", false, true, false, 2)]
    [InlineData("c.t", false, false, true, 5)]
    [InlineData("(", false, false, true, 0)]
    public void SearchFollowsItsOptions(string pattern, bool matchCase, bool word, bool regex, int expected) =>
        Assert.Equal(expected, new TextSearch(new SearchQuery(pattern, matchCase, word, regex)).FindAll("cat Cat concat category cut".Replace("category", "categ")).Count);

    [Fact]
    public void RegularExpressionsReplaceWithGroups()
    {
        const string text = "a1 b2 c3";
        var search = new TextSearch(new SearchQuery(@"([a-z])(\d)", IsRegex: true));
        var edits = search.ReplaceAll(text, search.FindAll(text), "$2$1");
        Assert.Equal(["1a", "2b", "3c"], edits.Select(static e => e.Text));
    }

    [Fact]
    public void FolderSearchSkipsIgnoredAndHiddenFiles()
    {
        File_("a.md", s_utf8.GetBytes("one\nneedle here\n"));
        File_("b/c.markdown", s_utf8.GetBytes("a needle, another needle"));
        File_("b/skip.md", s_utf8.GetBytes("needle"));
        File_("node_modules/x.md", s_utf8.GetBytes("needle"));
        File_(".hidden/x.md", s_utf8.GetBytes("needle"));
        File_("code.cs", s_utf8.GetBytes("needle"));
        File_(".gitignore", s_utf8.GetBytes("node_modules/\nskip.*\n"));
        var found = new System.Collections.Concurrent.ConcurrentBag<FileMatches>();
        FolderSearch.Run(_folder, new SearchQuery("needle"), new FolderSearchOptions(), found.Add, default);
        Assert.Equal(["a.md", "c.markdown"], found.Select(static f => Path.GetFileName(f.Path)).Order());
        var match = found.First(static f => f.Path.EndsWith("a.md")).Matches[0];
        Assert.Equal((1, 0, "needle here"), (match.Line, match.Start, match.Preview));
        Assert.Equal(2, found.Sum(static f => f.Matches.Count) - 1);
    }

    private static string Highlight(string language, params string[] lines)
    {
        var highlighter = Highlighter.For(language)!;
        var state = LineState.Start;
        var result = new List<string>();
        foreach (string line in lines)
        {
            var tokens = new List<Token>();
            state = highlighter.Tokenize(line, state, tokens);
            result.AddRange(tokens.Where(static t => t.Class is not ("punctuation" or "operator")).Select(t => $"{t.Class}:{line.Substring(t.Start, t.Length)}"));
        }
        return string.Join(" ", result);
    }

    [Fact]
    public void CodeIsHighlighted()
    {
        Assert.Equal("keyword:var number:1 comment:// done", Highlight("cs", "var x = 1; // done"));
        Assert.Equal("comment:/* a comment:b */ class-name:int", Highlight("c", "/* a", "b */ int y;"));
        Assert.Equal("keyword:def function:f builtin:str string:\"\"\"doc string:more\"\"\" keyword:return boolean:None", Highlight("python", "def f(a: str):", "\"\"\"doc", "more\"\"\"", "return None"));
        Assert.Equal("tag:div attr-name:class attr-value:\"a\" tag:div", Highlight("html", "<div class=\"a\">text</div>"));
        Assert.Equal("tag:script keyword:let number:1 tag:script", Highlight("html", "<script>", "let a = 1", "</script>"));
        Assert.Equal("selector:.a property:color number:#fff", Highlight("css", ".a {", "color: #fff;", "}"));
        Assert.Equal("atrule:key number:12 atrule:text string:  long comment:# c", Highlight("yaml", "key: 12", "text: |", "  long", "# c"));
        Assert.Equal("property:\"a\" string:\"b\"", Highlight("json", "{\"a\": \"b\"}"));
        Assert.Equal("keyword:const regex:/a[/]b/g", Highlight("js", "const r = /a[/]b/g"));
    }

    [Fact]
    public void HighlightingNeverFailsOnArbitraryText()
    {
        var random = new Random(5);
        const string alphabet = "ab(){}[]<>/\\*'\"`#$@!-=:;.,%&|0 9xX\t汉\u200d";
        foreach (var (id, _) in Languages.All)
        {
            var highlighter = Highlighter.For(id)!;
            var state = LineState.Start;
            for (int i = 0; i < 300; i++)
            {
                string line = string.Concat(Enumerable.Range(0, random.Next(40)).Select(_ => alphabet[random.Next(alphabet.Length)]));
                var tokens = new List<Token>();
                state = highlighter.Tokenize(line, state, tokens);
                int end = 0;
                foreach (var token in tokens)
                {
                    Assert.True(token.Start >= end && token.Length > 0 && token.End <= line.Length, $"{id}: {line}");
                    end = token.End;
                }
            }
        }
    }
}
