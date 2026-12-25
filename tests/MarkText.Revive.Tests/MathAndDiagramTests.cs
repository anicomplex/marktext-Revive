using System.Xml.Linq;
using MarkText.Revive.Core.Diagrams;
using MarkText.Revive.Core.Export;
using MarkText.Revive.Core.Markdown;
using MarkText.Revive.Core.Mathematics;
using MarkText.Revive.Core.Text;

namespace MarkText.Revive.Tests;

public class MathAndDiagramTests
{
    private static (double, double, double) Measure(string text, bool isBold, bool isItalic) => (text.Length * 0.6, 0.7, 0.2);

    private static MathBox Layout(string source, bool isDisplay = true)
    {
        var formula = Formula.Parse(source, isDisplay);
        Assert.Null(formula.Error);
        // MathML has to be well formed for every formula that can be drawn.
        XDocument.Parse(formula.ToMathML());
        return formula.Layout(Measure).Body;
    }

    public static TheoryData<string> Formulas => [.. File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Data", "formulas.txt")).Where(static l => l.Length > 0 && !l.StartsWith("%%"))];

    [Theory, MemberData(nameof(Formulas))]
    public void CommonLatexIsUnderstood(string source)
    {
        foreach (bool isDisplay in (bool[])[true, false])
        {
            if (source.Contains(@"\tag") && !isDisplay) continue;
            var box = Layout(source, isDisplay);
            Assert.True(double.IsFinite(box.Width) && box.Width > 0, $"width {box.Width}");
            Assert.InRange(box.Height + box.Depth, 0, 50);
        }
    }

    [Theory]
    [InlineData(@"\frac{a}")]
    [InlineData(@"{a")]
    [InlineData(@"a}")]
    [InlineData(@"\undefinedcommand")]
    [InlineData(@"\left( a")]
    [InlineData(@"\begin{matrix} a \end{pmatrix}")]
    [InlineData(@"a^b^c")]
    [InlineData(@"\sqrt")]
    [InlineData(@"\newcommand{\a}{\a\a}\a")]
    [InlineData(@"\def\x{\x x}\x")]
    [InlineData("\\")]
    public void MistakesAreReported(string source) => Assert.NotNull(Formula.Parse(source, true).Error);

    [Fact]
    public void DeepNestingDoesNotOverflowTheStack()
    {
        Assert.NotNull(Formula.Parse(string.Concat(Enumerable.Repeat("{", 100_000)), true).Error);
        Assert.NotNull(Formula.Parse(string.Concat(Enumerable.Repeat(@"\sqrt{", 5000)) + "x" + new string('}', 5000), true).Error);
        Assert.NotNull(Formula.Parse(string.Concat(Enumerable.Repeat(@"\sqrt", 5000)) + "x", true).Error);
    }

    [Theory]
    [InlineData(@"\begin{equation} a=b \end{equation}", "(3)")]
    [InlineData(@"\begin{equation*} a=b \end{equation*}", "")]
    [InlineData(@"\begin{align} a&=b \\ c&=d \nonumber \\ e&=f \tag{x} \\ g&=h \end{align}", "(3) (x) (4)")]
    [InlineData(@"\begin{align*} a&=b \\ c&=d \tag*{y} \end{align*}", "y")]
    [InlineData(@"\begin{gather} a \\ b \\ \end{gather}", "(3) (4)")]
    [InlineData(@"\begin{alignat}{2} a&=b & c&=d \end{alignat}", "(3)")]
    [InlineData(@"\begin{equation}\begin{split} a&=b \\ &=c \end{split}\end{equation}", "(3)")]
    [InlineData(@"x \tag{1}", "(1)")]
    [InlineData(@"\begin{aligned} a&=b \end{aligned}", "")]
    public void EquationsHaveNumbers(string source, string expected)
    {
        var formula = Formula.Parse(source, true);
        Assert.Null(formula.Error);
        var (_, tags) = formula.Layout((text, _, _) => (text.Length * 0.5, 0.7, 0.2), 3);
        Assert.Equal(expected.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length, tags.Count);
        Assert.Equal(tags.Select(static t => t.Y).Order(), tags.Select(static t => t.Y));
        var texts = XDocument.Parse(formula.ToMathML(3)).Descendants().Where(static e => e.Name.LocalName == "mtd" && ((string?)e.Attribute("style"))?.Contains("text-align:right", StringComparison.Ordinal) == true && ((string?)e.Attribute("style"))!.Contains("50%", StringComparison.Ordinal)).Select(static e => e.Value).Where(static v => v.Length > 0);
        Assert.Equal(expected, string.Join(' ', texts));
        Assert.Equal(expected.Split(' ').Count(static t => t is "(3)" or "(4)"), formula.NumberCount);
    }

    private const string Labelled = "See $\\eqref{b}$, $\\ref{t}$, $\\eqref{t}$, $\\ref{c}$ and $\\ref{no}$.\n\n$$\n\\begin{align}a \\label{a}\\\\b\\label{b}\\end{align}\n$$\n\n$$\nx \\label{c d}\\label{c}\n$$\n\n$$\nx \\tag{T}\\label{t}\n$$\n\n$$\n\\begin{equation}y\\end{equation}\n$$\n";

    [Fact]
    public void ReferencesShowTheNumbersOfTheirEquations()
    {
        var document = new TextDocument(Rope.From(Labelled));
        var markdown = new MarkdownDocument(document, MarkdownOptions.Default);
        var labels = new EquationLabels(document.Text, markdown.Blocks, markdown.Options);
        Assert.Equal("1\n2\n3\n3\n", labels.KeyOf(["a", "b", "c", "c d", "no"]));
        Assert.Equal(Labelled.IndexOf("\\label{b}", StringComparison.Ordinal), labels.OffsetOf("b"));
        Assert.Null(labels.OffsetOf("no"));
        string html = HtmlExport.Build(document.Text, markdown.Blocks, new HtmlExportOptions { Settings = new ExportSettings(), Syntax = MarkdownOptions.Default });
        var page = XDocument.Parse(html[html.IndexOf("<article", StringComparison.Ordinal)..(html.IndexOf("</article>", StringComparison.Ordinal) + 10)]);
        Assert.Equal("See (2), T, (T), 3 and ??.", page.Root!.Element("p")!.Value);
        Assert.Equal(["#eq-b", "#eq-t", "#eq-t", "#eq-c"], page.Descendants("a").Select(static a => (string?)a.Attribute("href")));
        Assert.Equal(["eq-a", "eq-b", "eq-c-d", "eq-t"], page.Descendants().Attributes("id").Select(static a => a.Value));
        Assert.Contains("(4)", html, StringComparison.Ordinal);
        Assert.DoesNotContain("(5)", html, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEditTellsWhetherReferencesChange()
    {
        var document = new TextDocument(Rope.From(Labelled));
        var markdown = new MarkdownDocument(document, MarkdownOptions.Default);
        _ = new EquationLabels(document.Text, markdown.Blocks, markdown.Options);
        bool? hasChanged = null;
        markdown.BlocksChanged += (_, e) => hasChanged = EquationNumbers.HaveChanged(document.Text, e, markdown.Options);
        document.Insert(0, "x");
        Assert.False(hasChanged);
        document.Insert(document.Text.ToString().IndexOf("\\label{b}", StringComparison.Ordinal) + 7, "b");
        Assert.True(hasChanged);
        document.Insert(document.Text.ToString().IndexOf("b\\label", StringComparison.Ordinal), "2");
        Assert.False(hasChanged);
        document.Insert(document.Text.ToString().IndexOf("\\tag{T", StringComparison.Ordinal) + 5, "V");
        Assert.True(hasChanged);
    }

    [Fact]
    public void NumbersRunThroughTheDocument()
    {
        const string Equation = "$$\n\\begin{equation}\n@\n\\end{equation}\n$$\n\n";
        var document = new TextDocument(Rope.From("# Title\n\n" + Equation.Replace('@', 'a') + "text $$\\begin{equation}no\\end{equation}$$\n\n$$\\begin{align}b\\\\c\\end{align}$$\n\n- item\n\n  " + Equation.Replace('@', 'd').Replace("\n", "\n  ", StringComparison.Ordinal).TrimEnd() + "\n\n```\n\\begin{equation}\n```\n\n" + Equation.Replace('@', 'e')));
        var markdown = new MarkdownDocument(document, MarkdownOptions.Default);
        int NumberOf(char name)
        {
            int start = 0;
            foreach (var block in markdown.Blocks)
            {
                string text = document.Text.ToString(start, block.Length);
                if (text.Contains($"\n{name}\n", StringComparison.Ordinal) || text.Contains($"  {name}\n", StringComparison.Ordinal)) return EquationNumbers.FirstOf(markdown, block, $"\\begin{{equation}}\n{name}\n\\end{{equation}}");
                start += block.Length;
            }
            return 0;
        }
        Assert.Equal((1, 4, 5), (NumberOf('a'), NumberOf('d'), NumberOf('e')));
        document.Insert(0, Equation.Replace('@', 'x'));
        Assert.Equal((2, 5, 6), (NumberOf('a'), NumberOf('d'), NumberOf('e')));
        string html = HtmlExport.Build(document.Text, markdown.Blocks, new HtmlExportOptions { Settings = new ExportSettings(), Syntax = MarkdownOptions.Default });
        for (int i = 1; i <= 6; i++) Assert.Contains($"({i})", html, StringComparison.Ordinal);
        Assert.DoesNotContain("(7)", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RandomInputNeverThrows()
    {
        string[] parts = [@"\frac", "{", "}", "a", "^", "_", @"\sqrt", "[", "]", @"\left(", @"\right)", @"\begin{matrix}", @"\end{matrix}", "&", @"\\", @"\text", @"\sum", "'", "$", "中", @"\def", @"\x", "#1", "@", @"\ce", " ", "1", "+", @"\hat", @"\big", @"\color{red}", "%", "\n"];
        var random = new Random(5);
        for (int i = 0; i < 20_000; i++)
        {
            string source = string.Concat(Enumerable.Range(0, random.Next(1, 14)).Select(_ => parts[random.Next(parts.Length)]));
            var formula = Formula.Parse(source, i % 2 == 0);
            if (formula.Error is null) formula.Layout(Measure);
        }
    }

    [Fact]
    public void SizesFollowTheRulesOfTex()
    {
        Assert.True(Layout(@"\sum_{i=1}^n").Height > Layout(@"\sum_{i=1}^n", false).Height);
        Assert.True(Layout(@"\frac{a}{b}").Height > Layout(@"\frac{a}{b}", false).Height);
        Assert.True(Layout(@"\left(\frac{\frac{a}{b}}{c}\right)").Width > Layout(@"(\frac{\frac{a}{b}}{c})").Width);
        // Binary operators get space, signs do not.
        Assert.True(Layout("a-b").Width > Layout("{a}{-}{b}").Width);
        Assert.Equal(Layout("{-}b").Width, Layout("-b").Width, 6);
    }

    [Theory]
    [InlineData("H2O", @"\mathrm{H}_{2}\mathrm{O}")]
    [InlineData("SO4^2-", @"\mathrm{SO}_{4}^{\mathrm{2-}}")]
    [InlineData("Na+", @"\mathrm{Na}^{+}")]
    [InlineData("2H2 + O2 -> 2H2O", @"2\,\mathrm{H}_{2} {}+{} \mathrm{O}_{2}\xrightarrow{\ \ }2\,\mathrm{H}_{2}\mathrm{O}")]
    public void ChemistryBecomesLatex(string source, string latex) => Assert.Equal(latex, Chemistry.Formula(source).Replace("{\\mathrm{2-}}", "\\mathrm{2-}").Replace("^\\mathrm{2-}", "^{\\mathrm{2-}}"));

    private static readonly DiagramColors s_colors = new("#ffffff", "#333333", "Open Sans");

    [Theory]
    [InlineData("C-->E[(DB)]", "  C --> E[(DB)]")]
    [InlineData("A-->|t|B & C-->D>flag]", "  A -->|t| B\n  A -->|t| C\n  B --> D>flag]\n  C --> D>flag]")]
    [InlineData("A -- some text --> B", "  A -->|some text| B")]
    [InlineData("A -. dot .-> B{a?}", "  A -.->|dot| B{a?}")]
    [InlineData("A == thick ==> B", "  A ==>|thick| B")]
    [InlineData("A --o B; B --x C", "  A --> B\n  B --> C")]
    [InlineData("A <--> B", "  A <--> B")]
    [InlineData("A ----> B((c)):::hot", "  A --> B((c)):::hot")]
    [InlineData("A(\"x (y)\") --- B", "  A(\"x (y)\") --- B")]
    [InlineData("my-node --> other-node", "  my-node --> other-node")]
    [InlineData("A@{ shape: diam, label: \"Hi\" } --> B", "  A{\"Hi\"} --> B")]
    [InlineData("subgraph one", "subgraph one")]
    public void FlowchartsAreWrittenPlainly(string line, string expected) => Assert.Equal("graph TD\n" + expected, FlowchartSource.Normalize("graph TD\n" + line).TrimEnd('\n'));

    [Theory]
    [InlineData("mermaid", "graph TD;\nA-->B;\nA-->C;")]
    [InlineData("mermaid", "flowchart LR\nA-->|t|B & C-->D>flag]\nA---E((c))\nA==>F(((dbl)))\nD --o E\nclassDef x fill:#f00\nclass A x\nA:::x --> B\nclick A \"http://x\"")]
    [InlineData("mermaid", "%%{init: {'theme':'dark'}}%%\ngraph LR\nA[\"quoted (x)\"]-->B[/para/]")]
    [InlineData("mermaid", "sequenceDiagram\nAlice->>Bob: 你好")]
    [InlineData("flowchart", "st=>start: Start|past:>http://www.google.com[blank]\ne=>end: End:>http://www.google.com\nop1=>operation: My Operation|past\ncond=>condition: Yes\nor No?|approved\nio=>inputoutput: catch something...|request\n\nst->op1(right)->cond\ncond(yes, right)->io->e\ncond(no)->op1(left)")]
    [InlineData("sequence", "Title: Here is a title\nA->B: Normal line\nB-->C: Dashed line\nC->>D: Open arrow\nD-->>A: Dashed open arrow\nNote left of A: Note to the\\n left of A\nNote over A,B: Both")]
    [InlineData("sequence", "participant \"My Actor\" as M\nM->My Friend: hi")]
    public void DiagramsRenderToSvg(string language, string source)
    {
        if (source.Contains("or No?")) source = source.Replace("Yes\nor No?", "Yes or No?");
        var svg = XDocument.Parse(Diagram.ToSvg(language, source, s_colors)).Root!;
        Assert.Equal("svg", svg.Name.LocalName);
        Assert.Contains(svg.Descendants(), static e => e.Name.LocalName == "text");
    }

    [Fact]
    public void PlantUmlUsesItsOwnAlphabet() =>
        Assert.Matches("^https://www.plantuml.com/plantuml/svg/[0-9A-Za-z_-]+$", Diagram.PlantUmlAddress("Bob -> Alice : hello", "https://www.plantuml.com/plantuml/"));

    [Theory]
    [InlineData("default", "#ffffff", "#ececff", false)]
    [InlineData("dark", "#ffffff", "#1f2020", true)]
    [InlineData("dark", "#202020", "#1f2020", false)]
    [InlineData("forest", "#202020", "#cde498", true)]
    public void MermaidThemesBringTheirPaperWhereTheyNeedIt(string theme, string page, string box, bool hasPaper)
    {
        string svg = Diagram.ToSvg("mermaid", "graph TD\n  A[x] --> B{y}", new DiagramColors(page, "#808080", "Open Sans", theme));
        Assert.Contains(box, svg, StringComparison.OrdinalIgnoreCase);
        string paper = theme == "dark" ? "#333333" : "#ffffff";
        Assert.Equal(hasPaper, svg.Contains("background:" + paper, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("mermaid", "sequenceDiagram\n  title: 标题: x\n  A->>B: hi", "标题: x")]
    [InlineData("mermaid", "sequenceDiagram\n  title A title\n  A->>B: hi", "A title")]
    [InlineData("mermaid", "---\ntitle: In front\n---\ngraph TD\n  A-->B", "In front")]
    [InlineData("mermaid", "---\ntitle: In front\n---\nclassDiagram\n  class A", "In front")]
    [InlineData("mermaid", "---\ntitle: In front\n---\nstateDiagram-v2\n  [*] --> A", "In front")]
    [InlineData("mermaid", "---\ntitle: In front\n---\nerDiagram\n  A ||--o{ B : has", "In front")]
    [InlineData("mermaid", "---\ntitle: In front\n---\ngitGraph\n  commit", "In front")]
    [InlineData("mermaid", "pie title Shares\n  \"a\" : 3", "Shares")]
    [InlineData("mermaid", "gantt\n  title Plan\n  dateFormat YYYY-MM-DD\n  section S\n  T :a, 2024-01-01, 3d", "Plan")]
    [InlineData("mermaid", "journey\n  title My day\n  section S\n    T: 5: Me", "My day")]
    [InlineData("mermaid", "timeline\n  title History\n  2002 : LinkedIn", "History")]
    [InlineData("mermaid", "quadrantChart\n  title Reach\n  x-axis a --> b\n  y-axis c --> d\n  P: [0.3, 0.6]", "Reach")]
    [InlineData("mermaid", "xychart-beta\n  title \"Sales\"\n  x-axis [a, b]\n  bar [1, 2]", "Sales")]
    [InlineData("sequence", "Title: 标题 T\nA->B: hi", "标题 T")]
    [InlineData("sequence", "Participant Long name as L\nL->B: hi", "Long name")]
    [InlineData("flowchart", "st=>start\ne=>end\nst->e", "End")]
    public void TitlesAndNamesAreShown(string language, string source, string text)
    {
        var svg = XDocument.Parse(Diagram.ToSvg(language, source, s_colors)).Root!;
        // Once, or above and below for the name of an actor.
        Assert.InRange(svg.Descendants().Count(e => e.Name.LocalName == "text" && e.Value.Trim() == text), 1, language == "sequence" ? 2 : 1);
    }

    [Fact]
    public void SequencesKeepTheirPartsApart()
    {
        const string Source = "Alice->Bob: Hello Bob, how are you?\nNote right of Bob: Bob thinks\nBob-->Alice: I am good\\nthanks!\nAlice->>Alice: self\nNote over Alice,Bob: both\nNote left of Alice: a note to the left";
        string simple = Diagram.ToSvg("sequence", Source, s_colors with { IsSimple = true });
        Assert.DoesNotMatch(@"d=""[^""]*C", simple);
        string svg = Diagram.ToSvg("sequence", Source, s_colors);
        Assert.Matches(@"d=""[^""]*C", svg);
        Assert.Equal(svg, Diagram.ToSvg("sequence", Source, s_colors));
        var root = XDocument.Parse(svg).Root!;
        double width = (double)root.Attribute("width")!, height = (double)root.Attribute("height")!;
        var texts = root.Descendants().Where(static e => e.Name.LocalName == "text").ToList();
        Assert.Equal(2, texts.Count(static t => t.Value == "Alice"));
        Assert.Contains(texts, static t => t.Value == "thanks!");
        foreach (var text in texts)
        {
            double x = (double)text.Attribute("x")!, half = text.Value.Length * 0.58 * 16 / 2;
            bool isCentered = (string?)text.Attribute("text-anchor") == "middle";
            Assert.InRange(x - (isCentered ? half : 0), 0, width);
            Assert.InRange(x + (isCentered ? half : 2 * half), 0, width);
            Assert.InRange((double)text.Attribute("y")!, 0, height);
        }
    }

    [Fact]
    public void FlowchartsLookLikeThoseOfMermaid()
    {
        var svg = XDocument.Parse(Diagram.ToSvg("mermaid", "graph TD\n  A[x] -->|a long label| B{y}\n  B --> C{z}\n  style C fill:#ff0000", new DiagramColors("#ffffff", "#808080", "Open Sans", "default"))).Root!;
        var nodes = svg.Descendants().Where(static e => (string?)e.Attribute("class") == "node").ToDictionary(static e => (string)e.Attribute("data-id")!, static e => e.Elements().First());
        Assert.Null(nodes["A"].Attribute("rx"));
        Assert.Equal("#ececff", (string?)nodes["B"].Attribute("fill"), ignoreCase: true);
        Assert.Equal("#ff0000", (string?)nodes["C"].Attribute("fill"), ignoreCase: true);
        var label = svg.Descendants().Single(static e => (string?)e.Attribute("class") == "edge-label").Elements().First();
        Assert.Equal("#e8e8e8", (string?)label.Attribute("fill"));
        Assert.InRange((double)label.Attribute("width")!, 70, 120);
        svg = XDocument.Parse(Diagram.ToSvg("mermaid", "graph LR\n  subgraph one [A group]\n  A --> B\n  end\n  B --> C", new DiagramColors("#ffffff", "#808080", "Open Sans", "default"))).Root!;
        Assert.Equal("#ffffde", (string?)svg.Descendants().Single(static e => (string?)e.Attribute("class") == "subgraph").Elements().Single().Attribute("fill"));
        Assert.Equal("middle", (string?)svg.Descendants().Single(static e => e.Name.LocalName == "text" && e.Value.Trim() == "A group").Attribute("text-anchor"));
    }
}
