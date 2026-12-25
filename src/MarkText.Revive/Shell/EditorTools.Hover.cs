using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using System.Windows.Threading;
using MarkText.Revive.Core.Diagrams;
using MarkText.Revive.Editor;

namespace MarkText.Revive.Shell;

/// <summary>What appears under the mouse: the handle of a block, and the buttons of links, footnotes, code and previews.</summary>
internal sealed partial class EditorTools
{
    private double _hoverOffset, _hoverExtent;
    private Border? _linkBar, _previewBar;
    private Button? _handle, _anchorLink;
    private DispatcherTimer? _linkTimer;
    private (int Start, int End) _linkRange;
    private int _previewStart = -1, _handleOffset = -1;
    private Rectangle? _dropLine;
    private Point? _dragStart;
    private bool _isMenuOpen;

    private void HideHovered()
    {
        if (_isMenuOpen || _dropLine is not null) return;
        _linkTimer?.Stop();
        _previewBar = Remove(_previewBar);
        _previewStart = -1;
        _handle = Remove(_handle);
        _anchorLink = Remove(_anchorLink);
        _handleOffset = -1;
        if (_linkBar?.IsMouseOver != true) _linkBar = Remove(_linkBar);
    }

    private void OnMouseMove(MouseEventArgs e)
    {
        if (_isMenuOpen || _dragStart is not null || IsOverTool(e.OriginalSource)) return;
        if (e.LeftButton == MouseButtonState.Pressed || _session.SourceMode)
        {
            HideHovered();
            return;
        }
        var point = e.GetPosition(_view);
        UpdateHandle(point);
        UpdatePreviewBar(point);
        UpdateLinkBar(point);
    }

    // ---- Links and footnotes -----------------------------------------------------------------------------------

    private void UpdateLinkBar(Point point)
    {
        var target = _view.TargetAt(point);
        var node = target?.Run.Node;
        bool isFootnote = node?.Kind == InlineKind.FootnoteReference, isLink = node?.Url is { Length: > 0 } && !_view.IsContents(point) && target!.Run.Style.HasFlag(InlineStyle.Link) && target.Run.Object == InlineObject.None;
        if (!isFootnote && (!isLink || _services.Preferences.Is("hideLinkPopup")))
        {
            _linkTimer?.Stop();
            // A little way lies between the link and its bar.
            if (_linkBar is not null && !new Rect(Canvas.GetLeft(_linkBar) - 12, Canvas.GetTop(_linkBar) - 30, _linkBar.ActualWidth + 24, _linkBar.ActualHeight + 60).Contains(point)) _linkBar = Remove(_linkBar);
            return;
        }
        if (_linkBar is not null && _linkRange == (target!.Start, target.End)) return;
        _linkTimer?.Stop();
        _linkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _linkTimer.Tick += (_, _) =>
        {
            _linkTimer.Stop();
            Remove(_linkBar);
            _linkRange = (target!.Start, target.End);
            _linkBar = isFootnote ? CreateFootnoteCard(node!) : CreateLinkBar(node!.Url!, target);
            if (_linkBar is not null) Place(_linkBar, new Point(target.Bounds.Left - 4, target.Bounds.Bottom + 2), true, target.Bounds.Top - 2);
        };
        _linkTimer.Start();
    }

    private Border CreateLinkBar(string url, EditorTarget target)
    {
        var address = Ui.Text(url, 12, "floatFontColor");
        address.MaxWidth = 360;
        address.Margin = new Thickness(8, 0, 8, 0);
        // The run may be one of several inside of the link, so the source is looked up from its place.
        bool canRemove = CanEdit && target.Start < target.End && _session.TokenAt(target.Start, InlineFormat.Link) is not null;
        return Bar(address, Tool("external", "revive.openLink", () => Hide(() => _window.OpenLink(url))), Tool("copy", "readingMode.copyLink", () => Hide(() => ClipboardTools.SetText(url))),
            canRemove ? Tool("unlink", "revive.removeLink", () => Hide(() =>
            {
                if (_session.TokenAt(target.Start, InlineFormat.Link) is { } link) _view.Execute(s => s.RemoveLink(link.Node, link.Start, link.End));
            })) : null);

        void Hide(Action then)
        {
            _linkBar = Remove(_linkBar);
            then();
        }
    }

    private Border? CreateFootnoteCard(InlineNode node)
    {
        if (_session.FindFootnote(node.Literal ?? "") is not { } found)
        {
            if (!CanEdit) return null;
            var create = Ui.Button(_services["revive.createFootnote"], () =>
            {
                _linkBar = Remove(_linkBar);
                _view.Execute(s => s.CreateFootnote(node.Literal!));
            });
            create.Focusable = false;
            var missing = Ui.Text(_services["revive.missingFootnote"].Replace("{label}", node.Literal, StringComparison.Ordinal), 13, "floatFontColor");
            missing.Margin = new Thickness(0, 0, 10, 0);
            return Ui.Card(new StackPanel { Orientation = Orientation.Horizontal }.Add(missing, create), 8, new Thickness(10, 6, 6, 6));
        }
        string text = _session.Text.ToString(found.Start, Math.Min(found.End - found.Start, 600)).Trim();
        var body = Ui.Text(text.Length == 0 ? _services["revive.emptyFootnote"] : text, 13, "floatFontColor", wraps: true);
        body.MaxWidth = 360;
        body.MaxHeight = 160;
        return Ui.Card(new StackPanel { Orientation = Orientation.Horizontal }.Add(body, Tool("arrow-down", "revive.goToFootnote", () =>
        {
            _linkBar = Remove(_linkBar);
            _view.Jump(found.Start);
        })), 8, new Thickness(12, 6, 6, 6));
    }

    // ---- Code and previews -------------------------------------------------------------------------------------

    private void UpdatePreviewBar(Point point)
    {
        if (_view.LeafAt(point) is not { } leaf || leaf.Unit.Kind is not (UnitKind.Preview or UnitKind.Code or UnitKind.Fence) || !new Rect(leaf.Bounds.X, leaf.Bounds.Y - 6, leaf.Bounds.Width, leaf.Bounds.Height + 12).Contains(point))
        {
            _previewBar = Remove(_previewBar);
            _previewStart = -1;
            return;
        }
        if (_previewStart == leaf.Start && _previewBar is not null) return;
        Remove(_previewBar);
        _previewStart = leaf.Start;
        var block = leaf.Unit.Leaf;
        string source = new UnitText(_session.Text, leaf.Origin, block.Lines).Text, language = UnitBuilder.LanguageOf(block, _session.Text, leaf.Origin);
        bool isDiagram = block.Kind == BlockKind.CodeBlock && UnitBuilder.IsDiagram(language), isPreview = leaf.Unit.Kind == UnitKind.Preview;
        Button? copy = null;
        copy = Tool("copy", "Copy content", () =>
        {
            if (!ClipboardTools.SetText(source)) return;
            copy!.Content = new Icon("check", 16);
            copy.ToolTip = _services["Copied"];
        });
        _previewBar = Bar(isDiagram ? Tool("zoom-in", "View diagram", () => ViewDiagram(language, source)) : null,
            isPreview && CanEdit ? Tool("edit", "Edit block", () => _view.EditLeaf(leaf)) : null, copy, isPreview && CanEdit ? Tool("trash", "Delete block", () => _view.Execute(s =>
            {
                s.MoveTo(leaf.Start);
                s.DeleteBlock();
            })) : null);
        _previewBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // The bar stays reachable while the top of a long block is out of view.
        double top = Math.Clamp(leaf.Bounds.Top + 2, 0, Math.Max(0, leaf.Bounds.Bottom - _previewBar.DesiredSize.Height));
        Place(_previewBar, new Point(leaf.Bounds.Right - _previewBar.DesiredSize.Width, top));
    }

    private void ViewDiagram(string language, string source)
    {
        var entry = _services.Editor.Diagrams.Get(language, source, _view.DiagramColors);
        if (entry.State == DiagramState.Ready) MediaViewer.Show(_window, entry);
    }

    // ---- The handle of a block ---------------------------------------------------------------------------------

    private void UpdateHandle(Point point)
    {
        if (_view.OutermostAt(point) is not { } block)
        {
            _handle = Remove(_handle);
            _anchorLink = Remove(_anchorLink);
            _handleOffset = -1;
            return;
        }
        if (_handleOffset == block.Offset) return;
        _handle = Remove(_handle);
        _anchorLink = Remove(_anchorLink);
        _handleOffset = block.Offset;
        int offset = block.Offset;
        bool isHeading = _session.Locate(offset).Unit is { Leaf.Kind: BlockKind.Heading, Containers.Length: 0 };
        if (isHeading)
        {
            _anchorLink = Tool("link", "Copy anchor link to this heading", () =>
            {
                if (_session.Markdown.Outline().Find(h => h.Offset == offset) is not { } heading || !ClipboardTools.SetText("#" + heading.Slug)) return;
                _anchorLink!.Content = new Icon("check", 16);
                _anchorLink.ToolTip = _services["Copied"];
            });
            Place(_anchorLink, new Point(_view.ColumnLeft + _view.ColumnWidth - 28, block.Top + (block.LineHeight - 28) / 2));
        }
        // The mark for folding stands right in front of a heading.
        double left = _view.ColumnLeft - (isHeading ? 46 : 30);
        if (left < 2) return;
        string kind = IconOf(_session.Locate(offset));
        _handle = Tool(kind, "revive.blockMenu", () => { });
        _handle.Width = 22;
        _handle.Height = 26;
        _handle.IsHitTestVisible = CanEdit;
        ToolTipService.SetPlacement(_handle, PlacementMode.Top);
        // The icon tells what the block is, and turns into a grip under the pointer.
        _handle.MouseEnter += (_, _) => ((Icon)_handle!.Content).Name_ = "drag";
        _handle.MouseLeave += (sender, _) => ((Icon)((Button)sender).Content).Name_ = kind;
        _handle.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _dragStart = e.GetPosition(_view);
            _handle!.CaptureMouse();
        };
        _handle.PreviewMouseMove += (_, e) =>
        {
            if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var at = e.GetPosition(_view);
            if (_dropLine is null && Math.Abs(at.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance + 2) return;
            ShowDropLine(at.Y);
        };
        _handle.PreviewMouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            var at = e.GetPosition(_view);
            bool dragged = _dropLine is not null;
            _dragStart = null;
            _dropLine = Remove(_dropLine);
            _handle!.ReleaseMouseCapture();
            if (!dragged) ShowBlockMenu(offset);
            else if (_view.GapAt(at.Y) is { } gap) _view.Execute(s => s.MoveBlock(offset, gap.Offset));
        };
        _handle.LostMouseCapture += (_, _) =>
        {
            _dragStart = null;
            _dropLine = Remove(_dropLine);
        };
        Place(_handle, new Point(left, block.Top + (block.LineHeight - 26) / 2));
    }

    private string IconOf(UnitRef reference)
    {
        var unit = reference.Unit;
        var block = unit.Containers.Length > 0 ? unit.Containers[0] : unit.Leaf;
        return block.Kind switch
        {
            BlockKind.Heading => "h" + block.Level,
            BlockKind.BlockQuote => "quote",
            BlockKind.List => block.Children.Exists(static i => i.Task != TaskState.None) ? "task-list" : block.Ordered ? "order-list" : "bullet-list",
            BlockKind.CodeBlock => UnitBuilder.IsDiagram(UnitBuilder.LanguageOf(block, _session.Text, reference.Origin)) ? "diagram" : "code",
            BlockKind.FrontMatter => "front-matter",
            BlockKind.MathBlock => "math",
            BlockKind.HtmlBlock => "html",
            BlockKind.Table => "table",
            BlockKind.ThematicBreak => "rule",
            BlockKind.FootnoteDefinition => "superscript",
            _ => "paragraph",
        };
    }

    private void ShowDropLine(double y)
    {
        if (y < 24) _view.ScrollBy(-14);
        else if (y > _view.ActualHeight - 24) _view.ScrollBy(14);
        _view.EnsureValid();
        if (_view.GapAt(y) is not { } gap) return;
        if (_dropLine is null)
        {
            _dropLine = new Rectangle { Height = 2, RadiusX = 1, RadiusY = 1, IsHitTestVisible = false };
            _dropLine.SetResourceReference(Shape.FillProperty, "themeColor");
            _pane.Overlay.Children.Add(_dropLine);
        }
        _dropLine.Width = _view.ColumnWidth;
        Canvas.SetLeft(_dropLine, _view.ColumnLeft);
        Canvas.SetTop(_dropLine, gap.Y);
    }

    private void ShowBlockMenu(int offset)
    {
        _isMenuOpen = true;
        _session.MoveTo(offset);
        var menu = new ContextMenu { PlacementTarget = _handle, Placement = PlacementMode.Bottom };
        var turnInto = Ui.MenuItem(_services["revive.turnInto"], null, "paragraph");
        foreach (var item in _window.MenuItems(["paragraph.paragraph", "paragraph.heading-1", "paragraph.heading-2", "paragraph.heading-3", "paragraph.heading-4", "paragraph.heading-5", "paragraph.heading-6", "-", "paragraph.bullet-list", "paragraph.order-list", "paragraph.task-list", "-", "paragraph.quote-block", "paragraph.code-fence", "paragraph.math-formula"])) turnInto.Items.Add(item);
        menu.Items.Add(turnInto);
        menu.Items.Add(Ui.MenuItem(_services["Duplicate"], () => _view.Execute(static s => s.DuplicateBlock()), "duplicate"));
        menu.Items.Add(Ui.MenuItem(_services["contextMenu.insertParagraphBefore"], () => _view.Execute(static s => s.NewParagraph(before: true)), "arrow-up"));
        menu.Items.Add(Ui.MenuItem(_services["contextMenu.insertParagraphAfter"], () => _view.Execute(static s => s.NewParagraph()), "arrow-down"));
        menu.Items.Add(_window.MenuItems(["-"]).First());
        var (start, end) = _session.OutermostBlock(offset);
        string markdown = _session.Text.ToString(start, end - start);
        menu.Items.Add(Ui.MenuItem(_services["revive.copyMarkdown"], () => ClipboardTools.SetText(markdown), "copy"));
        menu.Items.Add(Ui.MenuItem(_services["revive.copyHtml"], () => ClipboardTools.SetText(ClipboardTools.ToHtml(_session, markdown)), "html"));
        menu.Items.Add(Ui.MenuItem(_services["revive.copyRich"], () => ClipboardTools.CopyRich(_session, markdown), "copy"));
        menu.Items.Add(_window.MenuItems(["-"]).First());
        menu.Items.Add(Ui.MenuItem(_services["Delete"], () => _view.Execute(static s => s.DeleteBlock()), "trash"));
        menu.Closed += (_, _) =>
        {
            _isMenuOpen = false;
            HideHovered();
            _window.FocusEditor();
        };
        menu.IsOpen = true;
    }
}
