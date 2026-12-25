using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using MarkText.Revive.Core.Diagrams;
using MarkText.Revive.Core.Diagrams.Vega;
using Xunit;

namespace MarkText.Revive.Tests;

/// <summary>Charts in the language of Vega-Lite. Expected positions come from vega-lite 6.5 with vega 6.4, which the original uses.</summary>
public class ChartTests
{
    private const string Bars = """{"data":{"values":[{"a":"A","b":28},{"a":"B","b":55},{"a":"C","b":43}]},"mark":"bar","encoding":{"x":{"field":"a","type":"nominal"},"y":{"field":"b","type":"quantitative"}}}""";

    private static XElement Draw(string source, bool isDark = false) => XDocument.Parse(VegaLite.ToSvg(source, "Open Sans", isDark)).Root!;

    /// <summary>Texts with their places in the picture.</summary>
    private static List<(string Text, double X, double Y)> Texts(XElement svg) => [.. svg.Descendants().Where(static e => e.Name.LocalName == "text").Select(static e =>
    {
        double x = (double?)e.Attribute("x") ?? 0, y = (double?)e.Attribute("y") ?? 0;
        foreach (var parent in e.Ancestors())
        {
            if ((string?)parent.Attribute("transform") is not { } move) continue;
            var parts = move[(move.IndexOf('(') + 1)..move.IndexOf(')')].Split(',');
            (x, y) = (x + double.Parse(parts[0], CultureInfo.InvariantCulture), y + double.Parse(parts[1], CultureInfo.InvariantCulture));
        }
        return (e.Value, x, y);
    })];

    private static List<XElement> Boxes(XElement svg, string fill) => [.. svg.Descendants().Where(e => e.Name.LocalName == "rect" && (string?)e.Attribute("fill") == fill)];

    [Fact]
    public void BarsStandWhereTheOriginalDrawsThem()
    {
        var svg = Draw(Bars);
        var bars = Boxes(svg, "#4c78a8");
        Assert.Equal(3, bars.Count);
        // Steps of 20 with a tenth between the bars, and a scale from 0 to 55 on 300 pixels.
        Assert.Equal([1, 21, 41], bars.Select(static b => (double)b.Attribute("x")!));
        Assert.Equal([18, 18, 18], bars.Select(static b => (double)b.Attribute("width")!));
        Assert.Equal([152.73, 300, 234.55], bars.Select(static b => double.Parse(b.Attribute("height")!.Value, CultureInfo.InvariantCulture)));
        var texts = Texts(svg);
        Assert.Contains(("A", 60, 345.5), texts);
        Assert.Contains(("0", 46.5, 332.5), texts);
        Assert.Contains(("55", 46.5, 32.5), texts);
        Assert.Contains(("b", 5.5, 15.5), texts);
        Assert.Contains(("a", 80.5, 362), texts);
        Assert.Equal(370, (double)svg.Attribute("height")!);
    }

    [Fact]
    public void ThemeFollowsThePage()
    {
        string light = Diagram.ToSvg("vega-lite", Bars, new DiagramColors("#ffffff", "#000000", "Open Sans")), dark = Diagram.ToSvg("vega-lite", Bars, new DiagramColors("#282c34", "#ffffff", "Open Sans"));
        Assert.Contains("fill=\"#ffffff\"", light);
        Assert.Contains("fill=\"#333\"", dark);
        Assert.Contains("rotate(-90)", dark);
    }

    [Fact]
    public void StacksReadLikeTheirLegend()
    {
        var svg = Draw("""{"data":{"values":[{"m":"x","k":"a","n":2},{"m":"x","k":"b","n":3},{"m":"y","k":"a","n":4}]},"mark":"bar","encoding":{"x":{"field":"m"},"y":{"aggregate":"sum","field":"n"},"color":{"field":"k"}}}""");
        // The first category lies on top, as it stands first in the legend.
        var a = Boxes(svg, "#ec8431");
        var b = Boxes(svg, "#829eb1");
        Assert.Equal((2, 1), (a.Count, b.Count));
        Assert.Equal(0, (double)a[0].Attribute("y")!);
        Assert.Equal((double)a[0].Attribute("height")!, (double)b[0].Attribute("y")!);
        var texts = Texts(svg);
        Assert.Contains(texts, static t => t.Text == "Sum of n");
        Assert.True(texts.Find(static t => t.Text == "a").Y < texts.Find(static t => t.Text == "b").Y);
    }

    [Theory]
    [InlineData("abs(datum.n) + 1", 3.0)]
    [InlineData("datum.n * -1.5e0 % 2", 1.0)]
    [InlineData("datum.s + '!' + 1", "ab!1")]
    [InlineData("datum['s'] == 'ab' && datum.n < 0 ? 'yes' : 'no'", "yes")]
    [InlineData("datum.list[1] + length(datum.list)", 7.0)]
    [InlineData("upper(substring(datum.s, 1)) || 'x'", "B")]
    [InlineData("format(1234.5678, ',.2f')", "1,234.57")]
    [InlineData("year(datetime(2024, 1, 29))", 2024.0)]
    [InlineData("timeFormat(datetime(2024, 1, 29), '%b %d, %Y')", "Feb 29, 2024")]
    [InlineData("isValid(datum.missing) || !datum.missing", true)]
    [InlineData("min(3, datum.n, 7) - max(1, 2)", -4.0)]
    [InlineData("indexof(datum.list, 5) + (1 << 3)", 9.0)]
    public void ExpressionsHaveValues(string expression, object expected)
    {
        var row = new Row { ["n"] = -2.0, ["s"] = "ab", ["list"] = new List<object?> { 4.0, 5.0 } };
        Assert.Equal(expected, Expression.Parse(expression)(row));
    }

    [Theory]
    [InlineData("datum.")]
    [InlineData("1 +")]
    [InlineData("(1")]
    [InlineData("'open")]
    [InlineData("a b")]
    [InlineData("window.alert(1)")]
    [InlineData("eval('1')")]
    [InlineData("random()")]
    public void ExpressionsAreOnlyExpressions(string expression) => Assert.ThrowsAny<Exception>(() => Expression.Parse(expression)(new Row()));

    [Fact]
    public void DeepExpressionsEnd()
    {
        Assert.Throws<FormatException>(() => Expression.Parse(new string('(', 100_000)));
        Assert.Throws<FormatException>(() => Expression.Parse(string.Concat(Enumerable.Repeat("1+", 100_000)) + "1"));
        Assert.Throws<FormatException>(() => Expression.Parse(new string('!', 100_000) + "1"));
    }

    [Theory]
    [InlineData(1234.5, ",.0f", "1,235")]
    [InlineData(-0.256, ".1%", "−25.6%")]
    [InlineData(1500000, "s", "1.50000M")]
    [InlineData(1500000, "~s", "1.5M")]
    [InlineData(42, "05d", "00042")]
    [InlineData(3.14159, ".3", "3.14")]
    [InlineData(0.00001, "", "0.00001")]
    [InlineData(12, "$,.2f", "$12.00")]
    [InlineData(5, "+d", "+5")]
    [InlineData(123456, ".2s", "120k")]
    public void NumbersAreWrittenLikeD3(double value, string format, string expected) => Assert.Equal(expected, Formats.Number(value, format));

    [Fact]
    public void TicksAreRound()
    {
        Assert.Equal([0, 20, 40, 60, 80, 100], ContinuousScale.Round(0, 100, 5));
        Assert.Equal([0.2, 0.4, 0.6], ContinuousScale.Round(0.15, 0.7, 3));
        Assert.Equal((0, 55), ContinuousScale.Nice(0, 55));
        Assert.Equal((0, 60), ContinuousScale.Nice(0, 55, 5));
        Assert.Equal((-1, 1), ContinuousScale.Nice(-0.97, 0.99));
        var time = new ContinuousScale(ScaleKind.Time, [Value.Number(new DateTime(2024, 1, 15)), Value.Number(new DateTime(2024, 6, 2))], [0, 1]);
        Assert.Equal(["February", "March", "April", "May", "June"], time.Ticks(5).ConvertAll(t => time.Format(t, null, 5)));
        Assert.Equal((40, 220, 20), Transforms.BinsOf(50, 215, null, 10));
    }

    [Theory]
    [InlineData("""{"data":{"url":"https://example.com/cars.json"},"mark":"point"}""", "https://example.com/cars.json")]
    [InlineData("""{"data":{"values":[]},"mark":"geoshape"}""", "geoshape")]
    [InlineData("""{"$schema":"https://vega.github.io/schema/vega/v5.json","marks":[]}""", "Vega-Lite")]
    [InlineData("""{"data":{"values":[{"a":1}]},"encoding":{"x":{"field":"a"}}}""", "mark")]
    [InlineData("""{"data":{"values":[{"a":1}]},"mark":"point","encoding":{"x":{"field":"a","type":"quantitative","scale":{"type":"banana"}}}}""", "banana")]
    [InlineData("""{"data":{"values":[{"a":1}]},"transform":[{"density":"a"}],"mark":"point"}""", "density")]
    [InlineData("""{"data":{"values":[{"a":-1}]},"mark":"point","encoding":{"y":{"field":"a","type":"quantitative","scale":{"type":"log"}}}}""", "above zero")]
    [InlineData("[1, 2]", "object")]
    public void MessagesNameWhatIsWrong(string source, string part) => Assert.Contains(part, Assert.ThrowsAny<Exception>(() => VegaLite.ToSvg(source, "Open Sans", false)).Message);

    /// <summary>The picture goes into exported pages, so texts of the document must not become markup.</summary>
    [Fact]
    public void TextsStayTexts()
    {
        const string Evil = "\\\"><script>alert(1)</script><a href='x'>";
        var svg = Draw($$$"""{"title":"{{{Evil}}}","data":{"values":[{"a":"{{{Evil}}}","b":1}]},"mark":"bar","encoding":{"x":{"field":"a","title":"{{{Evil}}}"},"y":{"field":"b","type":"quantitative"},"color":{"field":"a"} } }""");
        Assert.All(svg.Descendants(), static e => Assert.Contains(e.Name.LocalName, (string[])["g", "rect", "line", "path", "text"]));
        Assert.ThrowsAny<Exception>(() => Draw(Bars.Replace("\"bar\"", """{"type":"bar","color":"url(https://example.com/x)"}""", StringComparison.Ordinal)));
        Assert.ThrowsAny<Exception>(() => Draw(Bars.Replace("\"bar\"", """{"type":"bar","color":"red\" onload=\"x"}""", StringComparison.Ordinal)));
    }

    /// <summary>Every specification of the gallery below is drawn in both themes, with finite numbers and inside of the picture.</summary>
    [Fact]
    public void GalleryIsDrawn()
    {
        foreach (var (name, source) in Gallery())
            foreach (bool isDark in (bool[])[false, true])
            {
                var svg = Draw(source, isDark);
                string text = svg.ToString();
                Assert.DoesNotContain("NaN", text);
                Assert.DoesNotContain("∞", text);
                double width = (double)svg.Attribute("width")!, height = (double)svg.Attribute("height")!;
                Assert.All(Texts(svg), t => Assert.True(t.X >= -1 && t.X <= width + 1 && t.Y >= -1 && t.Y <= height + 1, $"{name}: {t} outside of {width}×{height}"));
                Assert.True(svg.Descendants().Count(static e => e.Name.LocalName is "path" or "rect") > 1, name);
            }
    }

    /// <summary>Whatever stands in a document, the answer is a picture or a message, and it comes soon.</summary>
    /// <summary>Small documents that ask for a lot of memory or time must end with a message, and soon.</summary>
    [Fact]
    public void GreedyChartsAreRefused()
    {
        const string Mark = "\"mark\":\"point\",\"encoding\":{\"x\":{\"field\":\"a\",\"type\":\"quantitative\"},\"tooltip\":{\"field\":\"a\"}}";
        static string Steps(int count, string step) => string.Join(',', Enumerable.Repeat(step, count));
        static string Calculate(string expression) => $$"""{"calculate":"{{expression}}","as":"a"}""";
        const string Many = "\"data\":{\"sequence\":{\"start\":0,\"stop\":200000,\"as\":\"a\"}}", One = "\"data\":{\"values\":[{\"a\":\"x\"}]}";
        string layer = "{" + Many + "," + Mark + "}";
        string[] sources =
        [
            // The text doubles with every step.
            $"{{{One},\"transform\":[{Steps(60, Calculate("datum.a + datum.a"))}],{Mark}}}",
            $"{{{One},\"transform\":[{Steps(60, Calculate("replace(datum.a, 'x', datum.a + datum.a)"))}],{Mark}}}",
            $"{{{One},\"transform\":[{Steps(60, Calculate("[datum.a, datum.a]"))},{Calculate("'' + datum.a")}],{Mark}}}",
            // The list gets deeper with every step.
            $"{{{One},\"transform\":[{Steps(50_000, Calculate("[datum.a]"))},{Calculate("'' + datum.a")}],{Mark}}}",
            // Every record makes a long list, or walks through one.
            $"{{{Many},\"transform\":[{Calculate("sequence(100000)")}],{Mark}}}",
            $"{{{One},\"transform\":[{Calculate("sequence(100000)")},{Steps(2000, """{"calculate":"join(datum.a) + extent(datum.a)","as":"b"}""")}],{Mark}}}",
            $"{{{Many},\"transform\":[{Steps(3000, Calculate("datum.a + 1"))}],{Mark}}}",
            $"{{{Many},\"transform\":[{Steps(3000, """{"filter":"datum.a >= 0"}""")}],{Mark}}}",
            $"{{{Many},\"transform\":[{{\"window\":[{{\"op\":\"mean\",\"field\":\"a\",\"as\":\"m\"}}]}}],{Mark}}}",
            $"{{{Many},\"transform\":[{{\"window\":[{{\"op\":\"max\",\"field\":\"a\",\"as\":\"m\"}}],\"frame\":[-5000,5000]}}],{Mark}}}",
            // Many views and layers.
            $"{{\"layer\":[{Steps(500, layer)}]}}",
            $"{{\"hconcat\":[{Steps(90, layer)}]}}",
        ];
        for (int i = 0; i < sources.Length; i++)
        {
            long before = GC.GetTotalAllocatedBytes();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var error = Record.Exception(() => VegaLite.ToSvg(sources[i], "Open Sans", false));
            long made = (GC.GetTotalAllocatedBytes() - before) >> 20;
            Assert.True(error is NotSupportedException or FormatException, $"{i}: {error?.GetType().Name ?? "drawn"}, {watch.ElapsedMilliseconds} ms, {made} MB");
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20) && made < 6000, $"{i}: {watch.ElapsedMilliseconds} ms, {made} MB");
        }
        // Numbers next to zero have no width of bins that could be written.
        Assert.StartsWith("<svg", VegaLite.ToSvg("""{"data":{"values":[{"a":0},{"a":5e-324}]},"mark":"bar","encoding":{"x":{"bin":true,"field":"a"},"y":{"aggregate":"count"}}}""", "Open Sans", false));
    }

    [Fact]
    public void DamagedChartsNeverBreakAnything()
    {
        var random = new Random(20260203);
        var gallery = Gallery();
        string[] words = ["", "a", "bar", "quantitative", "temporal", "nominal", "x", "-1", "sum", "log", "band", "month", "container", "independent", "red", "normalize", "datum.a"];
        int drawn = 0;
        var failures = new Dictionary<string, string>();
        for (int i = 0; i < 20000; i++)
        {
            var spec = JsonNode.Parse(gallery[random.Next(gallery.Count)].Source)!;
            for (int change = random.Next(1, 4); change > 0; change--) Damage(spec);
            string source = spec.ToJsonString();
            try
            {
                Assert.StartsWith("<svg", VegaLite.ToSvg(source, "Open Sans", i % 2 == 0));
                drawn++;
            }
            catch (Exception e) when (e is FormatException or NotSupportedException) { }
            catch (Exception e)
            {
                string place = e.StackTrace!.Split('\n').First(static l => l.Contains("Revive", StringComparison.Ordinal)).Trim();
                failures.TryAdd(place, $"{e.GetType().Name}: {e.Message}\n{place}\n{source[(source.IndexOf("]}", StringComparison.Ordinal) + 1)..]}");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n\n", failures.Values));
        Assert.InRange(drawn, 5000, 20000);

        void Damage(JsonNode node)
        {
            while (true)
            {
                var (count, at) = (node is JsonObject o ? o.Count : ((JsonArray)node).Count, 0);
                if (count == 0) return;
                at = random.Next(count);
                string? key = node is JsonObject named ? named.ElementAt(at).Key : null;
                var child = key is null ? node[at] : node[key];
                if (child is JsonObject or JsonArray && random.Next(5) > 0)
                {
                    node = child;
                    continue;
                }
                JsonNode? other = random.Next(8) switch
                {
                    0 => null,
                    1 => random.Next(-5, 50),
                    2 => random.NextDouble() * Math.Pow(10, random.Next(-9, 9)),
                    3 => random.Next(2) == 0,
                    4 => new JsonArray(1, 2),
                    5 => new JsonObject { ["field"] = "a" },
                    _ => words[random.Next(words.Length)],
                };
                if (key is null) node[at] = other;
                else if (random.Next(4) == 0) ((JsonObject)node).Remove(key);
                else node[key] = other;
                return;
            }
        }
    }

    private static List<(string Name, string Source)> Gallery()
    {
        const string Data = """
            "data":{"values":[{"d":"2024-01-03","a":3,"b":4,"k":"x"},{"d":"2024-02-10","a":7,"b":-2,"k":"y"},{"d":"2024-03-15","a":5,"b":6,"k":"x"},{"d":"2024-05-20","a":12,"b":1,"k":"z"},{"d":"2024-08-01","a":9,"b":3,"k":"y"},{"d":"2024-11-30","a":1,"b":null,"k":"z"}]}
            """;
        (string, string)[] parts =
        [
            ("histogram", """ "mark":"bar","encoding":{"x":{"bin":true,"field":"a"},"y":{"aggregate":"count"}} """),
            ("grouped", """ "mark":"bar","encoding":{"x":{"field":"d","timeUnit":"quarter","type":"ordinal"},"y":{"field":"a","aggregate":"mean"},"xOffset":{"field":"k"},"color":{"field":"k"}} """),
            ("normalized", """ "mark":{"type":"bar","cornerRadiusEnd":3},"encoding":{"y":{"field":"k","sort":"-x"},"x":{"field":"a","aggregate":"sum","stack":"normalize"},"color":{"field":"d","timeUnit":"month","type":"ordinal"}} """),
            ("lines", """ "mark":{"type":"line","point":true,"interpolate":"monotone"},"encoding":{"x":{"field":"d","type":"temporal"},"y":{"field":"b","type":"quantitative"},"color":{"field":"k"},"strokeDash":{"field":"k"}} """),
            ("area", """ "mark":{"type":"area","line":true,"interpolate":"step"},"encoding":{"x":{"field":"d","timeUnit":"yearmonth"},"y":{"field":"a","aggregate":"sum","stack":"center"},"color":{"field":"k","scale":{"scheme":"viridis"}}} """),
            ("points", """ "mark":"point","encoding":{"x":{"field":"a","type":"quantitative","scale":{"zero":false}},"y":{"field":"b","type":"quantitative"},"size":{"field":"a","type":"quantitative"},"color":{"field":"b","type":"quantitative","scale":{"domainMid":0}},"shape":{"field":"k"}} """),
            ("heat", """ "mark":"rect","encoding":{"x":{"field":"k"},"y":{"field":"d","timeUnit":"month","type":"ordinal"},"color":{"field":"a","aggregate":"max","legend":{"orient":"bottom"}}} """),
            ("donut", """ "encoding":{"theta":{"field":"a","aggregate":"sum","stack":true},"color":{"field":"k"}},"layer":[{"mark":{"type":"arc","innerRadius":40,"padAngle":0.02}},{"mark":{"type":"text","radius":160},"encoding":{"text":{"field":"k"}}}] """),
            ("condition", """ "layer":[{"mark":"bar","encoding":{"x":{"field":"k"},"y":{"field":"a","aggregate":"sum"},"color":{"condition":{"test":"datum.sum_a > 9","value":"#c00"},"value":"gray"}}},{"mark":"rule","encoding":{"y":{"datum":8},"size":{"value":2}}},{"mark":{"type":"text","dy":-6},"encoding":{"x":{"field":"k"},"y":{"field":"a","aggregate":"sum"},"text":{"field":"a","aggregate":"sum","format":".1f"}}}] """),
            ("two axes", """ "encoding":{"x":{"field":"d","type":"temporal"}},"layer":[{"mark":"line","encoding":{"y":{"field":"a","type":"quantitative"}}},{"mark":{"type":"line","color":"red"},"encoding":{"y":{"field":"b","type":"quantitative"}}}],"resolve":{"scale":{"y":"independent"}} """),
            ("facets", """ "mark":"tick","width":80,"encoding":{"x":{"field":"a","type":"quantitative"},"column":{"field":"k"},"row":{"field":"d","timeUnit":"year"}} """),
            ("wrapped", """ "facet":{"field":"k"},"columns":2,"spec":{"mark":"circle","width":60,"height":60,"encoding":{"x":{"field":"a","type":"quantitative"},"y":{"field":"b","type":"quantitative"}}},"resolve":{"scale":{"y":"independent"}} """),
            ("concat", """ "hconcat":[{"mark":"boxplot","encoding":{"x":{"field":"k"},"y":{"field":"a","type":"quantitative"}}},{"title":"Second","mark":"errorbar","encoding":{"x":{"field":"a","type":"quantitative"},"y":{"field":"k"}}}] """),
            ("repeated", """ "repeat":{"row":["a","b"],"column":["b","a"]},"spec":{"width":70,"height":70,"mark":"square","encoding":{"x":{"field":{"repeat":"column"},"type":"quantitative"},"y":{"field":{"repeat":"row"},"type":"quantitative"}}} """),
            ("transformed", """ "transform":[{"calculate":"datum.a * 2","as":"c"},{"filter":"datum.c > 3"},{"filter":{"field":"k","oneOf":["x","y"]}},{"window":[{"op":"rank","as":"r"},{"op":"sum","field":"a","as":"t"}],"sort":[{"field":"a","order":"descending"}]},{"joinaggregate":[{"op":"max","field":"t","as":"m"}]},{"fold":["a","c"],"as":["w","v"]},{"bin":true,"field":"v","as":["lo","hi"]},{"timeUnit":"month","field":"d","as":"mo"}],"mark":{"type":"trail"},"encoding":{"x":{"field":"r","type":"quantitative"},"y":{"field":"v","type":"quantitative","scale":{"type":"sqrt"}},"size":{"field":"v","type":"quantitative"},"color":{"field":"w","legend":null}} """),
            ("logarithmic", """ "title":{"text":["Two","lines"],"subtitle":"below"},"mark":"line","encoding":{"x":{"field":"a","type":"quantitative","scale":{"type":"log"},"sort":"descending"},"y":{"field":"a","type":"quantitative","axis":{"orient":"right","format":"$.2f","labelExpr":"datum.label + '?'"}}},"config":{"view":{"stroke":null},"axis":{"grid":false}} """),
        ];
        return [.. parts.Select(static p => (p.Item1, "{" + Data + "," + p.Item2 + "}"))];
    }
}
