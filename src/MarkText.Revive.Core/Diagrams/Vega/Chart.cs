using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MarkText.Revive.Core.Diagrams.Vega;

/// <summary>
/// Draws charts written in Vega-Lite. The original uses the JavaScript library; this covers the static part of the language:
/// single, layered, combined and faceted charts of data that stands in the document. What it does not know, it says.
/// </summary>
public static class VegaLite
{
    /// <summary>The theme "latimes" of vega-themes (BSD-3-Clause), which the original uses on light pages.</summary>
    private const string Light = """
        {"background":"#ffffff","title":{"anchor":"start","color":"#000000","fontSize":22,"fontWeight":"normal"},
        "arc":{"fill":"#82c6df"},"area":{"fill":"#82c6df"},"line":{"stroke":"#82c6df","strokeWidth":2},"trail":{"fill":"#82c6df"},"rect":{"fill":"#82c6df"},
        "axis":{"labelFontSize":11.5,"titleFontSize":13,"titleFontWeight":"normal"},"axisX":{"labelAngle":0,"labelPadding":4,"tickSize":3},
        "axisY":{"maxExtent":45,"minExtent":45,"tickSize":2,"titleAlign":"left","titleAngle":0,"titleX":-45,"titleY":-11},
        "legend":{"labelFontSize":11.5,"symbolType":"square","titleFontSize":13,"titleFontWeight":"normal"},
        "range":{"category":["#ec8431","#829eb1","#c89d29","#3580b1","#adc839","#ab7fb4"],"diverging":["#e68a4f","#f4bb6a","#f9e39c","#dadfe2","#a6b7c6","#849eae"],
        "heatmap":["#fbf2c7","#f9e39c","#f8d36e","#f4bb6a","#e68a4f","#d15a40","#ab4232"],"ordinal":["#fbf2c7","#f9e39c","#f8d36e","#f4bb6a","#e68a4f","#d15a40","#ab4232"],"ramp":["#fbf2c7","#f9e39c","#f8d36e","#f4bb6a","#e68a4f","#d15a40","#ab4232"]}}
        """;

    /// <summary>The theme "dark" of the same package.</summary>
    private const string Dark = """
        {"background":"#333","view":{"stroke":"#888"},"title":{"color":"#fff","subtitleColor":"#fff"},"axis":{"domainColor":"#fff","gridColor":"#888","tickColor":"#fff","labelColor":"#fff","titleColor":"#fff"},
        "legend":{"labelColor":"#fff","titleColor":"#fff"},"header":{"labelColor":"#fff","titleColor":"#fff"}}
        """;

    public static string ToSvg(string source, string font, bool isDark)
    {
        Effort.Begin();
        var root = JsonNode.Parse(source, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 60 }) as JsonObject
            ?? throw new FormatException("A chart is an object in braces.");
        if (root.Text("$schema")?.Contains("/vega/", StringComparison.Ordinal) == true) throw new NotSupportedException("This is a chart in the language of Vega. Only Vega-Lite is supported.");
        var config = (JsonObject)JsonNode.Parse(isDark ? Dark : Light)!;
        if (root["config"] is JsonObject own) Merge(config, own);
        var plot = new Plot(root, config).Draw();
        const double Padding = 5;
        double padding = root["padding"] is JsonValue p ? Value.Number(Value.Of(p)) : Padding;
        double left = -Math.Ceiling(-plot.Left - 0.01), top = -Math.Ceiling(-plot.Top - 0.01), width = Math.Ceiling(plot.Right - left) + 2 * padding, height = Math.Ceiling(plot.Bottom - top) + 2 * padding;
        if (!double.IsFinite(width) || !double.IsFinite(height)) throw new FormatException("The chart is empty.");
        if (width > 20_000 || height > 20_000) throw new NotSupportedException("The chart is too large.");
        string background = root.Text("background") ?? config.Text("background") ?? "#ffffff";
        return string.Create(CultureInfo.InvariantCulture, $"""
            <svg xmlns="http://www.w3.org/2000/svg" width="{Picture.N(width)}" height="{Picture.N(height)}" viewBox="0 0 {Picture.N(width)} {Picture.N(height)}" font-family="{Picture.Escape(font)}">{(background is "transparent" or "none" ? "" : $"<rect width=\"100%\" height=\"100%\" fill=\"{Plot.Paint(background)}\"/>")}<g transform="translate({Picture.N(padding - left)},{Picture.N(padding - top)})" fill="none" stroke-miterlimit="4">{plot.Svg}</g></svg>
            """);
    }

    internal static void Merge(JsonObject into, JsonObject from)
    {
        foreach (var (name, value) in from)
        {
            if (value is JsonObject inner && into[name] is JsonObject known) Merge(known, inner);
            else into[name] = value?.DeepClone();
        }
    }
}
