using System.Globalization;
using MarkText.Revive.Core.Diagrams;
using MarkText.Revive.Core.Html;

namespace MarkText.Revive.Editor;

internal enum DiagramState : byte { Loading, Ready, Failed, NeedsConsent }

internal sealed class DiagramEntry
{
    public DiagramState State { get; set; }
    public Drawing? Drawing { get; set; }
    public Size Size { get; set; }
    public string? Error { get; set; }
    public string? Svg { get; set; }
}

/// <summary>Renders diagrams on worker threads. PlantUML needs a server, which is asked only after a click.</summary>
internal sealed class DiagramStore
{
    private const int MostKept = 200;
    private readonly Dictionary<(string, string, DiagramColors), DiagramEntry> _entries = [];
    private readonly HashSet<string> _allowed = [];
    private readonly Dictionary<string, string> _answers = [];

    /// <summary>Takes over what a server already drew, so that another thread does not have to ask again.</summary>
    public void Adopt(DiagramStore other)
    {
        foreach (var ((language, source, _), entry) in other._entries) if (entry.Svg is not null && Diagram.NeedsServer(language)) _answers[source] = entry.Svg;
    }

    /// <summary>What the server drew for a source, if it was asked.</summary>
    public string? AnswerFor(string source) => _answers.GetValueOrDefault(source) ?? _entries.FirstOrDefault(e => e.Key.Item2 == source && e.Value.Svg is not null).Value?.Svg;

    public string PlantUmlServer { get; set; } = "https://www.plantuml.com/plantuml";
    public event Action<DiagramEntry>? Loaded;

    public DiagramEntry Get(string language, string source, DiagramColors colors)
    {
        language = language.ToLowerInvariant();
        if (_entries.TryGetValue((language, source, colors), out var entry)) return entry;
        if (_entries.Count >= MostKept) _entries.Clear();
        entry = _entries[(language, source, colors)] = new DiagramEntry();
        if (Diagram.NeedsServer(language) && !_allowed.Contains(source) && !_answers.ContainsKey(source)) entry.State = DiagramState.NeedsConsent;
        else Render(entry, language, source, colors);
        return entry;
    }

    public void Allow(string source)
    {
        _allowed.Add(source);
        foreach (var key in _entries.Keys.Where(k => k.Item2 == source).ToList()) _entries.Remove(key);
    }

    private async void Render(DiagramEntry entry, string language, string source, DiagramColors colors)
    {
        try
        {
            (entry.Svg, (entry.Drawing, entry.Size)) = await Task.Run(async () =>
            {
                string svg = _answers.GetValueOrDefault(source) ?? (Diagram.NeedsServer(language) ? await ImageStore.DownloadTextAsync(Diagram.PlantUmlAddress(source, PlantUmlServer)) : Diagram.ToSvg(language, source, colors));
                return (svg, Svg.Render(svg));
            });
            entry.State = DiagramState.Ready;
        }
        catch (Exception e)
        {
            // Whatever goes wrong inside of a renderer is a message in the document, never a crash.
            entry.State = DiagramState.Failed;
            entry.Error = e.Message;
        }
        Loaded?.Invoke(entry);
    }
}

/// <summary>The rendered result that stands for the source of a formula, a diagram or an HTML block.</summary>
internal sealed class Preview : IDisposable
{
    public required Block Leaf { get; set; }
    public required string Source { get; init; }
    public DiagramEntry? Diagram { get; init; }
    public HtmlPreview? Html { get; init; }

    /// <summary>Number of its first equation, if it has numbers. Formulas above can change it.</summary>
    public int? FirstNumber { get; init; }
    public bool HasReferences { get; init; }
    public IEnumerable<(TextFlow Flow, Point Origin)> Flows => Html?.Flows ?? [];
    public void Dispose() => Html?.Dispose();
}

internal sealed partial class EditorView
{
    private string SourceOf(Block leaf, int origin) => new UnitText(Session.Text, origin, leaf.Lines).Text;

    private bool IsPreviewCurrent(DrawnLayout layout, LeafState state, Block leaf, int origin)
    {
        if (layout.Content is not Preview preview) return false;
        if (ReferenceEquals(preview.Leaf, leaf)) return true;
        if (preview.Source != SourceOf(leaf, origin)) return false;
        preview.Leaf = leaf;
        return true;
    }

    private void OnDiagramLoaded(DiagramEntry entry)
    {
        bool found = false;
        foreach (var layout in _measured)
            if (layout is DrawnLayout { IsDisposed: false, IsStale: false, Content: Preview preview } && preview.Diagram == entry) layout.IsStale = found = true;
        if (found) Invalidate();
    }

    public DiagramColors DiagramColors => new(Hex(Palette.Theme.Background), Hex(Palette.Theme["editorColor"]), "Open Sans", Palette.MermaidTheme, Svg.MeasureHand, Palette.HasSimpleSequences);
    private static string Hex(Rgba color) => $"#{color.R:x2}{color.G:x2}{color.B:x2}";

    private DrawnLayout CreatePreview(TopBlock block, LeafState state, EditorUnit unit, int origin, double width, TextRole role)
    {
        var leaf = unit.Leaf;
        string source = SourceOf(leaf, origin);
        double padding = Snap(Palette.FontSize);
        switch (leaf.Kind)
        {
            case BlockKind.MathBlock when string.IsNullOrWhiteSpace(source):
                return Message($"< {Services.Text("Empty Mathematical Formula")} >", null);
            case BlockKind.MathBlock:
            {
                var formula = new FormulaVisual(Palette, source, true, Palette.FontSize, Palette.Brush("editorColor"), width, "", NumberOf(source, block), LabelsFor(source));
                if (formula.ErrorText is { } error) return Message(error, null, isError: true);
                return Layout(formula.Height + padding * 2, dc => formula.Draw(dc, new Point(0, padding)), new Preview { Leaf = leaf, Source = source, FirstNumber = formula.FirstNumber, HasReferences = formula.HasReferences });
            }
            case BlockKind.Paragraph:
            {
                _hasContents = true;
                var headings = ShownHeadings();
                if (headings.Count == 0) return Message($"< {Services.Text("revive.noHeadings")} >", null);
                var list = new HtmlPreview(Palette, headings, width);
                return Layout(list.Height, list.Draw, new Preview { Leaf = leaf, Source = source, Html = list });
            }
            case BlockKind.HtmlBlock:
            {
                var root = HtmlNode.Parse(source);
                var sections = root.Descendants().Where(static d => d.Name == "details").ToList();
                var html = new HtmlPreview(Palette, root, width, CreateObject, node => node["open"] is not null ^ state.Toggled?.Contains(sections.IndexOf(node)) == true);
                // Comments and anchors have no size, but must stay reachable for the mouse.
                double height = Math.Max(html.Height, Palette.TypographyOf.LineHeight * (html.Flows.Count == 0 ? 0.6 : 1));
                return Layout(height, html.Flows.Count > 0 ? html.Draw : dc => DrawHtmlHint(dc, source, width, height), new Preview { Leaf = leaf, Source = source, Html = html });
            }
        }

        string language = UnitBuilder.LanguageOf(leaf, Session.Text, origin);
        if (string.IsNullOrWhiteSpace(source)) return Message($"< {Services.Text("Empty Diagram")} >", null);
        var diagram = Services.Diagrams.Get(language, source, DiagramColors);
        switch (diagram.State)
        {
            case DiagramState.Ready:
                state.Diagram = diagram;
                break;
            case DiagramState.Failed:
                return Message($"< {Services.Text("Invalid Diagram Code")} >\n{diagram.Error}", diagram, isError: true);
            case DiagramState.NeedsConsent:
                return Message(Palette.Page is not null ? source : $"{Services.Text("revive.loadPlantUml")}\n{Services.Diagrams.PlantUmlServer}\n\n{source}", diagram);
            case DiagramState.Loading when state.Diagram is null:
                return Message(Services.Text("Loading..."), diagram);
        }
        var shown = state.Diagram!;
        double scale = Math.Min(Math.Min(Palette.Zoom, width / shown.Size.Width), (MaxObjectHeight - padding) / shown.Size.Height), diagramWidth = shown.Size.Width * scale, diagramHeight = shown.Size.Height * scale;
        return Layout(diagramHeight + padding, dc =>
        {
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, Snap((width - diagramWidth) / 2), Snap(padding / 2)));
            dc.DrawDrawing(shown.Drawing);
            dc.Pop();
        }, new Preview { Leaf = leaf, Source = source, Diagram = diagram });

        DrawnLayout Layout(double height, Action<DrawingContext> draw, Preview preview) =>
            new(Snap(height), unit.Start, draw) { Version = _version, Width = width, BuiltStart = unit.Start, Role = role, Content = preview };

        DrawnLayout Message(string text, DiagramEntry? entry, bool isError = false)
        {
            var typeface = isError ? new Typeface(Palette.CodeFont, FontStyles.Italic, FontWeights.Normal, FontStretches.Normal) : new Typeface(Palette.BodyFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, isError ? 14 * Palette.Zoom : Palette.FontSize, Palette.Brush(isError ? "deleteColor" : "editorColor50"), null, Palette.Formatting, Palette.PixelsPerDip)
            {
                MaxTextWidth = Math.Max(20, width - 2 * padding), TextAlignment = TextAlignment.Center, MaxLineCount = 40, Trimming = TextTrimming.CharacterEllipsis,
            };
            return Layout(formatted.Height + padding * 2, dc => dc.DrawText(formatted, new Point(padding, padding)), new Preview { Leaf = leaf, Source = source, Diagram = entry });
        }
    }

    private void DrawHtmlHint(DrawingContext dc, string source, double width, double height)
    {
        var text = new FormattedText(source.Split('\n')[0], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Palette.CodeFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), Palette.CodeSize * 0.8, Palette.Brush("editorColor10"), null, Palette.Formatting, Palette.PixelsPerDip)
        {
            MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
        };
        if (Palette.Page is null) dc.DrawText(text, new Point(0, (height - text.Height) / 2));
    }

    /// <summary>A click on a preview that does not lead into its source.</summary>
    private bool ClickPreview(Placed placed, Point point)
    {
        if (placed.Layout is not DrawnLayout { Content: Preview preview } layout) return false;
        var local = ToUnit(placed, point);
        if (preview.Diagram is { State: DiagramState.NeedsConsent })
        {
            Services.Diagrams.Allow(preview.Source);
            layout.IsStale = true;
            Invalidate();
            return true;
        }
        if (preview.Html is not { } html) return false;
        foreach (var (bounds, details) in html.Summaries)
        {
            if (!bounds.Contains(local)) continue;
            var root = details;
            while (root.Parent is not null) root = root.Parent;
            int index = root.Descendants().Where(static d => d.Name == "details").ToList().IndexOf(details);
            var state = ((BlockLayout)Session.Markdown.Blocks[placed.Block].ViewState!).Leaf(placed.Unit.Leaf);
            if (!(state.Toggled ??= []).Remove(index)) state.Toggled.Add(index);
            layout.IsStale = true;
            Invalidate();
            return true;
        }
        return false;
    }
}
