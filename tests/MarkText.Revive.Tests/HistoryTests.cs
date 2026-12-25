using System.Text;
using MarkText.Revive.Core.IO;
using MarkText.Revive.Core.Text;
using Xunit;

namespace MarkText.Revive.Tests;

public sealed class HistoryTests : IDisposable
{
    private static readonly DateTime s_now = DateTime.UtcNow;
    private readonly string _folder = Directory.CreateTempSubdirectory("revive-history-").FullName;
    private readonly HistoryStore _store;
    private readonly string _path;

    public HistoryTests() => (_store, _path) = (new HistoryStore(Path.Combine(_folder, "history")), Path.Combine(_folder, "notes.md"));

    public void Dispose() => Directory.Delete(_folder, true);

    private void Add(string text, VersionKind kind = VersionKind.Saved, double minutesAgo = 0) => _store.Add(_path, Rope.From(text), kind, s_now.AddMinutes(-minutesAgo));

    private string Texts() => string.Join('|', _store.VersionsOf(_path).Select(v => $"{v.Kind}:{HistoryStore.Read(v)}"));

    // ---- Versions ----------------------------------------------------------------------------------------------

    [Fact]
    public void VersionsComeBackNewestFirst()
    {
        Add("one", VersionKind.Found, 60);
        Add("two 中文 😀\r\n", minutesAgo: 30);
        Add("two 中文 😀\r\n", minutesAgo: 20);
        Add("", minutesAgo: 15);
        Add("three", VersionKind.Unsaved, 10);
        Assert.Equal("Unsaved:three|Saved:two 中文 😀\r\n|Found:one", Texts());
        Assert.Equal([5, 11, 3], _store.VersionsOf(_path).Select(static v => v.Length));
        Assert.Equal([_path], _store.Documents());
        Assert.True(_store.Size() > 0);
        Assert.Empty(_store.VersionsOf(_path + "x"));
    }

    [Fact]
    public void AutomaticVersionsDoNotPileUp()
    {
        for (int i = 0; i < 200; i++) _store.Add(_path, Rope.From("text " + i), VersionKind.Automatic, s_now.Date.AddDays(-0.2).AddSeconds(5 * i));
        // 1000 seconds touch four pieces of five minutes.
        Assert.Equal(4, _store.VersionsOf(_path).Count);
        Assert.Equal("text 199", HistoryStore.Read(_store.VersionsOf(_path)[0]));
        // Asked for afterwards, the same text is one that the user wanted.
        _store.Add(_path, Rope.From("text 199"), VersionKind.Saved, s_now);
        Assert.Equal((VersionKind.Saved, 4), (_store.VersionsOf(_path)[0].Kind, _store.VersionsOf(_path).Count));
    }

    [Fact]
    public void OldVersionsAreThinnedOut()
    {
        var now = new DateTime(2026, 6, 30, 12, 0, 0, DateTimeKind.Utc);
        DocumentVersion At(double days, VersionKind kind = VersionKind.Saved) => new("", now.AddDays(-days), kind, 1, "");
        int Kept(int days, params DocumentVersion[] versions) => versions.Length - HistoryStore.Superfluous(versions, now, days).Count;

        Assert.Equal(3, Kept(90, At(0.001), At(0.002), At(0.003)));
        Assert.Equal(1, Kept(90, At(5.001), At(5.002), At(5.003)));
        Assert.Equal(2, Kept(90, At(5.001), At(5.06)));
        Assert.Equal(1, Kept(90, At(40.1), At(40.2), At(40.3)));
        Assert.Equal(3, Kept(90, At(40.1), At(40.2, VersionKind.Unsaved), At(40.3, VersionKind.Unsaved)));
        Assert.Equal(0, Kept(90, At(90.1), At(200, VersionKind.Unsaved)));
        Assert.Equal(2, Kept(0, At(90.1), At(2000)));
    }

    [Fact]
    public void TheStoreStaysSmall()
    {
        var random = new Random(3);
        for (int i = 0; i < 20; i++)
        {
            byte[] noise = new byte[3000];
            random.NextBytes(noise);
            _store.Add(i % 2 == 0 ? _path : _path + ".txt", Rope.From(Convert.ToBase64String(noise)), VersionKind.Saved, s_now.AddMinutes(i - 40));
        }
        _store.Clean(s_now, 90, 20_000);
        Assert.InRange(_store.Size(), 10_000, 20_000);
        // The newest ones are left, of both documents.
        Assert.All([_path, _path + ".txt"], p => Assert.True((s_now - _store.VersionsOf(p)[0].Utc).TotalMinutes < 23));
        _store.Clean(s_now.AddDays(100), 90, 20_000);
        Assert.Empty(_store.Documents());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_folder, "history")));
    }

    [Fact]
    public void VersionsFollowARenamedFile()
    {
        string other = Path.Combine(_folder, "b", "notes.md");
        Add("one", minutesAgo: 5);
        _store.Move(_path, other);
        Assert.Empty(_store.VersionsOf(_path));
        Assert.Equal("one", HistoryStore.Read(Assert.Single(_store.VersionsOf(other))));
        // With its folder, and to a place where there was a document before.
        Add("two");
        _store.Move(Path.Combine(_folder, "b"), _folder);
        Assert.Equal("Saved:two|Saved:one", Texts());
        Assert.Equal([_path], _store.Documents());
        _store.Move(_path, _path.Replace("notes", "Notes", StringComparison.Ordinal));
        Assert.EndsWith("Notes.md", Assert.Single(_store.Documents()), StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyItsOwnFilesAreTouched()
    {
        Add("one");
        string place = Path.GetDirectoryName(_store.VersionsOf(_path)[0].File)!, mine = Path.Combine(place, "mine.txt"), other = Path.Combine(_folder, "history", "other");
        File.WriteAllText(mine, "x");
        Directory.CreateDirectory(other);
        _store.Clear();
        Assert.True(File.Exists(mine) && Directory.Exists(other));
        Assert.Empty(_store.Documents());

        // A damaged version is none, and does not stop the others.
        Add("two", minutesAgo: 1);
        File.WriteAllText(_store.VersionsOf(_path)[0].File, "broken");
        Add("three");
        Assert.Equal("Saved:three|Saved:", Texts());
    }

    [Fact]
    public async Task WhatFailsInTheBackgroundIsLeftOut()
    {
        _ = _store.Enqueue(static () => throw new IOException());
        _ = _store.Enqueue(() => Add("one"));
        Assert.Single(await _store.Ask(() => _store.VersionsOf(_path), []));
        Assert.Equal(7, await _store.Ask(static () => throw new UnauthorizedAccessException(), 7));
    }

    // ---- Comparing ---------------------------------------------------------------------------------------------

    private static string Show(string from, string to, int context = 1)
    {
        var result = new StringBuilder();
        foreach (var line in Differences.Between(from, to, context).Lines)
        {
            string text = line.Text;
            foreach (var part in line.Parts.Reverse()) text = text[..part.Start.Value] + "[" + text[part] + "]" + text[part.End.Value..];
            result.Append(line.State switch { LineChange.Same => " ", LineChange.Added => "+", LineChange.Removed => "-", _ => "~" + line.Skipped }).Append(text).Append('\n');
        }
        return result.ToString().TrimEnd('\n');
    }

    [Theory]
    [InlineData("a\nb", "a\nb", "")]
    [InlineData("", "", "")]
    [InlineData("", "a", "+a")]
    [InlineData("a\nb\nc", "a\nc", " a\n-b\n c")]
    [InlineData("The quick brown fox", "The slow brown fox", "-The [quick] brown fox\n+The [slow] brown fox")]
    [InlineData("今天天气很好，我们去公园。", "今天天气不错，我们去公园。", "-今天天气[很好]，我们去公园。\n+今天天气[不错]，我们去公园。")]
    [InlineData("one two three", "completely different words", "-one two three\n+completely different words")]
    [InlineData("1\n2\n3\n4\n5\n6\n7\nx", "1\n2\n3\n4\n5\n6\n7\ny", "~6\n 7\n-x\n+y")]
    [InlineData("a\r\nb\r\n", "a\nb\n", "")]
    public void ChangesAreShownByLinesAndWords(string from, string to, string expected) => Assert.Equal(expected, Show(from, to));

    [Fact]
    public void NothingIsLostInAComparison()
    {
        var random = new Random(7);
        for (int round = 0; round < 400; round++)
        {
            string from = Text(random.Next(30)), to = round % 3 == 0 ? Text(random.Next(30)) : Edit(from);
            var (lines, added, removed) = Differences.Between(from, to, context: 1_000_000);
            if (from == to)
            {
                Assert.Empty(lines);
                continue;
            }
            Assert.Equal(from, string.Join('\n', lines.Where(static l => l.State != LineChange.Added).Select(static l => l.Text)));
            Assert.Equal(to, string.Join('\n', lines.Where(static l => l.State != LineChange.Removed).Select(static l => l.Text)));
            if (from.Length > 0 && to.Length > 0) Assert.Equal((lines.Count(static l => l.State == LineChange.Added), lines.Count(static l => l.State == LineChange.Removed)), (added, removed));
            // Hidden lines are counted.
            Assert.Equal(lines.Count, Differences.Between(from, to, context: 1).Lines.Sum(static l => l.State == LineChange.Skipped ? l.Skipped : 1));
        }

        string Text(int count) => string.Join('\n', Enumerable.Range(0, count).Select(_ => string.Join(' ', Enumerable.Range(0, random.Next(5)).Select(_ => "word" + random.Next(6)))));

        string Edit(string text)
        {
            var lines = text.Split('\n').ToList();
            for (int i = random.Next(4); i > 0; i--)
            {
                int at = random.Next(lines.Count + 1);
                if (random.Next(2) == 0) lines.Insert(at, "new " + random.Next(100));
                else if (at < lines.Count && lines.Count > 1) lines.RemoveAt(at);
            }
            return string.Join('\n', lines);
        }
    }

    [Fact]
    public void LargeTextsAreComparedQuickly()
    {
        var random = new Random(5);
        string[] lines = [.. Enumerable.Range(0, 100_000).Select(i => $"Line {i} with {random.Next(1000)} words")];
        string from = string.Join('\n', lines);
        for (int i = 0; i < lines.Length; i += 100) lines[i] += " changed";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (_, added, removed) = Differences.Between(from, string.Join('\n', lines));
        Assert.Equal((1000, 1000), (added, removed));
        // Nothing in common, and nothing unique.
        Differences.Between(string.Join('\n', Enumerable.Range(0, 50_000).Select(static i => (i % 7).ToString())), string.Join('\n', Enumerable.Range(0, 50_000).Select(static i => (i % 5 + 10).ToString())));
        Assert.True(watch.Elapsed.TotalSeconds < 10, watch.Elapsed.ToString());
    }
}
