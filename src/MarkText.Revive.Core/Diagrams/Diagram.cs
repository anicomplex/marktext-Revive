using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MarkText.Revive.Core.Diagrams.Vega;
using Mermaider;
using Mermaider.Models;

namespace MarkText.Revive.Core.Diagrams;

/// <param name="Theme">Name of a Mermaid theme. The other languages always take the colors of the page.</param>
/// <param name="MeasureHand">Width of a line in the font for hand-drawn diagrams, in units of the font size. Without it the width is an estimate.</param>
/// <param name="IsSimple">Draws sequence diagrams with straight lines instead of by hand.</param>
public sealed record DiagramColors(string Background, string Foreground, string Font, string Theme = "", Func<string, double>? MeasureHand = null, bool IsSimple = false)
{
    /// <summary>Handwriting that comes with Windows.</summary>
    public const string HandFonts = "Segoe Print, Ink Free, Comic Sans MS";
}

/// <summary>Renders the diagram languages of the original to SVG, all on this computer except for PlantUML.</summary>
public static partial class Diagram
{
    public static bool NeedsServer(string language) => language.Equals("plantuml", StringComparison.OrdinalIgnoreCase);

    /// <summary>Throws with a message for the reader if the source is not valid.</summary>
    public static string ToSvg(string language, string source, DiagramColors colors)
    {
        source = source.Replace("\r", "", StringComparison.Ordinal);
        if (language.Equals("vega-lite", StringComparison.OrdinalIgnoreCase)) return VegaLite.ToSvg(source, colors.Font, IsDark(colors.Background));
        bool isFlowchart = language.Equals("flowchart", StringComparison.OrdinalIgnoreCase);
        string mermaid = language.ToLowerInvariant() switch
        {
            "mermaid" => WithTitle(FlowchartSource.Normalize(source)),
            "flowchart" => FromFlowchart(source),
            "sequence" => "",
            _ => throw new NotSupportedException($"“{language}” diagrams are not supported."),
        };
        if (mermaid.Length == 0) return SequenceSketch.ToSvg(source, colors);
        var options = new RenderOptions { Bg = colors.Background, Fg = colors.Foreground, Font = colors.Font, ResolveColors = true };
        bool isThemed = !isFlowchart && ThemeOf(colors) is not null;
        if (isThemed) options = Themed(options, colors);
        bool isGraph = isThemed && Graph().IsMatch(mermaid);
        // Black on white and without decoration, as flowchart.js draws.
        if (isFlowchart) options = options with { Accent = colors.Foreground, Surface = colors.Background, Border = colors.Foreground, Line = colors.Foreground, Gradient = false, Elevation = 0 };
        string svg = MermaidRenderer.RenderSvg(mermaid, options);
        if (isGraph || isFlowchart) svg = LikeMermaid(svg, options, isFlowchart ? null : ThemeOf(colors));
        return isFlowchart ? svg : ShowTitle(svg, options);
    }

    [GeneratedRegex(@"\A\s*(?:---\n[\s\S]*?\n---\s*)?(?:%%[^\n]*\n\s*)*(?:graph|flowchart|stateDiagram|sequenceDiagram)\b")]
    private static partial Regex Graph();

    [GeneratedRegex(@"\A\s*sequenceDiagram\b[\s\S]*?^([ \t]*title(?::|[ \t])[ \t]*(.+)$)", RegexOptions.Multiline)]
    private static partial Regex SequenceTitle();

    /// <summary>The library knows the title of a sequence diagram only from the lines in front of it.</summary>
    private static string WithTitle(string source) =>
        SequenceTitle().Match(source) is { Success: true } match
            ? $"---\ntitle: {match.Groups[2].Value.Trim()}\n---\n{source.Remove(match.Groups[1].Index, match.Groups[1].Length)}"
            : source;

    /// <summary>Several kinds of diagrams name their title only for screen readers. It is drawn above them, as Mermaid does.</summary>
    private static string ShowTitle(string svg, RenderOptions options)
    {
        if (!svg.Contains("<title>", StringComparison.Ordinal)) return svg;
        var root = XElement.Parse(svg, LoadOptions.PreserveWhitespace);
        var space = root.Name.Namespace;
        string title = root.Element(space + "title")?.Value.Trim() ?? "";
        if (title.Length == 0 || root.Descendants(space + "text").Any(t => string.Concat(t.Value.Where(char.IsLetterOrDigit)).Contains(string.Concat(title.Where(char.IsLetterOrDigit)), StringComparison.Ordinal))) return svg;
        double[] box = [.. ((string?)root.Attribute("viewBox") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(static n => double.TryParse(n, CultureInfo.InvariantCulture, out double value) ? value : 0)];
        if (box.Length != 4 || box[2] <= 0) return svg;
        const double Height = 36;
        double width = Math.Max(box[2], title.Sum(static c => c >= 0x2E80 ? 18 : 10.5) + 16), left = box[0] - (width - box[2]) / 2;
        root.Add(new XElement(space + "text", new XAttribute("x", box[0] + box[2] / 2), new XAttribute("y", box[1] - 10), new XAttribute("text-anchor", "middle"), new XAttribute("font-size", "18px"), new XAttribute("fill", options.Fg ?? "#000000"), title));
        root.SetAttributeValue("viewBox", string.Create(CultureInfo.InvariantCulture, $"{left} {box[1] - Height} {width} {box[3] + Height}"));
        root.SetAttributeValue("width", width);
        root.SetAttributeValue("height", box[3] + Height);
        return root.ToString(SaveOptions.DisableFormatting);
    }

    private static readonly ConcurrentDictionary<(string?, string?, string?), HashSet<string>> s_ownColors = [];

    /// <summary>The colors that the library gives to shapes on its own. Every other one comes from the source.</summary>
    private static HashSet<string> OwnColors(RenderOptions options) => s_ownColors.GetOrAdd((options.Bg, options.Surface, options.Border), _ =>
    {
        const string Shapes = "graph TD\n  a{a}\n  b[(b)]\n  c([c])\n  d((d))\n  e[[e]]\n  f{{f}}\n  g[/g/]\n  h>h]\n  i(((i)))\n  j(j)\n  k[k]";
        var nodes = XElement.Parse(MermaidRenderer.RenderSvg(Shapes, options)).Descendants().Where(static e => (string?)e.Attribute("class") == "node");
        return nodes.Descendants().Where(static e => e.Name.LocalName != "text").Attributes().Where(static a => a.Name.LocalName is "fill" or "stroke" && a.Value != "none").Select(static a => a.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
    });

    /// <summary>Square boxes, plain letters of 16 px and labels on a grey ground instead of the smaller pills of the library.</summary>
    private static string LikeMermaid(string svg, RenderOptions options, MermaidTheme? theme)
    {
        var own = OwnColors(options);
        var root = XElement.Parse(svg, LoadOptions.PreserveWhitespace);
        foreach (string side in (string[])["width", "height"])
            if (double.TryParse((string?)root.Attribute(side), CultureInfo.InvariantCulture, out double size)) root.SetAttributeValue(side, size * 16 / 14);
        foreach (var group in root.Descendants().Where(static e => e.Name.LocalName == "g").ToList())
        {
            string kind = (string?)group.Attribute("class") ?? "";
            if (kind == "edge-label")
                foreach (var box in group.Elements().Where(static e => e.Name.LocalName == "rect"))
                {
                    box.SetAttributeValue("rx", null);
                    box.SetAttributeValue("ry", null);
                    box.SetAttributeValue("stroke", null);
                    box.SetAttributeValue("fill", theme?.Label ?? options.Bg);
                    if (!double.TryParse((string?)box.Attribute("width"), CultureInfo.InvariantCulture, out double width) || !double.TryParse((string?)box.Attribute("x"), CultureInfo.InvariantCulture, out double x)) continue;
                    // The letters grow from 12 to 14 units, and the pill has room for its round ends.
                    double text = Math.Max(0, width - 18) * 14 / 12 + 12;
                    box.SetAttributeValue("x", x + (width - text) / 2);
                    box.SetAttributeValue("width", text);
                }
            else if (kind == "message")
            {
                // The words stand above the line, and nothing around them.
                foreach (var box in group.Elements().Where(static e => e.Name.LocalName == "rect").ToList()) box.Remove();
            }
            else if (kind.StartsWith("actor", StringComparison.Ordinal))
            {
                foreach (var box in group.Elements().Where(static e => e.Name.LocalName == "rect"))
                {
                    box.SetAttributeValue("rx", 3);
                    box.SetAttributeValue("ry", 3);
                }
            }
            else if (kind == "note" && theme is not null)
            {
                foreach (var box in group.Elements().Where(static e => e.Name.LocalName == "rect"))
                {
                    box.SetAttributeValue("rx", null);
                    box.SetAttributeValue("ry", null);
                    box.SetAttributeValue("fill", theme.Note);
                    box.SetAttributeValue("stroke", theme.NoteBorder);
                }
                foreach (var text in group.Elements().Where(static e => e.Name.LocalName == "text")) text.SetAttributeValue("fill", IsDark(theme.Note) ? "#ffffff" : "#000000");
            }
            else if (kind == "subgraph" && theme is not null)
            {
                foreach (var bar in group.Elements().Where(static e => e.Name.LocalName is "path" or "line").ToList()) bar.Remove();
                if (group.Elements().FirstOrDefault(static e => e.Name.LocalName == "rect") is not { } frame) continue;
                frame.SetAttributeValue("rx", null);
                frame.SetAttributeValue("ry", null);
                frame.SetAttributeValue("fill", theme.Group);
                frame.SetAttributeValue("stroke", theme.GroupBorder);
                if (group.ElementsAfterSelf().FirstOrDefault(e => e.Name.LocalName == "text" && e.Value.Trim() == (string?)group.Attribute("data-label")) is not { } name) continue;
                // The name stands in the middle instead of on a bar of its own.
                name.SetAttributeValue("x", double.Parse((string)frame.Attribute("x")!, CultureInfo.InvariantCulture) + double.Parse((string)frame.Attribute("width")!, CultureInfo.InvariantCulture) / 2);
                name.SetAttributeValue("text-anchor", "middle");
                name.SetAttributeValue("font-weight", "400");
                name.SetAttributeValue("fill", options.Fg);
            }
            else if (kind == "node")
            {
                string shape = (string?)group.Attribute("data-shape") ?? "";
                // The dots where states begin and end have the color of the lines.
                bool isDot = shape is "statestart" or "stateend";
                foreach (var part in group.Elements().Where(static e => e.Name.LocalName is not ("text" or "g")))
                {
                    if (shape == "rectangle")
                    {
                        part.SetAttributeValue("rx", null);
                        part.SetAttributeValue("ry", null);
                    }
                    if (part.Attribute("fill") is { Value: not "none" } fill && (isDot || own.Contains(fill.Value))) fill.Value = isDot ? options.Line! : options.Surface!;
                    if (part.Attribute("stroke") is { Value: not "none" } stroke && (isDot || own.Contains(stroke.Value))) stroke.Value = isDot ? options.Line! : options.Border!;
                }
            }
            else continue;
            foreach (var text in group.Descendants().Where(static e => e.Name.LocalName == "text" && (string?)e.Attribute("font-weight") == "500"))
            {
                text.SetAttributeValue("font-weight", "400");
                text.SetAttributeValue("font-size", "0.875rem");
            }
        }
        return root.ToString(SaveOptions.DisableFormatting);
    }

    private sealed record MermaidTheme(string Surface, string Border, string Line, string Text, string Label, string Group, string GroupBorder, string Note = "#fff5ad", string NoteBorder = "#aaaa33");

    /// <summary>The colors of a theme of Mermaid.</summary>
    private static MermaidTheme? ThemeOf(DiagramColors colors) => colors.Theme switch
    {
        "default" => new("#ececff", "#9370db", "#333333", "#333333", "#e8e8e8", "#ffffde", "#aaaa33"),
        "forest" => new("#cde498", "#13540c", "#000000", "#000000", "#e8e8e8", "#cdffb2", "#6eaa49", NoteBorder: "#6eaa49"),
        "neutral" => new("#eeeeee", "#999999", "#666666", "#000000", "#ffffff", "#fcfcfc", "#707070", "#666666", "#999999"),
        "base" => new("#fff4dd", "#eedcbb", "#0b0b0b", "#333333", "#e8ddff", "#f7faff", "#d0dbf3"),
        "dark" => new("#1f2020", "#cccccc", "#d3d3d3", "#cccccc", "#585858", "#474949", "#666666", "#474949", "#2e2e2e"),
        _ => null,
    };

    private static RenderOptions Themed(RenderOptions options, DiagramColors colors)
    {
        var (surface, border, line, text) = ThemeOf(colors) is { } theme ? (theme.Surface, theme.Border, theme.Line, theme.Text) : default;
        bool isDarkTheme = colors.Theme == "dark", isDarkPage = IsDark(colors.Background);
        // The labels of a light theme would vanish on a dark page and the other way round, so it brings its paper along.
        string background = isDarkTheme == isDarkPage ? colors.Background : isDarkTheme ? "#333333" : "#ffffff";
        // Decisions take the accent, but look like every other shape in Mermaid.
        return options with { Accent = border, Bg = background, Transparent = isDarkTheme == isDarkPage, Fg = text, Surface = surface, Border = border, Line = line, Gradient = false, Elevation = 0 };
    }

    private static bool IsDark(string color) =>
        color.Length == 7 && int.TryParse(color.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out int rgb) &&
        (rgb >> 16) * 299 + (rgb >> 8 & 255) * 587 + (rgb & 255) * 114 < 128_000;

    // ---- flowchart.js ------------------------------------------------------------------------------------------

    [GeneratedRegex(@"^\s*([\w-]+)\s*=>\s*(start|end|operation|subroutine|condition|inputoutput|input|output|parallel)\s*(?::\s*(.*))?$", RegexOptions.IgnoreCase)]
    private static partial Regex FlowNode();

    [GeneratedRegex(@"^\s*(\w+(?:-\w+)*)\s*(?:\(([^)]*)\))?\s*")]
    private static partial Regex FlowStep();

    internal static string FromFlowchart(string source)
    {
        var nodes = new Dictionary<string, (string Shape, string Text)>();
        var edges = new List<string>();
        foreach (string raw in source.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.Contains("@>", StringComparison.Ordinal)) continue;
            if (FlowNode().Match(line) is { Success: true } node)
            {
                string text = node.Groups[3].Value.Split(":>")[0];
                // "|past" and similar choose a colour of the original renderer.
                int flow = text.LastIndexOf('|');
                if (flow > 0) text = text[..flow];
                nodes[node.Groups[1].Value] = (node.Groups[2].Value.ToLowerInvariant(), text.Trim());
                continue;
            }
            string? from = null, label = null;
            for (int at = 0; at < line.Length;)
            {
                var step = FlowStep().Match(line[at..]);
                if (!step.Success) throw new FormatException($"Cannot read “{line}”");
                string name = step.Groups[1].Value;
                if (!nodes.TryGetValue(name, out var target)) throw new FormatException($"“{name}” is not defined");
                if (from is not null) edges.Add($"{Id(from)} -->{(label is null ? "" : $"|{label}|")} {Id(name)}");
                from = name;
                string choice = step.Groups[2].Value.Split(',')[0].Trim();
                label = target.Shape == "condition" ? choice is "true" ? "yes" : choice is "false" ? "no" : choice is "yes" or "no" ? choice : null : null;
                at += step.Length;
                if (at >= line.Length) break;
                if (!line[at..].StartsWith("->", StringComparison.Ordinal)) throw new FormatException($"Cannot read “{line}”");
                at += 2;
            }
        }
        if (nodes.Count == 0) throw new FormatException("The diagram has no elements");
        var result = new StringBuilder("flowchart TD\n");
        foreach (var (name, (shape, text)) in nodes)
        {
            string quoted = $"\"{(text.Length > 0 ? text : shape switch { "start" => "Start", "end" => "End", _ => name }).Replace("\"", "#quot;", StringComparison.Ordinal)}\"";
            result.Append("  ").Append(Id(name)).Append(shape switch
            {
                "start" or "end" => $"([{quoted}])", "subroutine" => $"[[{quoted}]]", "condition" => $"{{{quoted}}}", "inputoutput" or "input" or "output" => $"[/{quoted}/]", _ => $"[{quoted}]",
            }).Append('\n');
        }
        foreach (string edge in edges) result.Append("  ").Append(edge).Append('\n');
        return result.ToString();

        // "end" is a keyword of Mermaid.
        static string Id(string name) => "n_" + name.Replace('-', '_');
    }

    // ---- PlantUML ----------------------------------------------------------------------------------------------

    /// <summary>Address that returns the picture. It contains the whole source, so asking for it needs consent.</summary>
    public static string PlantUmlAddress(string source, string server)
    {
        using var stream = new MemoryStream();
        using (var deflate = new DeflateStream(stream, CompressionLevel.SmallestSize, true)) deflate.Write(Encoding.UTF8.GetBytes(source));
        byte[] bytes = stream.ToArray();
        const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz-_";
        var encoded = new StringBuilder();
        for (int i = 0; i < bytes.Length; i += 3)
        {
            int a = bytes[i], b = i + 1 < bytes.Length ? bytes[i + 1] : 0, c = i + 2 < bytes.Length ? bytes[i + 2] : 0;
            encoded.Append(Alphabet[a >> 2]).Append(Alphabet[(a & 3) << 4 | b >> 4]).Append(Alphabet[(b & 15) << 2 | c >> 6]).Append(Alphabet[c & 63]);
        }
        return $"{server.TrimEnd('/')}/svg/{encoded}";
    }
}
