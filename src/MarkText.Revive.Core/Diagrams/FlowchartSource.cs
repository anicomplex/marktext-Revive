using System.Text;
using System.Text.RegularExpressions;

namespace MarkText.Revive.Core.Diagrams;

/// <summary>
/// Rewrites Mermaid flowcharts into the plain subset that the renderer reads well: one statement per line, blanks
/// around links, labels between bars. Lines it does not understand stay as they are.
/// </summary>
internal static partial class FlowchartSource
{
    [GeneratedRegex(@"^\s*(graph|flowchart)\b", RegexOptions.Multiline)] private static partial Regex Header();
    [GeneratedRegex(@"\G\s*(?<both>[<ox](?=[-=]))?(?<line>--+|==+|-\.+-?)(?<head>>|[ox](?!\w))?\s*")] private static partial Regex Link();
    [GeneratedRegex(@"\G\s*(?<text>.+?)\s*(?<line>--+|==+|\.+-)(?<head>[>ox])?(?=[\s\w&]|$)\s*")] private static partial Regex LinkEnd();
    [GeneratedRegex(@"\G\s*(?<id>[\p{L}\p{N}_][\p{L}\p{N}_.]*(?:-[\p{L}\p{N}_]+)*)")] private static partial Regex Id();
    [GeneratedRegex(@"\G:::([\w-]+)")] private static partial Regex Class();
    [GeneratedRegex(@"^\s*(subgraph|end|direction|classDef|class|style|linkStyle|click|accTitle|accDescr|graph|flowchart|%%)\b?")] private static partial Regex Keyword();
    [GeneratedRegex(@"label\s*:\s*(?:""([^""]*)""|([^,}]*))")] private static partial Regex ShapeLabel();
    [GeneratedRegex(@"shape\s*:\s*([\w-]+)")] private static partial Regex ShapeName();

    private static readonly (string Open, string[] Close)[] s_shapes =
    [
        ("(((", [")))"]), ("((", ["))"]), ("([", ["])"]), ("[[", ["]]"]), ("[(", [")]"]), ("{{", ["}}"]), ("[/", ["/]", @"\]"]), (@"[\", [@"\]", "/]"]), ("[", ["]"]), ("(", [")"]), ("{", ["}"]), (">", ["]"]),
    ];

    public static string Normalize(string source)
    {
        if (!Header().IsMatch(source)) return source;
        var result = new StringBuilder(source.Length + 64);
        bool isStarted = false;
        foreach (string line in Statements(source))
        {
            string trimmed = line.Trim();
            if (!isStarted)
            {
                isStarted = Header().IsMatch(trimmed);
                result.Append(line).Append('\n');
                continue;
            }
            // Pictures cannot be clicked, and comments may contain anything.
            if (trimmed.Length == 0 || trimmed.StartsWith("%%", StringComparison.Ordinal) || trimmed.StartsWith("click ", StringComparison.Ordinal)) continue;
            if (Keyword().IsMatch(trimmed) || !Rewrite(trimmed, result)) result.Append(line).Append('\n');
        }
        return result.ToString();
    }

    /// <summary>Lines, with semicolons as further separators outside of quotes, brackets and entities.</summary>
    private static List<string> Statements(string source)
    {
        var lines = new List<string>();
        foreach (string line in source.Split('\n'))
        {
            int start = 0, depth = 0;
            bool isQuoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"') isQuoted = !isQuoted;
                else if (c is '[' or '(' or '{') depth++;
                else if (c is ']' or ')' or '}') depth--;
                else if (c == ';' && !isQuoted && depth <= 0)
                {
                    lines.Add(line[start..i]);
                    start = i + 1;
                }
            }
            lines.Add(line[start..]);
        }
        return lines;
    }

    private static bool Rewrite(string line, StringBuilder result)
    {
        int at = 0;
        var output = new StringBuilder();
        if (ReadNodes(line, ref at) is not { } from) return false;
        if (at >= line.Length)
        {
            foreach (string node in from) output.Append("  ").Append(node).Append('\n');
            result.Append(output);
            return true;
        }
        while (at < line.Length)
        {
            if (Link().Match(line, at) is not { Success: true } link || link.Length == 0) return false;
            at += link.Length;
            string body = link.Groups["line"].Value, head = link.Groups["head"].Value, label = "";
            bool isBoth = link.Groups["both"].Value.Length > 0;
            if (at < line.Length && line[at] == '|')
            {
                int close = line.IndexOf('|', at + 1);
                if (close < 0) return false;
                label = line[(at + 1)..close].Trim();
                at = close + 1;
            }
            else if (head.Length == 0 && body is "--" or "==" or "-.")
            {
                if (LinkEnd().Match(line, at) is not { Success: true } end) return false;
                label = end.Groups["text"].Value;
                head = end.Groups["head"].Value;
                at += end.Length;
            }
            if (ReadNodes(line, ref at) is not { } to) return false;
            bool hasArrow = head.Length > 0;
            string arrow = body[0] == '=' ? hasArrow ? "==>" : "===" : body.Contains('.') ? hasArrow ? "-.->" : "-.-" : hasArrow ? "-->" : "---";
            if (isBoth && hasArrow) arrow = "<" + arrow;
            foreach (string a in from)
                foreach (string b in to) output.Append("  ").Append(a).Append(' ').Append(arrow).Append(label.Length > 0 ? $"|{label}|" : "").Append(' ').Append(b).Append('\n');
            // The shapes were given above, from here on the names are enough.
            from = [.. to.Select(static n => Id().Match(n).Groups["id"].Value)];
        }
        result.Append(output);
        return true;
    }

    private static List<string>? ReadNodes(string line, ref int at)
    {
        var nodes = new List<string>();
        while (true)
        {
            if (Id().Match(line, at) is not { Success: true } id) return null;
            at += id.Length;
            string node = id.Groups["id"].Value;
            if (at + 1 < line.Length && line[at] == '@' && line[at + 1] == '{')
            {
                int close = line.IndexOf('}', at);
                if (close < 0) return null;
                string settings = line[at..(close + 1)];
                var label = ShapeLabel().Match(settings);
                string text = label.Success ? label.Groups[1].Value + label.Groups[2].Value.Trim() : node;
                var (open, end) = ShapeName().Match(settings).Groups[1].Value switch
                {
                    "circle" or "circ" => ("((", "))"), "rounded" or "event" => ("(", ")"), "stadium" or "pill" or "terminal" => ("([", "])"), "diam" or "diamond" or "decision" => ("{", "}"), "hex" or "hexagon" => ("{{", "}}"),
                    "cyl" or "cylinder" or "database" or "db" => ("[(", ")]"), "subproc" or "subroutine" => ("[[", "]]"), "dbl-circ" or "double-circle" => ("(((", ")))"), _ => ("[", "]"),
                };
                node += $"{open}\"{text}\"{end}";
                at = close + 1;
            }
            else
            {
                foreach (var (open, closes) in s_shapes)
                {
                    if (string.CompareOrdinal(line, at, open, 0, open.Length) != 0) continue;
                    int end = CloseOf(line, at + open.Length, closes);
                    if (end < 0) continue;
                    node += line[at..end];
                    at = end;
                    break;
                }
            }
            if (Class().Match(line, at) is { Success: true } style)
            {
                node += style.Value;
                at += style.Length;
            }
            nodes.Add(node);
            int next = at;
            while (next < line.Length && line[next] == ' ') next++;
            if (next < line.Length && line[next] == '&')
            {
                at = next + 1;
                continue;
            }
            if (next >= line.Length) at = next;
            return nodes;
        }
    }

    private static int CloseOf(string line, int from, string[] closes)
    {
        bool isQuoted = false;
        for (int i = from; i < line.Length; i++)
        {
            if (line[i] == '"') isQuoted = !isQuoted;
            if (isQuoted) continue;
            foreach (string close in closes)
                if (string.CompareOrdinal(line, i, close, 0, close.Length) == 0)
                {
                    // "))" also ends "(text (more))".
                    int end = i + close.Length;
                    if (close.Length > 1 || !line.AsSpan(from, i - from).Contains('(') || close != ")") return end;
                    int depth = 0;
                    for (int k = from; k < i; k++) depth += line[k] == '(' ? 1 : line[k] == ')' ? -1 : 0;
                    if (depth <= 0) return end;
                }
        }
        return -1;
    }
}
