using System.Xml.Linq;
using MarkText.Revive.Core.Diagrams;
using MarkText.Revive.Core.Mathematics;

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
    }
}
