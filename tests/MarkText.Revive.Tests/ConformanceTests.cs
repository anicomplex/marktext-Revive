using System.Text.Json;
using System.Text.RegularExpressions;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Tests;

public partial class ConformanceTests
{
    public sealed record Example(int Number, string Section, string Markdown, string Html);

    private static Example[] Load(string file) =>
        JsonSerializer.Deserialize<Example[]>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", file)), JsonSerializerOptions.Web)!;

    [Fact]
    public void CommonMark031()
    {
        Check(Load("commonmark-0.31.json"), _ => false);
    }

    [Fact]
    public void Gfm029()
    {
        var newer = Load("commonmark-0.31.json").ToDictionary(e => e.Markdown, e => e.Html);
        Check(Load("muya/gfm-spec-0.29-gfm.json"), 
            // The same input with a different answer in CommonMark 0.31: the newer specification wins.
            e => newer.TryGetValue(e.Markdown, out string? html) && Normalize(html) != Normalize(e.Html));
    }

    private static void Check(Example[] examples, Func<Example, bool> superseded)
    {
        Assert.True(examples.Length > 600);
        var failures = new List<string>();
        foreach (var example in examples)
        {
            string markdown = example.Markdown.Replace('→', '\t'), expected = example.Html.Replace('→', '\t');
            // The specification itself turns extensions on only for the sections that define them.
            bool extension = example.Section.Contains("(extension)");
            string actual = HtmlRenderer.Render(markdown, MarkdownOptions.Strict with { ExtendedAutolinks = extension },
                new HtmlRenderOptions { TagFilter = example.Section.StartsWith("Disallowed Raw HTML") });
            if (Normalize(actual) == Normalize(expected) || superseded(example)) continue;
            failures.Add($"#{example.Number} {example.Section}\n--- markdown\n{markdown}\n--- expected\n{expected}\n--- actual\n{actual}");
        }
        Assert.True(failures.Count == 0, $"{failures.Count} of {examples.Length} failed\n" + string.Join("\n==========\n", failures.Take(12)));
    }

    /// <summary>Attribute order and the spelling of void and boolean attributes carry no meaning in HTML.</summary>
    private static string Normalize(string html)
    {
        html = html.Replace("&quot;", "\"").Replace(" />", ">").Replace("/>", ">").Replace("=\"\"", "");
        html = TagPattern().Replace(html, m =>
        {
            var attributes = AttributePattern().Matches(m.Groups[2].Value).Select(a => a.Value.Trim()).Order();
            return $"<{m.Groups[1].Value} {string.Join(' ', attributes)}>".Replace(" >", ">");
        });
        return BlankBetweenTags().Replace(html, "><").Trim();
    }

    [GeneratedRegex("""<([a-z][a-z0-9]*)((?:\s+[a-zA-Z_:-]+(?:="[^"<>]*")?)+)\s*>""")]
    private static partial Regex TagPattern();

    [GeneratedRegex("""[a-zA-Z_:-]+(="[^"]*")?""")]
    private static partial Regex AttributePattern();

    [GeneratedRegex(@">\n<")]
    private static partial Regex BlankBetweenTags();
}
