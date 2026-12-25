using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MarkText.Revive.Core.Diagrams;

/// <summary>
/// Sequence diagrams in the language of js-sequence-diagrams, in both styles of the original, drawn by hand or with
/// straight lines. The distances are those of that library, strokes by hand tremble by up to a 25th of their length.
/// </summary>
internal sealed partial class SequenceSketch
{
    private const double Margin = 10, FontSize = 16, LineHeight = 20, Baseline = 15, SelfWidth = 20;

    private enum Side { Signal, Left, Right, Over }

    private sealed class Actor(string name)
    {
        public readonly string[] Name = Lines(name);
        public double X, Width, Right;
        public readonly Dictionary<int, double> Distances = [];
        public double Center => X + Width / 2;
    }

    private sealed record Step(Side Side, int From, int To, string[] Text, bool IsDashed = false, bool IsOpen = false)
    {
        public double Width, Height;
    }

    [GeneratedRegex(@"^(.+?)\s*(-->>|->>|-->|->)\s*(.+?)\s*:\s*(.*)$")]
    private static partial Regex Signal();

    [GeneratedRegex(@"^note\s+(left of|right of|over)\s+(.+?)\s*:\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Note();

    [GeneratedRegex(@"^title\s*:\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Title();

    private readonly List<Actor> _actors = [];
    private readonly Dictionary<string, int> _names = [];
    private readonly List<Step> _steps = [];
    private readonly StringBuilder _svg = new();
    private readonly DiagramColors _colors;
    private string[]? _title;
    private uint _random = 2463534242;

    private SequenceSketch(DiagramColors colors) => _colors = colors;

    public static string ToSvg(string source, DiagramColors colors)
    {
        var sketch = new SequenceSketch(colors);
        sketch.Read(source);
        return sketch.Draw();
    }

    private static string[] Lines(string text) => [.. text.Trim().Trim('"').Split(@"\n").Select(static l => l.Trim())];

    private void Read(string source)
    {
        foreach (string raw in source.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (Title().Match(line) is { Success: true } title) _title = Lines(title.Groups[1].Value);
            else if (line.StartsWith("participant ", StringComparison.OrdinalIgnoreCase))
            {
                string[] names = Regex.Split(line[12..], @"\s+as\s+", RegexOptions.IgnoreCase);
                if (names[^1].Trim().Length == 0) throw new FormatException($"Cannot read “{line}”");
                Find(names[^1], names[0]);
            }
            else if (Note().Match(line) is { Success: true } note)
            {
                var side = note.Groups[1].Value.ToLowerInvariant() switch { "left of" => Side.Left, "right of" => Side.Right, _ => Side.Over };
                int[] over = [.. note.Groups[2].Value.Split(',').Select(n => Find(n))];
                _steps.Add(new Step(side, over.Min(), over.Max(), Lines(note.Groups[3].Value)));
            }
            else if (Signal().Match(line) is { Success: true } signal)
            {
                string arrow = signal.Groups[2].Value;
                int from = Find(signal.Groups[1].Value), to = Find(signal.Groups[3].Value);
                _steps.Add(new Step(Side.Signal, from, to, Lines(signal.Groups[4].Value), arrow.StartsWith("--", StringComparison.Ordinal), arrow.EndsWith(">>", StringComparison.Ordinal)));
            }
            else throw new FormatException($"Cannot read “{line}”");
        }
        if (_actors.Count == 0) throw new FormatException("The diagram has no elements");
    }

    private int Find(string name, string? shown = null)
    {
        name = name.Trim().Trim('"');
        if (_names.TryGetValue(name, out int index)) return index;
        _actors.Add(new Actor(shown ?? name));
        return _names[name] = _actors.Count - 1;
    }

    private double Measure(string[] lines) => lines.Max(l => (_colors.IsSimple ? null : _colors.MeasureHand?.Invoke(l)) ?? l.Sum(static c => c >= 0x2E80 ? 1 : 0.602)) * FontSize;

    // ---- Layout ------------------------------------------------------------------------------------------------

    private void KeepApart(int a, int b, double distance)
    {
        if (a < 0) _actors[b].X = Math.Max(distance - _actors[b].Width / 2, _actors[b].X);
        else if (b >= _actors.Count) _actors[a].Right = Math.Max(distance, _actors[a].Right);
        else _actors[a].Distances[b] = Math.Max(distance, _actors[a].Distances.GetValueOrDefault(b));
    }

    private string Draw()
    {
        double actorHeight = 0, stepsHeight = 0;
        foreach (var actor in _actors)
        {
            actor.Width = Measure(actor.Name) + 40;
            actorHeight = Math.Max(actorHeight, actor.Name.Length * LineHeight + 40);
        }
        foreach (var step in _steps)
        {
            bool isSelf = step.Side == Side.Signal && step.From == step.To;
            double around = step.Side == Side.Signal ? 20 : 30;
            step.Width = Measure(step.Text) + around + (isSelf ? SelfWidth : 0);
            step.Height = step.Text.Length * LineHeight + around;
            stepsHeight += step.Height;
            switch (step.Side)
            {
                case Side.Signal: KeepApart(Math.Min(step.From, step.To), isSelf ? step.From + 1 : Math.Max(step.From, step.To), step.Width); break;
                case Side.Left: KeepApart(step.From - 1, step.From, step.Width + 20); break;
                case Side.Right: KeepApart(step.To, step.To + 1, step.Width + 20); break;
                case Side.Over when step.From != step.To: KeepApart(step.From, step.To, step.Width - 40); break;
                default:
                    KeepApart(step.From - 1, step.From, step.Width / 2);
                    KeepApart(step.From, step.From + 1, step.Width / 2);
                    break;
            }
        }
        double width = 0;
        foreach (var actor in _actors)
        {
            actor.X = Math.Max(width, actor.X);
            foreach (var (other, distance) in actor.Distances)
            {
                var next = _actors[other];
                next.X = Math.Max(next.X, actor.Center + Math.Max(distance, Math.Max(actor.Width, next.Width) / 2) - next.Width / 2);
            }
            width = actor.X + actor.Width + actor.Right;
        }
        double top = Margin;
        if (_title is not null)
        {
            double titleWidth = Measure(_title) + 10, titleHeight = _title.Length * LineHeight + 10;
            Box(Margin, Margin, titleWidth, titleHeight);
            Text(Margin + 5, Margin + 5, _title);
            (width, top) = (Math.Max(width, titleWidth), top + titleHeight);
        }
        double steps = top + actorHeight, bottom = steps + stepsHeight;
        foreach (var actor in _actors)
        {
            Line(actor.Center, steps - Margin, actor.Center, bottom + Margin);
            foreach (double y in (double[])[top, bottom])
            {
                Box(actor.X + Margin, y + Margin, actor.Width - 20, actorHeight - 20);
                Text(actor.Center, y + (actorHeight - actor.Name.Length * LineHeight) / 2, actor.Name, isCentered: true);
            }
        }
        foreach (var step in _steps)
        {
            Draw(step, steps);
            steps += step.Height;
        }
        string right = N(width + 2 * Margin), end = N(bottom + actorHeight + Margin);
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{right}\" height=\"{end}\" viewBox=\"0 0 {right} {end}\" font-family=\"{Escape(_colors.IsSimple ? "DejaVu Sans Mono, Consolas, monospace" : DiagramColors.HandFonts)}\" font-size=\"{N(FontSize)}\">{_svg}</svg>";
    }

    private void Draw(Step step, double y)
    {
        double a = _actors[step.From].Center, b = _actors[step.To].Center;
        if (step.Side == Side.Signal && step.From == step.To)
        {
            double y1 = y + 10, y2 = y + step.Height - 5;
            Text(a + SelfWidth + 5, y + (step.Height - step.Text.Length * LineHeight) / 2, step.Text);
            Line(a, y1, a + SelfWidth, y1, step.IsDashed);
            Line(a + SelfWidth, y1, a + SelfWidth, y2, step.IsDashed);
            Line(a + SelfWidth, y2, a, y2, step.IsDashed);
            Arrow(a, y2, -1, step.IsOpen);
            return;
        }
        if (step.Side == Side.Signal)
        {
            double line = y + step.Height - 10;
            Text((a + b) / 2, line - step.Text.Length * LineHeight - 2, step.Text, isCentered: true);
            Line(a, line, b, line, step.IsDashed);
            Arrow(b, line, Math.Sign(b - a), step.IsOpen);
            return;
        }
        double width = step.Side == Side.Over && a != b ? b - a + 40 : step.Width;
        double x = step.Side switch { Side.Right => a + Margin, Side.Left => a - Margin - width, _ => a != b ? a - 20 : a - width / 2 };
        Box(x + Margin, y + Margin, width - 20, step.Height - 20);
        Text(x + Margin + 5, y + Margin + 5, step.Text);
    }

    // ---- Strokes -----------------------------------------------------------------------------------------------

    private static string N(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
    private static string Escape(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal);

    /// <summary>The same source always gives the same picture.</summary>
    private double Next()
    {
        _random ^= _random << 13;
        _random ^= _random >> 17;
        _random ^= _random << 5;
        return _random / (double)uint.MaxValue;
    }

    private string Stroke(double x1, double y1, double x2, double y2)
    {
        if (_colors.IsSimple) return $"L{N(x2)},{N(y2)}";
        double most = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1)) / 25;
        double r1 = Math.Clamp(Next(), 0.2, 0.8), r2 = Math.Clamp(Next(), 0.2, 0.8), dx = Next() > 0.5 ? most : -most, dy = Next() > 0.5 ? most : -most;
        return $"C{N((x2 - x1) * r1 + x1 + dx)},{N((y2 - y1) * r1 + y1 + dy)} {N((x2 - x1) * r2 + x1 - dx)},{N((y2 - y1) * r2 + y1 - dy)} {N(x2)},{N(y2)}";
    }

    private void Line(double x1, double y1, double x2, double y2, bool isDashed = false) =>
        _svg.Append(CultureInfo.InvariantCulture, $"<path d=\"M{N(x1)},{N(y1)}{Stroke(x1, y1, x2, y2)}\" fill=\"none\" stroke=\"{_colors.Foreground}\" stroke-width=\"2\"{(isDashed ? " stroke-dasharray=\"6 2\"" : "")}/>");

    private void Box(double x, double y, double w, double h) => _svg.Append(CultureInfo.InvariantCulture,
        $"<path d=\"M{N(x)},{N(y)}{Stroke(x, y, x + w, y)}{Stroke(x + w, y, x + w, y + h)}{Stroke(x + w, y + h, x, y + h)}{Stroke(x, y + h, x, y)}Z\" fill=\"{_colors.Background}\" stroke=\"{_colors.Foreground}\" stroke-width=\"2\"/>");

    private void Arrow(double x, double y, int direction, bool isOpen)
    {
        string head = $"M{N(x - 9 * direction)},{N(y - 5)} L{N(x)},{N(y)} L{N(x - 9 * direction)},{N(y + 5)}";
        _svg.Append(isOpen ? $"<path d=\"{head}\" fill=\"none\" stroke=\"{_colors.Foreground}\" stroke-width=\"2\"/>" : $"<path d=\"{head} Z\" fill=\"{_colors.Foreground}\"/>");
    }

    private void Text(double x, double y, string[] lines, bool isCentered = false)
    {
        foreach (string line in lines)
        {
            _svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{N(x)}\" y=\"{N(y + Baseline)}\" fill=\"{_colors.Foreground}\"{(isCentered ? " text-anchor=\"middle\"" : "")}>{Escape(line)}</text>");
            y += LineHeight;
        }
    }
}
