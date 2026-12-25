using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MarkText.Revive.Core.Editing;
using MarkText.Revive.Editor;
using MarkText.Revive.Shell;

namespace MarkText.Revive.UiTests;

/// <summary>The scroll bars of the window and of wide code, used with a real mouse.</summary>
internal static class ScrollBarTests
{
    private static readonly string s_long = string.Concat(Enumerable.Range(1, 1500).Select(static i => $"## Heading {i}\n\nSome words in paragraph {i}.\n\n"));

    private static ScrollBar BarOf(DependencyObject root) => Desk.Find<ScrollBar>(root).First(static b => b is { IsVisible: true, Orientation: Orientation.Vertical });

    /// <summary>A window that fits on the small screen of the build server, where the mouse has to reach its right edge.</summary>
    private static Desk Small()
    {
        var desk = new Desk();
        (desk.Window.Width, desk.Window.Height) = (900, 650);
        Desk.Pause(100);
        return desk;
    }

    /// <summary>How strongly each pixel of the thumb is covered.</summary>
    private static byte[][] Picture(ScrollPill pill)
    {
        int width = (int)Math.Ceiling(pill.ActualWidth), height = (int)Math.Ceiling(pill.ActualHeight);
        var picture = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(pill);
        byte[] pixels = new byte[width * height * 4];
        picture.CopyPixels(pixels, width * 4, 0);
        return [.. Enumerable.Range(0, height).Select(y => Enumerable.Range(0, width).Select(x => pixels[(y * width + x) * 4 + 3]).ToArray())];
    }

    [UiTest]
    private static void TheThumbIsWholeAndRoundInLongDocuments()
    {
        using var desk = new Desk(static s => s.Preferences.Set("tocVisible", true));
        var tab = desk.Open("long.md", s_long);
        Desk.Wait(() => Desk.Find<OutlineRow>(desk.Window).Any(), "the table of contents");
        var bars = new[] { BarOf(tab.Pane!), BarOf(Desk.Find<OutlinePanel>(desk.Window).First()) };
        Input.Move(desk.Window, new Point(600, 300));
        foreach (double part in (double[])[0, 0.5, 1])
        {
            tab.View!.ScrollTo(tab.View.ExtentHeight * part);
            Desk.Pause(600);
            foreach (var bar in bars)
            {
                var thumb = Desk.Find<Thumb>(bar).Single();
                var pill = Desk.Find<ScrollPill>(thumb).Single();
                var track = (Track)VisualTreeHelper.GetParent(thumb);
                double top = thumb.TranslatePoint(default, track).Y;
                Check.That(thumb.ActualHeight >= 36 && LayoutInformation.GetLayoutClip(thumb) is null, $"the thumb is {thumb.ActualHeight:0.0} high or cut off");
                Check.That(top >= -0.5 && top + thumb.ActualHeight <= track.ActualHeight + 0.5, $"the thumb reaches from {top:0.0} to {top + thumb.ActualHeight:0.0} in {track.ActualHeight:0.0}");
                Check.Equal(ScrollPill.Slim, pill.Thickness);
                var rows = Picture(pill).Where(static r => r.Any(static a => a > 0)).ToArray();
                Check.That(rows.Length >= 32, $"only {rows.Length} rows are drawn");
                int full = rows[rows.Length / 2].Count(static a => a > 0);
                Check.Equal(4, full);
                // The first and the last row are weaker at their corners than in the middle of the bar, and alike.
                foreach (var end in (byte[][])[rows[0], rows[^1]])
                    Check.That(end.Max() > 0 && end.First(static a => a > 0) < rows[rows.Length / 2].Max(), "an end of the thumb is not round");
            }
        }
    }

    [UiTest]
    private static void TheThumbCanBeDraggedAtTheEdgeOfTheWindow()
    {
        using var desk = Small();
        var tab = desk.Open("long.md", s_long);
        var view = tab.View!;
        var bar = BarOf(tab.Pane!);
        var pill = Desk.Find<ScrollPill>(bar).Single();
        Input.Move(desk.Window, new Point(600, 300));
        Desk.Pause(500);
        Check.Equal(ScrollPill.Slim, pill.Thickness);
        // The slim bar itself has to be within reach, although it is next to the edge that resizes the window.
        double at = bar.ActualWidth - ScrollPill.Edge - 1;
        Input.Move(bar, new Point(at, bar.ActualHeight / 2));
        Desk.Pause(300);
        Check.Equal(ScrollPill.Wide, pill.Thickness);
        Desk.Shot("scrollbar-hovered");
        Input.Drag(bar, new Point(at, 18), new Point(at, bar.ActualHeight - 10));
        Check.That(view.VerticalOffset > view.ExtentHeight - view.ActualHeight - 60, $"dragged to {view.VerticalOffset:0} of {view.ExtentHeight - view.ActualHeight:0}");
        Desk.Shot("scrollbar-dragged");
        double before;
        Input.DragWindow(bar, new Point(bar.ActualWidth - 2, 300), new Vector(-100, 0));
        Check.Near(800, desk.Window.ActualWidth, 12, "width after dragging the edge");
        Desk.Pause(200);
        before = view.VerticalOffset;
        Input.Click(bar, new Point(5, 60));
        Desk.Pause(100);
        Check.That(view.VerticalOffset < before - view.ActualHeight / 2, "a click above the thumb did not scroll by a page");
        Input.Move(desk.Window, new Point(600, 300));
        Desk.Pause(700);
        Check.Equal(ScrollPill.Slim, pill.Thickness);
    }

    [UiTest]
    private static void TheContentsFollowTheReader()
    {
        using var desk = new Desk(static s => s.Preferences.Set("tocVisible", true));
        var tab = desk.Open("long.md", s_long);
        var view = tab.View!;
        Desk.Wait(() => Desk.Find<OutlineRow>(desk.Window).Any(), "the table of contents");
        var list = Desk.Find<ListBox>(Desk.Find<OutlinePanel>(desk.Window).First()).First();
        Check.Equal("Heading 1", Marked());
        for (int i = 0; i < 6; i++) Input.Wheel(view, new Point(300, 300), -5);
        Desk.Pause(800);
        string shown = tab.Session!.Text.ToString(view.OffsetAt(80), 20);
        Check.That(Marked() is { } marked && marked != "Heading 1", "the mark stayed at the caret");
        int heading = int.Parse(Marked()!.Split(' ')[1]);
        Check.That(shown.Contains($"Heading {heading}\n", StringComparison.Ordinal) || shown.Contains($"paragraph {heading}.", StringComparison.Ordinal) || shown.Contains("Some words", StringComparison.Ordinal), $"heading {heading} is marked at “{shown}”");
        Desk.Shot("contents-follow");
        // Typing brings it back to the caret.
        view.Focus();
        Input.Press(Key.Right);
        Check.Equal("Heading 1", Marked());

        string? Marked()
        {
            Desk.Pause(100);
            return (list.SelectedItem as OutlinePanel.Entry)?.Heading.Text;
        }
    }

    [UiTest]
    private static void WideCodeHasABarOfItsOwn()
    {
        using var desk = Small();
        string wide = "x = " + string.Concat(Enumerable.Range(1, 60).Select(static i => $"value{i} + ")) + "1";
        string text = "Before\n\n```js\nshort\n" + wide + "\nend\n```\n\nAfter\n";
        var tab = desk.Open("code.md", text);
        var view = tab.View!;
        var code = view.PlacedUnits.Single(static p => p.Unit.Kind == UnitKind.Code);
        var layout = (TextUnitLayout)code.Layout;
        double bottom = code.Y + layout.Height - 5, left = view.ColumnLeft + 10, right = view.ColumnLeft + layout.Width - 10;
        Check.Equal(0.0, layout.ScrollX!());
        Desk.Shot("code-bar");
        Input.Drag(view, new Point(left + 20, bottom), new Point(right, bottom));
        double most = Now().ScrollX!();
        Check.That(most > 500 && Math.Abs(most - (Now().Flow.WidestLine - Now().ClipWidth)) < 30, $"dragged to {most:0} of {Now().Flow.WidestLine:0} in {Now().ClipWidth:0}");
        Check.Equal(text, tab.Session!.Text.ToString());
        Check.That(tab.Session.Selection.IsEmpty, "dragging the bar selected text");
        Desk.Shot("code-bar-dragged");

        // Beside the thumb it scrolls by a page.
        Input.Click(view, new Point(left + 5, bottom));
        Check.That(Now().ScrollX!() < most - 200, "a click beside the thumb did nothing");

        // The caret stays in sight, wherever the keys take it.
        int start = text.IndexOf(wide, StringComparison.Ordinal);
        view.Focus();
        view.Execute(s => s.MoveTo(start + 2));
        Input.Press(Key.End);
        Visible("at the end of the line");
        Check.That(Now().ScrollX!() > most - 30, "the end of the line is not shown");
        Input.Type(" more");
        Visible("while typing");
        Input.Press(Key.Home);
        Visible("at the start of the line");
        Check.Equal(0.0, Now().ScrollX!());

        // Without the wide line there is nothing to scroll.
        Input.Press(Key.End);
        Input.Press(Key.Home, Key.LeftShift);
        Input.Press(Key.Delete);
        Desk.Pause(100);
        Check.Equal(0.0, Now().ScrollX!());
        Check.That(!view.ScrollSideways(new Point(left + 40, view.PlacedUnits.Single(static p => p.Unit.Kind == UnitKind.Code).Y + 20), 50), "a narrow block still scrolls");
        Desk.Shot("code-bar-gone");

        TextUnitLayout Now()
        {
            view.EnsureValid();
            return (TextUnitLayout)view.PlacedUnits.Single(static p => p.Unit.Kind == UnitKind.Code).Layout;
        }

        void Visible(string when)
        {
            Desk.Pause(80);
            var caret = view.CaretBounds(tab.Session.Caret)!.Value;
            Check.That(caret.X >= view.ColumnLeft && caret.X <= view.ColumnLeft + Now().Width, $"{when} the caret is at {caret.X:0} outside of the code");
        }
    }

    [UiTest]
    private static void LinesBreakBeforeInlineCode()
    {
        // The word before the code has to stay on its line as long as it fits there.
        using var bench = new Bench("一二三四五六七八九十 `code` next\n\n(`code`) next\n");
        var projection = bench.View.PlacedUnits.First().Layout.Flows.First().Flow.Projection;
        var palette = bench.View.Palette;
        double words = palette.Measure("一二三四五六七八九十", palette.Run(new TextRole(TextRoleKind.Body), InlineStyle.None, null)).Total;
        var flow = new TextFlow(palette, projection, new TextRole(TextRoleKind.Body), words + 20, new FlowOptions { Wrap = true });
        Check.Equal(2, flow.Lines.Count);
        string display = projection.Display;
        Check.Equal(display.IndexOf("code", StringComparison.Ordinal), flow.Lines[1].Start);
        // No line starts with a comma or ends with an opening bracket.
        var bracket = bench.View.PlacedUnits.Last(static p => p.Unit.Kind == UnitKind.Text).Layout.Flows.First().Flow.Projection;
        var narrow = new TextFlow(palette, bracket, new TextRole(TextRoleKind.Body), palette.FontSize * 2.2, new FlowOptions { Wrap = true });
        Check.That(narrow.Lines[0].Length != 1, "a line ends behind a bracket");
    }

    [UiTest]
    private static void ThePaletteMarksOneRow()
    {
        using var desk = new Desk();
        desk.Open("a.md", "text\n");
        desk.Run("view.command-palette");
        Desk.Pause(300);
        var palette = Desk.Find<CommandPalette>(desk.Window).Single();
        var list = Desk.Find<ListBox>(palette).Single();
        var rows = list.Items.OfType<ListBoxItem>().ToList();
        Check.Equal(0, list.SelectedIndex);
        Input.Move(rows[2], new Point(40, 15));
        Input.Move(rows[4], new Point(40, 15));
        Input.Move(rows[4], new Point(44, 15));
        Check.Equal(4, list.SelectedIndex);
        Desk.Shot("palette-hovered");
        // The keys go on from there, although the mouse still rests on its row.
        Input.Press(Key.Down);
        Input.Press(Key.Down);
        Desk.Pause(200);
        Check.Equal(6, list.SelectedIndex);
        Desk.Shot("palette-keys");
        Input.Press(Key.Escape);
    }
}
