using System.Globalization;
using System.Printing;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MarkText.Revive.Core.Export;
using MarkText.Revive.Editor;

namespace MarkText.Revive.Printing;

/// <summary>Everything a document needs to become pages, taken from the editor at one moment.</summary>
/// <param name="Theme">Replaces the export theme that the settings name.</param>
internal sealed record PrintJob(Rope Text, MarkdownOptions Syntax, EditorSettings Editor, Preferences Preferences, ExportSettings Settings, EditorServices Services, string Title, string? Folder, string Language, Theme? Theme = null);

/// <summary>
/// Lays out documents in pages with the drawing code of the editor. All of it happens on a thread of its own, so the
/// editor stays usable while a book is being written.
/// </summary>
internal sealed partial class PagePrinter
{
    private const double UnitsPerMillimetre = 96 / 25.4, HeaderGap = 16;
    private readonly PrintJob _job;
    private readonly EditorView _view;
    private readonly Size _page;
    private readonly Rect _area;
    private readonly double _top, _bottom;
    private readonly Palette _palette;

    [GeneratedRegex(@"^ {0,3}\[TOC\] *$", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex TocLine();

    /// <param name="scale">Pixels of a unit when the result is a picture, or zero for pages.</param>
    private PagePrinter(PrintJob job, double scale = 0)
    {
        _job = job;
        var settings = job.Settings;
        if (scale > 0)
        {
            // A picture is one page that is as high as it has to be.
            _page = new Size(Math.Clamp(settings.ImageWidth, 200, 4000), Math.Clamp(settings.ImageMaxHeight, 1000, MostPixels) / scale);
            double margin = Math.Clamp(settings.ImageMargin, 0, _page.Width / 4);
            _area = new Rect(margin, margin, _page.Width - 2 * margin, _page.Height - 2 * margin);
        }
        else
        {
            var (width, height) = settings.PageInMillimetres;
            _page = new Size(width * UnitsPerMillimetre, height * UnitsPerMillimetre);
            double Margin(double millimetres, double most) => Math.Clamp(millimetres * UnitsPerMillimetre, 0, most * 0.45);
            double left = Margin(settings.PageMarginLeft, _page.Width), top = Margin(settings.PageMarginTop, _page.Height);
            _area = new Rect(left, top, _page.Width - left - Margin(settings.PageMarginRight, _page.Width), _page.Height - top - Margin(settings.PageMarginBottom, _page.Height));
            double cell = CellSize * 1.5;
            _top = settings.HeaderType != 0 ? cell + HeaderGap : 0;
            _bottom = settings.FooterType != 0 ? cell + HeaderGap : 0;
        }
        _palette = new Palette(ThemeOf(job), job.Preferences, 1, scale > 0 ? scale : 4, isPage: true);
        var session = new EditorSession(new MarkdownDocument(new TextDocument(Rope.From(Compose(job))), job.Syntax) { SynchronousBudget = int.MaxValue }, job.Editor) { IsReadOnly = true };
        var services = new EditorServices { Text = key => key == "revive.loadImage" ? "" : job.Services.Text(key) };
        services.Images.Adopt(job.Services.Images);
        services.Diagrams.Adopt(job.Services.Diagrams);
        _view = new EditorView(session, _palette) { Services = services, BaseFolder = job.Folder, MaxObjectHeight = _area.Height - _top - _bottom - 40 };
        _view.SetPageWidth(Math.Floor(_area.Width));
    }

    private double CellSize => _job.Settings.HeaderFooterCustomize ? Math.Clamp(_job.Settings.HeaderFooterFontSize, 6, 40) : 12;

    /// <summary>Colors of the export themes in the words of the editor themes.</summary>
    private static string ColorsOf(string theme) => theme switch
    {
        "academic" => ":root{--editorColor:#212121;--linkColor:#212121;--listMarkerColor:#212121;--blockquoteBorderColor:transparent;--blockquoteTextColor:#282828;--tableBorderColor:#1a1a1a;--hrColor:#b0b0b0;--codeBlockBgColor:#f6f8fa;}",
        "liber" => ":root{--editorColor:#212121;--linkColor:#0969da;--listMarkerColor:#212121;--blockquoteBorderColor:#d1d9e0;--blockquoteTextColor:#59636e;--tableBorderColor:#d1d9e0;--hrColor:#d7d8d9;--codeBlockBgColor:#f6f8fa;}",
        _ => ":root{--editorColor:#1f2328;--linkColor:#0969da;--listMarkerColor:#1f2328;--blockquoteBorderColor:#d1d9e0;--blockquoteTextColor:#59636e;--tableBorderColor:#d1d9e0;--hrColor:#d1d9e0;--codeBlockBgColor:#f6f8fa;}",
    };

    private static Theme ThemeOf(PrintJob job)
    {
        var settings = job.Settings;
        var theme = job.Theme;
        if (theme is null)
        {
            var dark = new Rgba(0x28, 0x28, 0x28);
            var line = new Edge(1, new Rgba(0x1f, 0x23, 0x28).WithAlpha(0.1));
            HeadingStyle[] serious = [.. new[] { 1.8, 1.6, 1.4, 1.2, 1.2, 1 }.Select((size, i) => new HeadingStyle(size, 1.3, i == 5 && settings.Theme == "liber" ? 400 : 600, dark))];
            var style = settings.Theme switch
            {
                "academic" => new ThemeStyle { Font = "Georgia, Palatino Linotype, Times New Roman", LineHeight = 1.3, Headings = serious },
                "liber" => new ThemeStyle { Font = "Source Sans Pro, Segoe UI", LineHeight = 1.3, Headings = serious },
                _ => new ThemeStyle { Font = "Segoe UI", LineHeight = 1.5, Headings = [.. new[] { 2, 1.5, 1.25, 1, 0.875, 0.85 }.Select((size, i) => new HeadingStyle(size, 1.3, 600, new Rgba(0x1f, 0x23, 0x28), Bottom: i < 2 ? line : default))] },
            };
            theme = Theme.Get("light", ColorsOf(settings.Theme)).With(style with { IsFixed = true, FontSize = 16, CodeSize = 13.6, CodeBorder = line });
        }
        if (!settings.FontSettingsOverwrite) return theme;
        double size = Math.Clamp(settings.FontSize, 6, 72);
        var own = theme.Style ?? new ThemeStyle();
        return theme.With(own with
        {
            IsFixed = true, FontSize = size, CodeSize = (own.CodeSize ?? 13.6) / (own.FontSize ?? 16) * size, LineHeight = Math.Clamp(settings.LineHeight, 1, 3),
            Font = settings.FontFamily is not ("Default" or "") ? settings.FontFamily : own.Font ?? job.Preferences.String("editorFontFamily"),
        });
    }

    // ---- Text --------------------------------------------------------------------------------------------------

    /// <summary>The document with what only exists on paper: numbers of headings and the table of contents.</summary>
    private static string Compose(PrintJob job)
    {
        string text = job.Text.ToString();
        var settings = job.Settings;
        var blocks = BlockParser.ParseAll(job.Text, job.Syntax);
        var edits = new List<(int Start, int End, string Text)>();
        if (settings.AutoNumberingHeadings)
        {
            int[] counters = new int[7];
            int at = 0;
            foreach (var top in blocks)
            {
                foreach (var block in top.Children)
                {
                    if (block.Kind != BlockKind.Heading || block.Lines.Count == 0) continue;
                    Array.Clear(counters, block.Level + 1, 6 - block.Level);
                    if (block.Level == 1) continue;
                    counters[block.Level]++;
                    string number = string.Join('.', counters.Skip(2).Take(block.Level - 1));
                    edits.Add((at + block.Lines[0].Start, at + block.Lines[0].Start, number + ". "));
                }
                at += top.Length;
            }
        }
        if (!settings.ShowFrontMatter && blocks.Count > 0 && blocks[0].Children is [{ Kind: BlockKind.FrontMatter } matter]) edits.Insert(0, (0, matter.End, ""));
        var toc = TocLine().Match(text);
        if (toc.Success && !text.AsSpan(0, toc.Index).TrimEnd(' ').EndsWith("```\n", StringComparison.Ordinal))
        {
            var lines = new StringBuilder($"**{(settings.TocTitle.Length > 0 ? settings.TocTitle : "Table of Contents")}**\n\n");
            var headings = MarkdownDocument.Outline(job.Text, blocks, job.Syntax).FindAll(h => settings.TocIncludeTopHeading || h.Level > 1);
            int least = headings.Count == 0 ? 1 : headings.Min(static h => h.Level);
            foreach (var heading in headings) lines.Append(' ', 2 * (heading.Level - least)).Append("- [").Append(heading.Text.Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal)).Append("](#").Append(heading.Slug).Append(")\n");
            edits.Add((toc.Index, toc.Index + toc.Length, lines.ToString().TrimEnd('\n')));
        }
        edits.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        for (int i = edits.Count - 1; i >= 0; i--) text = string.Concat(text.AsSpan(0, edits[i].Start), edits[i].Text, text.AsSpan(edits[i].End));
        return text;
    }

    // ---- Pages -------------------------------------------------------------------------------------------------

    private async Task WaitForObjectsAsync()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        // A picture that takes longer than this is left out rather than holding up everything else.
        while (!_view.PrepareObjects() && watch.Elapsed < TimeSpan.FromSeconds(40)) await Task.Delay(50);
    }

    private DrawingGroup Draw(List<EditorView.PagePart> parts)
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            var settings = _job.Settings;
            if (_palette.Theme.Background != new Rgba(255, 255, 255)) dc.DrawRectangle(_palette.Brush("editorBgColor"), null, new Rect(_page));
            if (settings.HeaderType != 0) DrawCells(dc, settings.HeaderType, settings.HeaderTextLeft, settings.HeaderTextCenter, settings.HeaderTextRight, _area.Top, isHeader: true);
            if (settings.FooterType != 0) DrawCells(dc, settings.FooterType, settings.FooterTextLeft, settings.FooterTextCenter, settings.FooterTextRight, _area.Bottom - CellSize * 1.5, isHeader: false);
            dc.PushTransform(new TranslateTransform(_area.Left, _area.Top + _top));
            foreach (var part in parts) _view.DrawPart(dc, part);
            dc.Pop();
        }
        return drawing;
    }

    private void DrawCells(DrawingContext dc, int type, string left, string center, string right, double y, bool isHeader)
    {
        if (type == 1) (left, right) = ("", "");
        Cell(left, TextAlignment.Left);
        Cell(center, TextAlignment.Center);
        Cell(right, TextAlignment.Right);
        // The two serious themes draw a line even when nobody asked for one.
        if (!(_job.Settings.HeaderFooterCustomize ? _job.Settings.HeaderFooterStyled : _job.Settings.Theme != "default")) return;
        double at = isHeader ? y + CellSize * 1.5 + 2 : y - 2;
        dc.DrawRectangle(_job.Theme is null ? _palette.Brush(new Rgba(0x1c, 0x1c, 0x1c)) : _palette.Brush("editorColor"), null, new Rect(_area.Left, at, _area.Width, 0.8));

        void Cell(string text, TextAlignment alignment)
        {
            if (text.Length == 0) return;
            var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(_palette.BodyFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), CellSize, _palette.Brush("editorColor"), null, TextFormattingMode.Ideal, 4)
            {
                MaxTextWidth = _area.Width, MaxLineCount = 1, TextAlignment = alignment, Trimming = TextTrimming.CharacterEllipsis,
            };
            dc.DrawText(formatted, new Point(_area.Left, y));
        }
    }

    private double PageHeight => _area.Height - _top - _bottom;

    private async Task WritePdfAsync(string path, IProgress<double>? progress, CancellationToken cancellation)
    {
        await WaitForObjectsAsync();
        // An interrupted export must not leave half of a file, or destroy the one that was there.
        string temporary = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                var writer = new PdfWriter(stream);
                var outline = _view.Session.Markdown.Outline();
                var headings = new List<(string, int, int, double)>();
                var anchors = new Dictionary<string, (int, double)>();
                int page = 0, next = 0, length = Math.Max(1, _view.Session.Text.Length);
                foreach (var parts in _view.Pages(PageHeight))
                {
                    cancellation.ThrowIfCancellationRequested();
                    writer.AddPage(_page, Draw(parts), parts.SelectMany(_view.LinksOf).Where(static l => IsLink(l.Url)).Select(l => new PageLink(Rect.Offset(l.Bounds, _area.Left, _area.Top + _top), l.Url)));
                    foreach (var part in parts)
                    {
                        int end = part.Unit.Origin + part.Unit.Unit.End;
                        for (; next < outline.Count && outline[next].Offset <= end && part.From == 0; next++)
                        {
                            double y = _area.Top + _top + part.Y;
                            headings.Add((outline[next].Text, outline[next].Level, page, y));
                            anchors.TryAdd(outline[next].Slug.ToLowerInvariant(), (page, y));
                        }
                    }
                    if (parts.Count > 0) progress?.Report((double)(parts[^1].Unit.Origin + parts[^1].Unit.Unit.End) / length);
                    _view.Release(parts);
                    page++;
                }
                if (page == 0) writer.AddPage(_page, new DrawingGroup(), []);
                writer.Finish(_job.Title, _job.Language, headings, anchors, _page.Height);
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }

        static bool IsLink(string url) => url.StartsWith('#') || Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto";
    }

    // ---- Pictures ----------------------------------------------------------------------------------------------

    /// <summary>What common programs still open, and a file of this format may have.</summary>
    private const double MostPixels = 65_000;

    /// <summary>Writes the document as one long picture, or as several with numbers when it is too long for that. Returns the files.</summary>
    private async Task<List<string>> WriteImagesAsync(string path, double scale, IProgress<double>? progress, CancellationToken cancellation)
    {
        await WaitForObjectsAsync();
        var finished = new List<string>();
        int length = Math.Max(1, _view.Session.Text.Length);
        try
        {
            foreach (var parts in _view.Pages(PageHeight).DefaultIfEmpty([]))
            {
                string file = $"{path}.{finished.Count + 1}.tmp";
                finished.Add(file);
                using (var stream = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16)) WriteImage(stream, parts, scale, cancellation);
                if (parts.Count > 0) progress?.Report((double)(parts[^1].Unit.Origin + parts[^1].Unit.Unit.End) / length);
                _view.Release(parts);
            }
            var files = new List<string>();
            string name = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path)), digits = new('0', finished.Count.ToString(CultureInfo.InvariantCulture).Length);
            for (int i = 0; i < finished.Count; i++) files.Add(finished.Count == 1 ? path : $"{name}-{(i + 1).ToString(digits, CultureInfo.InvariantCulture)}{Path.GetExtension(path)}");
            for (int i = 0; i < files.Count; i++) File.Move(finished[i], files[i], overwrite: true);
            return files;
        }
        catch
        {
            foreach (string file in finished) File.Delete(file);
            throw;
        }
    }

    private void WriteImage(Stream stream, List<EditorView.PagePart> parts, double scale, CancellationToken cancellation)
    {
        const int Rows = 1024;
        double bottom = parts.Count == 0 ? _palette.TypographyOf.LineHeight : parts[^1].Y + parts[^1].To - parts[^1].From;
        int width = (int)Math.Round(_page.Width * scale), height = (int)Math.Ceiling((bottom + 2 * _area.Top) * scale);
        using var png = new PngWriter(stream, width, height, scale);
        var bitmap = new RenderTargetBitmap(width, Math.Min(Rows, height), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        byte[] pixels = new byte[4 * width * bitmap.PixelHeight];
        for (int row = 0; row < height; row += Rows)
        {
            cancellation.ThrowIfCancellationRequested();
            double from = row / scale - _area.Top, to = from + bitmap.PixelHeight / scale;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(_palette.Brush(_palette.Theme.Background with { A = 255 }), null, new Rect(0, 0, _page.Width, bitmap.PixelHeight / scale));
                dc.PushTransform(new TranslateTransform(_area.Left, -from));
                // Boxes reach a little beyond the place of their text.
                foreach (var part in parts) if (part.Y - 40 < to && part.Y + part.To - part.From + 40 > from) _view.DrawPart(dc, part);
            }
            bitmap.Clear();
            bitmap.Render(visual);
            bitmap.CopyPixels(pixels, 4 * width, 0);
            png.Write(pixels, 4 * width, Math.Min(bitmap.PixelHeight, height - row));
        }
        png.Finish();
    }

    // ---- Threads -----------------------------------------------------------------------------------------------

    private static Task RunAsync(Func<Task> work) => RunAsync(async () =>
    {
        await work();
        return true;
    });

    private static Task<T> RunAsync<T>(Func<Task<T>> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
            {
                try { done.SetResult(await work()); }
                catch (OperationCanceledException) { done.SetCanceled(); }
                catch (Exception e) { done.SetException(e); }
                Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            });
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Pages", Priority = ThreadPriority.BelowNormal };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    public static Task ExportPdfAsync(PrintJob job, string path, IProgress<double>? progress = null, CancellationToken cancellation = default) =>
        RunAsync(() => new PagePrinter(job).WritePdfAsync(path, progress, cancellation));

    public static Task<List<string>> ExportImagesAsync(PrintJob job, string path, IProgress<double>? progress = null, CancellationToken cancellation = default)
    {
        double scale = Math.Clamp(job.Settings.ImageScale, 1, 4);
        return RunAsync(() => new PagePrinter(job, scale).WriteImagesAsync(path, scale, progress, cancellation));
    }

    public static Task PrintAsync(PrintJob job, string queueName, string ticket) => RunAsync(async () =>
    {
        var printer = new PagePrinter(job);
        await printer.WaitForObjectsAsync();
        using var server = new LocalPrintServer();
        using var queue = Find(server, queueName);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(ticket));
        PrintQueue.CreateXpsDocumentWriter(queue).Write(new Paginator(printer), new PrintTicket(stream));
    });

    private static PrintQueue Find(LocalPrintServer server, string name) =>
        server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections]).FirstOrDefault(q => q.FullName == name) ?? server.GetPrintQueue(name);

    private sealed class Paginator(PagePrinter printer) : DocumentPaginator
    {
        private readonly List<List<EditorView.PagePart>> _parts = [.. printer._view.Pages(printer.PageHeight)];

        public override bool IsPageCountValid => true;
        public override int PageCount => _parts.Count;
        public override Size PageSize { get => printer._page; set { } }
        public override IDocumentPaginatorSource Source => null!;

        public override DocumentPage GetPage(int pageNumber)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) dc.DrawDrawing(printer.Draw(_parts[pageNumber]));
            return new DocumentPage(visual, printer._page, new Rect(printer._page), printer._area);
        }
    }
}
