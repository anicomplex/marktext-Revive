using System.Text;

namespace MarkText.Revive.Benchmarks;

/// <summary>
/// Generated texts. They are the same on every run, so results of different days and programs can be compared. Texts of
/// different sizes have nothing in common: what a cache remembers of one must not make the next one look faster.
/// </summary>
internal static class Corpus
{
    public static readonly string[] Kinds = ["text", "chinese", "mixed", "markdown", "table", "list", "code", "math", "line"];

    private static readonly string[] s_words = ("the of and to in is that for it as was with be by on not he his but at are this have from or had an they which one you were all her she there would their we him been has when who will no more if out so up said what " +
        "document editor paragraph window memory structure parser function release performance quality language markdown heading table reading writing keyboard version system").Split(' ');
    private const string Han = "的一是在不了有和人这中大为上个国我以要他时来用们生到作地于出就分对成会可主发年动同工也能下过子说产种面而方后多定行学法所民得经十三之进着等部度家电力里如水化高自二理起小物现实加量都两体制机当使点从业本去把性好应开它合还因由其些然前外天政四日那社义事平形相全表间样与关各重新线内数正心反你明看原又么利比或但质气第向道命此变条只没结解问意建月公无系军很情者最立代想已通并提直题党程展五果料象员革位入常文总次品式活设及管特件长求老头基资边流路级少图山统接知较将组见计别她手角期根论运农指几九区强放决西被干做必战先回则任取据处理世车价格写作编辑文档标题段落表格公式代码";

    public static string Create(string kind, int length)
    {
        int variant = length / 1000;
        var random = new Random(20240501 + variant);
        var text = new StringBuilder(length + 2000);
        for (int part = variant * 100 + 1; text.Length < length; part++) Add(text, kind, part, random, length);
        // Never ends inside of a surrogate pair or a line of a table.
        int end = kind == "line" ? length : text.ToString(0, Math.Min(length, text.Length)).LastIndexOf('\n') + 1;
        if (end <= 0) end = Math.Min(length, text.Length);
        return text.ToString(0, end);
    }

    private static void Add(StringBuilder text, string kind, int part, Random random, int length)
    {
        switch (kind)
        {
            case "text":
                English(text, random, 60 + random.Next(80));
                text.Append("\n\n");
                break;
            case "chinese":
                Chinese(text, random, 80 + random.Next(160));
                text.Append("\n\n");
                break;
            case "mixed": Mixed(text, part, random); break;
            case "markdown": Markdown(text, part, random); break;
            case "table":
                if (text.Length == 0) text.Append("| No. | Name | 说明 | Value | Notes |\n| ---: | :--- | :---: | --- | --- |\n");
                text.Append("| ").Append(part).Append(" | ");
                English(text, random, 2);
                text.Append(" | ");
                Chinese(text, random, 8, false);
                text.Append(" | `").Append(random.Next(100000)).Append("` | **");
                English(text, random, 3);
                text.Append("** |\n");
                break;
            case "list":
                int depth = part % 13 is var d && d < 7 ? d : 12 - d;
                text.Append(' ', depth * 2).Append(part % 5 == 0 ? "- [x] " : "- ");
                English(text, random, 4 + random.Next(14));
                text.Append('\n');
                break;
            case "code":
                text.Append(part % 2 == 1 ? "```csharp\n" : "```python\n");
                for (int i = 0; i < 400 && text.Length < length; i++) text.Append(' ', i % 4 * 4).Append("var value").Append(i).Append(" = Compute(").Append(random.Next(1000)).Append(", \"text ").Append(i).Append("\"); // ").Append(s_words[random.Next(s_words.Length)]).Append('\n');
                text.Append("```\n\n");
                break;
            case "math":
                text.Append("Formula ").Append(part).Append(" with $x_{").Append(part).Append("}^2 + \\sqrt{a+b}$ inside.\n\n$$\n\\int_{0}^{").Append(part).Append("} \\frac{x^2 + ").Append(random.Next(9)).Append("}{\\sum_{k=1}^{n} k!} \\, dx = \\begin{pmatrix} a & b \\\\ c & ").Append(part).Append(" \\end{pmatrix}\n$$\n\n");
                break;
            case "line":
                if (part % 2 == 0) Chinese(text, random, 40);
                else English(text, random, 30);
                text.Append(' ');
                break;
            default: throw new ArgumentException("Unknown kind of text: " + kind);
        }
    }

    private static void Mixed(StringBuilder text, int part, Random random)
    {
        if (part % 6 == 1) text.Append("## ").Append(part / 6 + 1).Append(" 中英文混合 Mixed content\n\n");
        Chinese(text, random, 60);
        text.Append(" MarkText ");
        English(text, random, 12);
        text.Append(" $e^{i\\pi} + 1 = 0$ ");
        Chinese(text, random, 40);
        text.Append(" **重点 important** 以及 `inline code`。\n\n");
        if (part % 9 == 0) text.Append("$$\nf(x) = \\sum_{n=0}^{\\infty} \\frac{f^{(n)}(0)}{n!} x^n\n$$\n\n");
        if (part % 7 == 0) text.Append("```js\nconst answer = 42 // 注释\nconsole.log(`结果 ${answer}`)\n```\n\n");
    }

    private static void Markdown(StringBuilder text, int part, Random random)
    {
        text.Append('#', part % 4 + 1).Append(" Section ").Append(part).Append("\n\n");
        English(text, random, 30);
        text.Append(" **bold words** and *emphasis*, a [link](https://example.com/").Append(part).Append(" \"title\"), `code`, ~~gone~~ and :smile:.\n\n");
        text.Append("> Quoted text with **strong** words.\n>\n> - a list\n> - in a quote\n\n");
        for (int i = 1; i <= 4; i++) text.Append(i).Append(". item ").Append(i).Append("\n   - [").Append(i % 2 == 0 ? 'x' : ' ').Append("] nested task\n");
        text.Append("\n| a | b | c |\n|---|:-:|--:|\n");
        for (int i = 0; i < 4; i++) text.Append("| ").Append(i).Append(" | **b** | ").Append(random.Next(1000)).Append(" |\n");
        text.Append("\n```ts\nexport function f").Append(part).Append("(a: number): string {\n  return `${a}` // comment\n}\n```\n\n---\n\n");
        if (part % 5 == 0) text.Append("<div align=\"center\"><b>HTML</b> block</div>\n\nA footnote[^").Append(part).Append("].\n\n[^").Append(part).Append("]: The note.\n\n");
        if (part % 4 == 0)
        {
            Chinese(text, random, 120);
            text.Append("\n\n");
        }
    }

    private static void English(StringBuilder text, Random random, int words)
    {
        for (int i = 0; i < words; i++)
        {
            string word = s_words[random.Next(s_words.Length)];
            if (i % 14 == 0) text.Append(char.ToUpperInvariant(word[0])).Append(word, 1, word.Length - 1);
            else text.Append(word);
            if (i < words - 1) text.Append(i % 14 == 13 ? ". " : " ");
        }
    }

    private static void Chinese(StringBuilder text, Random random, int characters, bool punctuated = true)
    {
        for (int i = 1; i <= characters; i++)
        {
            text.Append(Han[random.Next(Han.Length)]);
            if (punctuated && i % 13 == 0) text.Append(i % 39 == 0 ? '。' : '，');
        }
    }
}
