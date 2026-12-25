using System.Globalization;
using MarkText.Revive.Core.Html;

namespace MarkText.Revive.Editor;

/// <summary>Services that all editors of the application share.</summary>
internal sealed class EditorServices
{
    public ImageStore Images { get; } = new();
    public DiagramStore Diagrams { get; } = new();
    public Func<string, string> Text { get; set; } = static key => key;

    /// <summary>Misspelled ranges of a text, or null while they are not known yet. Null altogether turns the check off.</summary>
    public Func<string, IReadOnlyList<(int Start, int Length)>?>? Misspellings { get; set; }
}

internal sealed partial class EditorView
{
    public required EditorServices Services
    {
        get;
        init
        {
            field = value;
            Subscribe(value, this);
        }
    }

    /// <summary>Folder that relative addresses start from.</summary>
    public string? BaseFolder
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Reset();
        }
    }

    /// <summary>The stores outlive their editors, so they must not keep them alive.</summary>
    private static void Subscribe(EditorServices services, EditorView view)
    {
        var reference = new WeakReference<EditorView>(view);
        services.Images.Loaded += OnImage;
        services.Diagrams.Loaded += OnDiagram;

        void OnImage(ImageEntry entry)
        {
            if (reference.TryGetTarget(out var target)) target.OnImageLoaded(entry);
            else services.Images.Loaded -= OnImage;
        }

        void OnDiagram(DiagramEntry entry)
        {
            if (reference.TryGetTarget(out var target)) target.OnDiagramLoaded(entry);
            else services.Diagrams.Loaded -= OnDiagram;
        }
    }

    private void OnImageLoaded(ImageEntry entry)
    {
        bool found = false;
        foreach (var layout in _measured)
        {
            if (layout.IsDisposed || layout.IsStale) continue;
            foreach (var (flow, _) in layout.Flows)
            {
                if (flow.Objects is null || !flow.Objects.Exists(o => o.Visualization is ImageVisual image && image.Entry == entry)) continue;
                layout.IsStale = found = true;
            }
        }
        if (found) Invalidate();
    }

    /// <summary>Reads all pictures again, for the command of that name.</summary>
    public void ReloadImages()
    {
        Services.Images.Clear();
        Reset();
    }

    private bool UnblockImage(ProjectionRun run)
    {
        if (ImageAttributes.Read(run.Node)?.Source is not { } url) return false;
        string address = ImageStore.Resolve(url, BaseFolder);
        if (Services.Images.Get(address).State != ImageState.Blocked) return false;
        Services.Images.Allow(address);
        foreach (var layout in _measured) foreach (var (flow, _) in layout.Flows)
            if (flow.Objects?.Exists(o => o.Visualization is ImageVisual image && image.Entry.Address == address) == true) layout.IsStale = true;
        Invalidate();
        return true;
    }

    private Func<ProjectionRun, RunProperties, double, InlineVisual?> ObjectsOf(int block)
    {
        // The index is no longer right when lines are laid out later, after an edit above.
        var top = Session.Markdown.Blocks[block];
        return (run, properties, maxWidth) => CreateObject(run, properties, maxWidth, top);
    }

    private bool _hasNumbers;
    private EquationLabels? _labels;

    /// <summary>What the references of a formula point to, or null when it has none.</summary>
    private EquationLabels? LabelsFor(string source)
    {
        if (EquationLabels.ReferencesIn(source).Length == 0) return null;
        _hasNumbers = true;
        return _labels ??= new EquationLabels(Session.Text, Session.Markdown.Blocks, Session.Markdown.Options);
    }

    /// <summary>The place of the formula that the one under a point refers to.</summary>
    public int? ReferenceAt(Point point) =>
        TargetAt(point) is { Run: { Object: InlineObject.Math, Node.Literal: { } source } } && LabelsFor(source) is { } labels && FormulaRenderer.Get(source, false, 1, labels).Reference is { } label ? labels.OffsetOf(label) : null;

    /// <summary>Number of the first equation of a formula, or null when it has none.</summary>
    public int? NumberOf(string source, TopBlock? block)
    {
        if (!EquationNumbers.MayBeIn(source)) return null;
        _hasNumbers = true;
        return block is null ? 1 : EquationNumbers.FirstOf(Session.Markdown, block, source);
    }

    /// <summary>Draws the formulas anew whose numbers an edit has changed.</summary>
    private void UpdateNumbers(BlocksChangedEventArgs e)
    {
        _labels = null;
        if (!_hasNumbers || !EquationNumbers.HaveChanged(Session.Text, e, Session.Markdown.Options)) return;
        foreach (var layout in _measured)
            layout.IsStale |= layout is DrawnLayout { Content: Preview { FirstNumber: not null } or Preview { HasReferences: true } }
                || layout.Flows.Any(static f => f.Flow.Objects?.Exists(static o => o.Visualization is FormulaVisual { FirstNumber: not null } or FormulaVisual { HasReferences: true }) == true);
    }

    /// <summary>A longer list helps nobody and would take time at every change of a heading.</summary>
    private const int MostHeadings = 1000;
    private bool _hasContents;

    /// <summary>What a list of contents shows. In a very long document that is only its upper levels.</summary>
    private List<Heading> ShownHeadings()
    {
        var headings = Session.Markdown.Outline();
        for (int level = 6; level > 1 && headings.Count > MostHeadings; level--) headings.RemoveAll(h => h.Level >= level);
        return headings.Count > MostHeadings ? headings[..MostHeadings] : headings;
    }

    /// <summary>Writes the lists of contents anew when a heading has changed.</summary>
    private void UpdateContents(BlocksChangedEventArgs e)
    {
        if (!_hasContents || Session.Markdown.IsParsing) return;
        if (!_isParsed) _isParsed = true;
        else if (!e.Added.Concat(e.Removed).Any(static b => b.Kind == BlockKind.Heading)) return;
        foreach (var layout in _measured) layout.IsStale |= layout is DrawnLayout { Content: Preview { Leaf.Kind: BlockKind.Paragraph } };
    }

    private bool _isParsed;

    private InlineVisual? CreateObject(ProjectionRun run, RunProperties properties, double maxWidth) => CreateObject(run, properties, maxWidth, null);

    private InlineVisual? CreateObject(ProjectionRun run, RunProperties properties, double maxWidth, TopBlock? block)
    {
        if (run.Object == InlineObject.Image && ImageAttributes.Read(run.Node) is { } image)
        {
            var entry = Services.Images.Get(ImageStore.Resolve(image.Source, BaseFolder));
            return new ImageVisual(Palette, entry, maxWidth, image.Width, image.Height, image.Alt, Services.Text("revive.loadImage"), MaxObjectHeight);
        }
        if (run.Object is InlineObject.Math or InlineObject.DisplayMath)
            return new FormulaVisual(Palette, run.Node!.Literal!, run.Object == InlineObject.DisplayMath, properties.FontRenderingEmSize, properties.ForegroundBrush, maxWidth, Services.Text("Invalid Mathematical Formula"),
                run.Object == InlineObject.DisplayMath ? NumberOf(run.Node.Literal!, block) : null, LabelsFor(run.Node.Literal!));
        return null;
    }

    private bool ClickOverlay(Point point) => UnitUnder(point) is { } placed && ClickPreview(placed, point);
}

/// <summary>What a picture says about itself, in Markdown or as an HTML tag.</summary>
internal sealed record ImageAttributes(string Source, string Alt, double? Width, double? Height)
{
    public static ImageAttributes? Read(InlineNode? node)
    {
        if (node is null) return null;
        if (node.Kind != InlineKind.Html) return new ImageAttributes(node.Url ?? string.Empty, node.Children.Length == 0 ? string.Empty : string.Concat(node.Children.Select(static c => c.Literal)), null, null);
        if (HtmlTag.Parse(node.Literal) is not { } tag || tag["src"] is not { } source) return null;
        return new ImageAttributes(source, tag["alt"] ?? string.Empty, Pixels(tag["width"]), Pixels(tag["height"]));
    }

    private static double? Pixels(string? value)
    {
        if (value is null) return null;
        string number = value.Trim();
        if (number.EndsWith("px", StringComparison.OrdinalIgnoreCase)) number = number[..^2];
        return double.TryParse(number, CultureInfo.InvariantCulture, out double pixels) && pixels is > 0 and < 20000 ? pixels : null;
    }

    public static string ToTag(string source, HtmlNode node)
    {
        var tag = new System.Text.StringBuilder("<img");
        Add("src", source);
        Add("alt", node["alt"]);
        Add("width", node["width"] ?? node.Style("width"));
        Add("height", node["height"] ?? node.Style("height"));
        return tag.Append('>').ToString();

        void Add(string name, string? value)
        {
            if (value is not null) tag.Append(' ').Append(name).Append("=\"").Append(HtmlRenderer.Escape(value)).Append('"');
        }
    }
}
