using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Mermaider;
using Mermaider.Models;

namespace MarkText.Revive.Core.Diagrams;

/// <param name="Theme">Name of a Mermaid theme. The other languages always take the colors of the page.</param>
public sealed record DiagramColors(string Background, string Foreground, string Font, string Theme = "");

/// <summary>Renders the diagram languages of the original to SVG, all on this computer except for PlantUML.</summary>
public static partial class Diagram
{
    public static bool NeedsServer(string language) => language.Equals("plantuml", StringComparison.OrdinalIgnoreCase);

    /// <summary>Throws with a message for the reader if the source is not valid.</summary>
    public static string ToSvg(string language, string source, DiagramColors colors)
    {
        string mermaid = language.ToLowerInvariant() switch
        {
            "mermaid" => FlowchartSource.Normalize(source),
            "flowchart" => FromFlowchart(source),
            "sequence" => FromSequence(source),
            _ => throw new NotSupportedException($"“{language}” diagrams are not supported."),
        };
        var options = new RenderOptions { Bg = colors.Background, Fg = colors.Foreground, Font = colors.Font, ResolveColors = true };
        bool isThemed = language.Equals("mermaid", StringComparison.OrdinalIgnoreCase) && ThemeOf(colors) is not null;
        if (isThemed) options = Themed(options, colors);
        bool isGraph = isThemed && Graph().IsMatch(mermaid);
        string svg = MermaidRenderer.RenderSvg(mermaid.Replace("\r", "", StringComparison.Ordinal), options);
        return isGraph ? LikeMermaid(svg, options, ThemeOf(colors)!.Value.Label) : svg;
    }

    [GeneratedRegex(@"^\s*(?:%%[^\n]*\n\s*)*(?:graph|flowchart|stateDiagram)\b")]
    private static partial Regex Graph();

    /// <summary>Square boxes, plain letters of 16 px and labels on a grey ground instead of the smaller pills of the library.</summary>
    private static string LikeMermaid(string svg, RenderOptions options, string label)
    {
        // The library gives decisions a color of their own. One that differs from it comes from the source and stays.
        var decision = Regex.Match(MermaidRenderer.RenderSvg("graph TD\n  a{a}", options), "<polygon[^>]* fill=\"([^\"]+)\"");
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
                    box.SetAttributeValue("fill", label);
                    if (!double.TryParse((string?)box.Attribute("width"), CultureInfo.InvariantCulture, out double width) || !double.TryParse((string?)box.Attribute("x"), CultureInfo.InvariantCulture, out double x)) continue;
                    // The letters grow from 12 to 14 units, and the pill has room for its round ends.
                    double text = Math.Max(0, width - 18) * 14 / 12 + 6;
                    box.SetAttributeValue("x", x + (width - text) / 2);
                    box.SetAttributeValue("width", text);
                }
            else if (kind == "node")
            {
                string shape = (string?)group.Attribute("data-shape") ?? "";
                foreach (var part in group.Elements())
                {
                    if (shape == "rectangle" && part.Name.LocalName == "rect")
                    {
                        part.SetAttributeValue("rx", null);
                        part.SetAttributeValue("ry", null);
                    }
                    if (shape == "diamond" && part.Name.LocalName == "polygon" && (string?)part.Attribute("fill") == decision.Groups[1].Value)
                    {
                        part.SetAttributeValue("fill", options.Surface);
                        part.SetAttributeValue("stroke", options.Border);
                    }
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

    /// <summary>The colors of a theme of Mermaid.</summary>
    private static (string Surface, string Border, string Line, string Text, string Label)? ThemeOf(DiagramColors colors) => colors.Theme switch
    {
        "default" => ("#ececff", "#9370db", "#333333", "#333333", "#e8e8e8"),
        "forest" => ("#cde498", "#13540c", "#008000", "#000000", "#e8e8e8"),
        "neutral" => ("#eeeeee", "#999999", "#666666", "#111111", "#ffffff"),
        "base" => ("#fff4dd", "#ecdcb9", "#0b0b0b", "#000b22", "#fff4dd"),
        "dark" => ("#1f2020", "#cccccc", "#d3d3d3", "#cccccc", "#585858"),
        _ => null,
    };

    private static RenderOptions Themed(RenderOptions options, DiagramColors colors)
    {
        var (surface, border, line, text, _) = ThemeOf(colors)!.Value;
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
            string quoted = $"\"{(text.Length == 0 ? name : text).Replace("\"", "#quot;", StringComparison.Ordinal)}\"";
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

    // ---- js-sequence-diagrams ----------------------------------------------------------------------------------

    [GeneratedRegex(@"^\s*(.+?)\s*(-->>|->>|-->|->)\s*(.+?)\s*:\s*(.*)$")]
    private static partial Regex SequenceSignal();

    [GeneratedRegex(@"^\s*note\s+(left of|right of|over)\s+(.+?)\s*:\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex SequenceNote();

    internal static string FromSequence(string source)
    {
        var actors = new Dictionary<string, string>();
        var declarations = new StringBuilder();
        var body = new StringBuilder();
        string? title = null;
        foreach (string raw in source.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith("title", StringComparison.OrdinalIgnoreCase) && line.IndexOf(':') is > 0 and var colon) title = line[(colon + 1)..].Trim();
            else if (line.StartsWith("participant ", StringComparison.OrdinalIgnoreCase))
            {
                string[] names = Regex.Split(line[12..], @"\s+as\s+", RegexOptions.IgnoreCase);
                string id = Actor(names[^1], names[0]);
                if (id.Length == 0) throw new FormatException($"Cannot read “{line}”");
            }
            else if (SequenceNote().Match(line) is { Success: true } note)
                body.Append("  Note ").Append(note.Groups[1].Value.ToLowerInvariant()).Append(' ').Append(string.Join(",", note.Groups[2].Value.Split(',').Select(n => Actor(n)))).Append(": ").Append(Message(note.Groups[3].Value)).Append('\n');
            else if (SequenceSignal().Match(line) is { Success: true } signal)
                body.Append("  ").Append(Actor(signal.Groups[1].Value)).Append(signal.Groups[2].Value switch { "->" => "->>", "-->" => "-->>", "->>" => "-)", _ => "--)" }).Append(Actor(signal.Groups[3].Value)).Append(": ").Append(Message(signal.Groups[4].Value)).Append('\n');
            else throw new FormatException($"Cannot read “{line}”");
        }
        if (actors.Count == 0) throw new FormatException("The diagram has no elements");
        return $"sequenceDiagram\n{(title is null ? "" : $"  title: {title}\n")}{declarations}{body}";

        string Actor(string name, string? shown = null)
        {
            name = name.Trim().Trim('"');
            if (actors.TryGetValue(name, out var id)) return id;
            id = actors[name] = "p" + actors.Count;
            declarations.Append("  participant ").Append(id).Append(" as ").Append(Message((shown ?? name).Trim().Trim('"'))).Append('\n');
            return id;
        }

        static string Message(string text) => text.Length == 0 ? " " : text.Replace(@"\n", "<br/>", StringComparison.Ordinal).Replace(";", "#59;", StringComparison.Ordinal);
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
