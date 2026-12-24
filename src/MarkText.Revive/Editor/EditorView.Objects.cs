using System.Globalization;

namespace MarkText.Revive.Editor;

/// <summary>Services that all editors of the application share.</summary>
internal sealed class EditorServices
{
    public ImageStore Images { get; } = new();
    public Func<string, string> Text { get; set; } = static key => key;
}

internal sealed partial class EditorView
{
    public required EditorServices Services
    {
        get;
        init
        {
            field = value;
            WeakEventManager.Subscribe(value.Images, this);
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

    private static class WeakEventManager
    {
        /// <summary>The store outlives its editors, so it must not keep them alive.</summary>
        public static void Subscribe(ImageStore images, EditorView view)
        {
            var reference = new WeakReference<EditorView>(view);
            images.Loaded += Handler;

            void Handler(ImageEntry entry)
            {
                if (reference.TryGetTarget(out var target)) target.OnImageLoaded(entry);
                else images.Loaded -= Handler;
            }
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
        if (run.Node?.Url is not { } url) return false;
        string address = ImageStore.Resolve(url, BaseFolder);
        if (Services.Images.Get(address).State != ImageState.Blocked) return false;
        Services.Images.Allow(address);
        foreach (var layout in _measured) foreach (var (flow, _) in layout.Flows)
            if (flow.Objects?.Exists(o => o.Visualization is ImageVisual image && image.Entry.Address == address) == true) layout.IsStale = true;
        Invalidate();
        return true;
    }

    private InlineVisual? CreateObject(ProjectionRun run, RunProperties properties, double maxWidth)
    {
        if (run.Object == InlineObject.Image && run.Node is { } node)
        {
            var entry = Services.Images.Get(ImageStore.Resolve(node.Url ?? string.Empty, BaseFolder));
            var (width, height) = ImageAttributes.SizeOf(node);
            return new ImageVisual(Palette, entry, maxWidth, width, height, ImageAttributes.AltOf(node), Services.Text("revive.loadImage"));
        }
        return null;
    }

    // ---- Previews ----------------------------------------------------------------------------------------------

    private bool IsPreviewCurrent(DrawnLayout layout, LeafState state, Block leaf, int origin) => true;

    private UnitLayout CreatePreview(LeafState state, EditorUnit unit, int origin, double width, TextRole role)
    {
        string source = Session.Markdown.TextOf(origin, unit.Leaf.Lines);
        var label = new FormattedText(source, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Palette.Style(new TextRole(TextRoleKind.Code)).Typeface, Palette.CodeSize, Palette.Brush("editorColor"), null, Palette.Formatting, Palette.PixelsPerDip);
        return new DrawnLayout(label.Height + 20, unit.Start, dc => dc.DrawText(label, new Point(10, 10))) { Version = _version, Width = width, BuiltStart = unit.Start, Role = role };
    }

    // ---- Buttons over the text ---------------------------------------------------------------------------------

    private bool ClickOverlay(Point point) => false;
    private void UpdateOverlay(Point point) { }
    private Cursor? OverlayCursor(Point point) => null;
}

internal static class ImageAttributes
{
    public static (double? Width, double? Height) SizeOf(InlineNode node) => (null, null);
    public static string AltOf(InlineNode node) => string.Empty;
}
