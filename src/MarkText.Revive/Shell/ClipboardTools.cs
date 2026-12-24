using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using MarkText.Revive.Core.Html;
using MarkText.Revive.Editor;

namespace MarkText.Revive.Shell;

/// <summary>Copying as Markdown, HTML and rich text, and pasting what other programs offer.</summary>
internal static class ClipboardTools
{
    /// <summary>HTML of a larger selection would take longer to build than anybody wants to wait for a copy.</summary>
    private const int MostHtml = 1_000_000;
    private const int LargeHtml = 200_000;

    public static bool SetText(string text)
    {
        var data = new DataObject();
        data.SetText(text);
        return Set(data);
    }

    private static bool Set(DataObject data)
    {
        // Another program can hold the clipboard for a moment.
        try { Clipboard.SetDataObject(data, copy: true); }
        catch (ExternalException) { return false; }
        return true;
    }

    /// <summary>HTML of a piece of Markdown that keeps the link definitions and settings of its document.</summary>
    public static string ToHtml(EditorSession session, string markdown)
    {
        var options = session.Markdown.Options with { FrontMatter = false };
        return HtmlRenderer.Render(markdown, options, new HtmlRenderOptions { Sanitize = true, SoftBreakAsSpace = session.Settings.SoftBreakAsSpace }).Trim();
    }

    private static bool IsLiteral(EditorSession session)
    {
        if (session.SourceMode) return true;
        var (first, last) = (session.Locate(session.Selection.Start), session.Locate(session.Selection.End));
        return first.Unit.Kind is UnitKind.Code or UnitKind.Fence or UnitKind.Source && first.Unit.Leaf == last.Unit.Leaf;
    }

    public static bool Copy(EditorView view)
    {
        var session = view.Session;
        string markdown = session.CopyMarkdown();
        if (markdown.Length == 0) return false;
        var data = new DataObject();
        data.SetText(markdown);
        if (!IsLiteral(session) && markdown.Length <= MostHtml) data.SetData(DataFormats.Html, ClipboardHtml.Wrap(ToHtml(session, markdown), hasMarkdown: true));
        return Set(data);
    }

    public static void Cut(EditorView view)
    {
        // Nothing may be lost when the clipboard is not available.
        if (Copy(view)) view.Execute(static s => s.DeleteSelection());
    }

    public static void CopyRich(EditorView view) => CopyRich(view.Session, view.Session.CopyMarkdown());

    public static void CopyRich(EditorSession session, string markdown)
    {
        if (markdown.Length == 0) return;
        var data = new DataObject();
        string html = ToHtml(session, markdown);
        data.SetText(HtmlNode.Parse(html).InnerText.Trim());
        data.SetData(DataFormats.Html, ClipboardHtml.Wrap(html, hasMarkdown: false));
        Set(data);
    }

    public static void CopyHtml(EditorView view)
    {
        string markdown = view.Session.CopyMarkdown();
        if (markdown.Length > 0) SetText(ToHtml(view.Session, markdown));
    }

    public static async void Paste(MainWindow window, DocumentTab tab, bool isPlain = false)
    {
        if (tab is not { IsReadOnly: false, View: { } view, Session: { } session }) return;
        string text = "", html = "";
        string[] files = [];
        BitmapSource? picture = null;
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null) return;
            text = data.GetData(DataFormats.UnicodeText) as string ?? "";
            if (!isPlain && !IsLiteral(session))
            {
                if (data.GetDataPresent(DataFormats.Html)) html = ClipboardHtml.Unwrap(data.GetData(DataFormats.Html) as string ?? "");
                if (data.GetDataPresent(DataFormats.FileDrop)) files = data.GetData(DataFormats.FileDrop) as string[] ?? [];
                // Office offers a picture of everything that is copied, the text next to it is what is meant.
                if (text.Length == 0 && files.Length == 0) picture = ImageTools.FromClipboard(data);
            }
        }
        catch (Exception e) when (e is ExternalException or OutOfMemoryException) { return; }

        string[] pictures = [.. files.Where(ImageTools.IsPicture)];
        if (pictures.Length > 0)
        {
            ImageTools.InsertFiles(window, tab, pictures);
            return;
        }
        if (picture is not null)
        {
            ImageTools.InsertBitmap(window, tab, picture);
            return;
        }
        if (files.Length > 0 && text.Length == 0) text = string.Join('\n', files);
        await PasteAsync(view, text, html, isPlain);
    }

    /// <summary>Decides between the text and the HTML that a program offered, and inserts it.</summary>
    public static async Task PasteAsync(EditorView view, string text, string html, bool isPlain)
    {
        var session = view.Session;
        bool isLiteral = isPlain || IsLiteral(session), isCell = session.Locate(session.Caret).Unit.Kind == UnitKind.TableRow;
        if (!isLiteral && ClipboardHtml.IsUrl(text.Trim()))
        {
            string url = text.Trim();
            var selection = session.Selection;
            if (!selection.IsEmpty && session.SelectedText is var label && !label.AsSpan().ContainsAny('\n', '[', ']') && label.Trim().Length > 0)
            {
                view.Execute(s => s.ReplaceRange(selection.Start, selection.End, $"[{label}]({url.Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal)})"));
                return;
            }
            view.Execute(s => s.Paste(url));
            return;
        }
        if (html.Length == 0 && !isLiteral && ClipboardHtml.IsTable(text)) html = text;
        if (!isLiteral && !isCell && html.Length > 0 && !ClipboardHtml.HasMarkdownSource(html) && !ClipboardHtml.IsSourceCode(html))
        {
            string bullet = session.Settings.BulletMarker.ToString();
            var before = session.Text;
            string markdown = html.Length < LargeHtml ? HtmlToMarkdown.Convert(html, bullet) : await Task.Run(() => HtmlToMarkdown.Convert(html, bullet));
            if (markdown.Length > 0) text = markdown;
            // Typed while a large page was converted: the caret has moved, and the text goes where it is now.
            if (session.Text != before && session.IsReadOnly) return;
        }
        if (text.Length == 0) return;
        if (!isLiteral && IsLinkTarget(session) && LinkUrl(text) is { } target) text = target;
        view.Execute(s => s.Paste(text));
    }

    /// <summary>The caret stands between the parentheses of "[text]()".</summary>
    private static bool IsLinkTarget(EditorSession session)
    {
        var (start, end) = (session.Selection.Start, session.Selection.End);
        return start >= 2 && end < session.Text.Length && session.Text.ToString(start - 2, 2) == "](" && session.Text[end] == ')';
    }

    private static string? LinkUrl(string text) => System.Text.RegularExpressions.Regex.Match(text.Trim(), @"^\[[^\n]*?\]\(([^\n]*)\)$") is { Success: true } match ? match.Groups[1].Value : null;
}
