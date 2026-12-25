using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using MarkText.Revive.Core.Export;
using MarkText.Revive.Shell;

namespace MarkText.Revive.UiTests;

/// <summary>Works with the application through keys and mouse only.</summary>
internal static class InputTests
{
    private static string TextOf(Desk desk) => desk.Window.ActiveTab!.Session!.Text.ToString();

    private static Point At(Desk desk, string marker, double dx = 3)
    {
        int offset = TextOf(desk).IndexOf(marker, StringComparison.Ordinal);
        Check.That(offset >= 0, marker + " is not in the text");
        var bounds = desk.Window.View!.CaretBounds(offset) ?? throw new CheckFailedException(marker + " is not on the screen");
        return new Point(bounds.X + dx, bounds.Y + bounds.Height / 2);
    }

    private static void Focus(Desk desk)
    {
        desk.Window.Activate();
        desk.Window.FocusEditor();
        Desk.Wait(() => desk.Window.View?.IsKeyboardFocusWithin == true, "the focus");
    }

    [UiTest]
    private static void TypingAndShortcutsGoThroughTheKeyboard()
    {
        using var desk = new Desk();
        desk.Window.Activate();
        Input.Press(Key.T, Key.LeftCtrl);
        Desk.Wait(() => desk.Window.ActiveTab is not null, "a new tab");
        Focus(desk);
        Input.Type("# Title\nSome words here\n- item\nsecond\n");
        Input.Press(Key.Enter);
        Input.Type("end");
        Check.Equal("# Title\n\nSome words here\n\n- item\n\n- second\n\nend", TextOf(desk).TrimEnd('\n'), "typed text");
        Input.Press(Key.Left, Key.LeftCtrl, Key.LeftShift);
        Input.Press(Key.B, Key.LeftCtrl);
        Check.Equal("**end**", TextOf(desk).TrimEnd('\n').Split('\n')[^1], "bold text");
        Input.Press(Key.Z, Key.LeftCtrl);
        Check.Equal("end", TextOf(desk).TrimEnd('\n').Split('\n')[^1], "text after undo");
        Input.Press(Key.E, Key.LeftCtrl);
        Desk.Shot("input-typing");
    }

    [UiTest]
    private static void TheFormatBarAppearsAtASelection()
    {
        using var desk = new Desk();
        var tab = desk.Open("a.md", "Some words in a paragraph.\n\nMore text.\n");
        Focus(desk);
        Input.Click(tab.View!, At(desk, "words", 12), times: 2);
        Desk.Pause(300);
        Desk.Shot("input-format-bar");
        Check.Equal("words", tab.Session!.SelectedText, "selection after a double click");
        var bar = Desk.Find<Button>(tab.Pane!.Overlay).Where(static b => b.IsVisible).ToList();
        Check.That(bar.Count > 5, "no format bar");
        Input.Click(bar.First(static b => System.Windows.Automation.AutomationProperties.GetName(b).StartsWith("Emphasize", StringComparison.Ordinal)));
        Check.Equal("Some **words** in a paragraph.", TextOf(desk).Split('\n')[0], "text after clicking the first button");
    }

    [UiTest]
    private static void TheInsertMenuListsBlocks()
    {
        using var desk = new Desk();
        desk.Run("file.new-tab");
        Focus(desk);
        Input.Type("/");
        Desk.Pause(200);
        Desk.Shot("input-insert");
        Input.Type("tab");
        Desk.Pause(200);
        Desk.Shot("input-insert-filter");
        Input.Press(Key.Escape);
        Input.Press(Key.Back);
        Input.Press(Key.Back);
        Input.Press(Key.Back);
        Input.Type("cod");
        Desk.Pause(200);
        Input.Press(Key.Enter);
        Input.Type("js\n");
        Input.Type("let a");
        Desk.Shot("input-code");
        Check.Equal("```js\nlet a\n```", TextOf(desk).Trim('\n'), "code block");
    }

    [UiTest]
    private static void TablesAreEditedWithKeysAndTheirBar()
    {
        using var desk = new Desk();
        var tab = desk.Open("a.md", "| a | b |\n|---|---|\n| 1 | 2 |\n\nafter\n");
        Focus(desk);
        Input.Click(tab.View!, At(desk, "1", 2));
        Desk.Pause(200);
        Desk.Shot("input-table");
        Input.Press(Key.Tab);
        Input.Type("x");
        Input.Press(Key.Enter, Key.LeftCtrl);
        Input.Type("new");
        Check.That(TextOf(desk).Contains("| new"), TextOf(desk));
        Input.Press(Key.Down);
        Input.Press(Key.Down);
        Input.Type("Z");
        Check.That(TextOf(desk).Contains("Z", StringComparison.Ordinal) && !TextOf(desk).Split("after")[0].Contains('Z'), "the caret did not leave the table: " + TextOf(desk));
    }

    [UiTest]
    private static void LinksAndBlocksShowTheirToolsUnderTheMouse()
    {
        using var desk = new Desk();
        var tab = desk.Open("a.md", "First paragraph.\n\nA [link](https://example.com) here[^1].\n\nThird paragraph.\n\n[^1]: The note.\n");
        Focus(desk);
        Input.Move(tab.View!, At(desk, "link]"));
        Desk.Pause(500);
        Desk.Shot("input-link");
        Input.Move(tab.View!, At(desk, "Third"));
        Desk.Pause(300);
        Desk.Shot("input-handle");
        Input.Click(tab.View!, At(desk, "Third"), isRight: true);
        Desk.Pause(300);
        Desk.Shot("input-context");
        Check.That(Desk.OpenMenus().Count > 0, "no context menu");
        Input.Press(Key.Escape);
    }

    [UiTest]
    private static void ThePaletteRunsCommands()
    {
        using var desk = new Desk();
        desk.Open("a.md", "text\n");
        Focus(desk);
        Input.Press(Key.P, Key.LeftCtrl, Key.LeftShift);
        Desk.Pause(300);
        Input.Type("source");
        Desk.Pause(300);
        Desk.Shot("input-palette");
        Input.Press(Key.Enter);
        Desk.Pause(200);
        Check.That(desk.Window.ActiveTab!.Session!.SourceMode, "source mode is off");
    }

    [UiTest]
    private static void ImagesCanBeSelectedAndChanged()
    {
        using var desk = new Desk();
        string picture = Path.Combine(desk.Folder, "picture.png");
        var bitmap = new System.Windows.Media.Imaging.WriteableBitmap(320, 160, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null);
        bitmap.WritePixels(new Int32Rect(0, 0, 320, 160), Enumerable.Range(0, 320 * 160).Select(static i => i % 320 * 0x010000 / 2 + i / 320 * 0x0101).ToArray(), 1280, 0);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using (var stream = File.Create(picture)) encoder.Save(stream);
        var tab = desk.Open("a.md", "before\n\n![alt text](picture.png)\n\nafter\n");
        Focus(desk);
        Desk.Pause(500);
        Input.Click(tab.View!, At(desk, "after") - new Vector(-60, 90));
        Desk.Pause(300);
        Desk.Shot("input-image");
        Check.That(Desk.Find<ButtonBase>(tab.Pane!.Overlay).Any(static b => b.IsVisible), "no image bar");
    }

    [UiTest]
    private static void SectionsFoldBelowTheirHeadings()
    {
        using var desk = new Desk();
        var tab = desk.Open("a.md", "intro\n\n## First\n\nhidden one\n\n### Deeper\n\nhidden two\n\n## Second\n\nshown\n");
        Focus(desk);
        double before = tab.View!.CaretBounds(TextOf(desk).IndexOf("Second", StringComparison.Ordinal))!.Value.Y;
        var heading = At(desk, "First");
        var mark = new Point(tab.View.ColumnLeft - 11, heading.Y);
        Input.Move(tab.View, heading);
        Desk.Pause(200);
        Desk.Shot("input-heading");
        Input.Click(tab.View, mark);
        Desk.Pause(200);
        Desk.Shot("input-folded");
        Check.That(tab.View.CaretBounds(TextOf(desk).IndexOf("hidden one", StringComparison.Ordinal)) is null, "the text below the heading still shows");
        double after = tab.View.CaretBounds(TextOf(desk).IndexOf("Second", StringComparison.Ordinal))!.Value.Y;
        Check.That(after < before - 100, $"the next heading stayed at {after}, was at {before}");
        Input.Click(tab.View, mark);
        Desk.Pause(100);
        Check.Near(before, tab.View.CaretBounds(TextOf(desk).IndexOf("Second", StringComparison.Ordinal))!.Value.Y, 1, "place of the next heading after unfolding");
        Input.Click(tab.View, heading);
        Input.Press(Key.OemOpenBrackets, Key.LeftCtrl, Key.LeftShift);
        Desk.Pause(100);
        Check.That(tab.View.CaretBounds(TextOf(desk).IndexOf("hidden two", StringComparison.Ordinal)) is null, "the shortcut did not fold");
        Check.Equal("## First", TextOf(desk).Split('\n')[2], "text of the heading");
    }

    [UiTest]
    private static void OptionalSyntaxShowsWhenItIsTurnedOn()
    {
        using var desk = new Desk(static services =>
        {
            services.Preferences.Set("fancyLists", true);
            services.Preferences.Set("multilineBlockquote", true);
            services.Preferences.Set("mermaidLightTheme", "forest");
        });
        var tab = desk.Open("a.md", "I.  Introduction\n    A.  Background\n        1. Early work\n           a. Teaching\n    B.  Question\nII. Method\n\n(a) one\n(b) two\n\n>>>\nA quote\n\n- with a list\n>>>\n\n```mermaid\nflowchart LR\n  A[Start] --> B{Choice} -->|yes| C[End]\n```\n");
        Focus(desk);
        Desk.Pause(1500);
        Desk.Shot("input-optional-syntax");
        Check.That(tab.Session!.Markdown.Blocks.Any(static b => b.Kind == MarkText.Revive.Core.Markdown.BlockKind.BlockQuote), "no quote");
    }

    [UiTest]
    private static void ScrollingWithTheWheelIsSmoothAndExact()
    {
        using var desk = new Desk();
        var tab = desk.Open("a.md", string.Concat(Enumerable.Range(1, 400).Select(static i => $"Paragraph {i}\n\n")));
        Focus(desk);
        double before = tab.View!.VerticalOffset;
        Input.Wheel(tab.View, new Point(300, 300), -3);
        Desk.Pause(600);
        Check.That(tab.View.VerticalOffset > before + 100, $"scrolled from {before} to {tab.View.VerticalOffset}");
        double middle = tab.View.VerticalOffset;
        Input.Wheel(tab.View, new Point(300, 300), 3);
        Desk.Pause(600);
        Check.Near(before, tab.View.VerticalOffset, 1.5, "offset after scrolling back from " + middle);
    }

    [UiTest]
    private static void TheExportDialogShowsItsChoices()
    {
        using var desk = new Desk();
        desk.Open("a.md", "# Text\n");
        Desk.InDialog(() => ExportDialog.Show(desk.Window, desk.Window.ActiveTab!, ExportFormat.Pdf), static dialog =>
        {
            Desk.CheckTexts(dialog, "the export dialog");
            Desk.Shot("dialog-export");
        });
    }
}
