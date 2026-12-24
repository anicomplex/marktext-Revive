using System.Collections.Concurrent;
using System.Net.Http;
using System.Windows.Media.Imaging;

namespace MarkText.Revive.Editor;

internal enum ImageState : byte { Loading, Ready, Failed, Blocked }

/// <summary>One picture, shared by all places that show it. Decoded off the UI thread and frozen.</summary>
internal sealed class ImageEntry(string address)
{
    public string Address { get; } = address;
    public ImageState State { get; set; }
    public ImageSource? Source { get; set; }

    /// <summary>Size in CSS pixels, one per pixel of the file whatever resolution it claims, as browsers do.</summary>
    public Size Size { get; set; }
    public bool IsVector { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// Loads pictures for all documents. Addresses on the network are fetched only when the user allowed it, because
/// opening a file must not tell anybody that it was opened.
/// </summary>
internal sealed class ImageStore
{
    private const long LargestFile = 200L << 20;
    private static readonly Lazy<HttpClient> s_http = new(static () => new HttpClient { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = LargestFile });

    private readonly ConcurrentDictionary<string, ImageEntry> _entries = new(StringComparer.Ordinal);
    private readonly HashSet<string> _allowed = [];
    private readonly SemaphoreSlim _decoders = new(Math.Max(1, Environment.ProcessorCount / 2));

    public bool LoadsRemote { get; set; }

    /// <summary>Raised on the thread that asked for the picture, once it can be shown or has failed.</summary>
    public event Action<ImageEntry>? Loaded;

    public static bool IsRemote(string address) =>
        address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || address.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Full address of a source that may be relative to the folder of the document.</summary>
    public static string Resolve(string source, string? folder)
    {
        if (IsRemote(source) || source.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return source;
        if (source.StartsWith("//", StringComparison.Ordinal)) return "https:" + source;
        try
        {
            if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.IsFile) return uri.LocalPath;
            string path = Uri.UnescapeDataString(source.Split('?', '#')[0].Length > 0 && !File.Exists(source) ? source.Split('?', '#')[0] : source).Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathFullyQualified(path)) return path;
            return folder is null ? path : Path.GetFullPath(Path.Combine(folder, path.TrimStart(Path.DirectorySeparatorChar)));
        }
        catch (Exception e) when (e is ArgumentException or UriFormatException or NotSupportedException or PathTooLongException) { return source; }
    }

    public ImageEntry Get(string address)
    {
        if (_entries.TryGetValue(address, out var entry)) return entry;
        entry = _entries[address] = new ImageEntry(address);
        // A path on another computer would send the user's credentials there, so it counts as remote as well.
        bool isRemote = IsRemote(address) || address.StartsWith(@"\\", StringComparison.Ordinal);
        if (isRemote && !LoadsRemote && !_allowed.Contains(address)) entry.State = ImageState.Blocked;
        else Load(entry);
        return entry;
    }

    public void Allow(string address)
    {
        _allowed.Add(address);
        _entries.TryRemove(address, out _);
    }

    /// <summary>Allows what another store was allowed to load.</summary>
    public void Adopt(ImageStore other)
    {
        LoadsRemote = other.LoadsRemote;
        _allowed.UnionWith(other._allowed);
    }

    /// <summary>Forgets everything, so changed files are read again.</summary>
    public void Clear() => _entries.Clear();

    private async void Load(ImageEntry entry)
    {
        try
        {
            await Task.Run(async () =>
            {
                await _decoders.WaitAsync();
                try { Decode(entry, await ReadAsync(entry.Address)); }
                finally { _decoders.Release(); }
            });
            entry.State = ImageState.Ready;
        }
        catch (Exception e)
        {
            // Decoders report damaged files with many different exceptions. None of them may take the editor down.
            entry.State = ImageState.Failed;
            entry.Error = e.Message;
        }
        Loaded?.Invoke(entry);
    }

    public static async Task<string> DownloadTextAsync(string address) => await s_http.Value.GetStringAsync(address);

    private static async Task<byte[]> ReadAsync(string address)
    {
        if (IsRemote(address)) return await s_http.Value.GetByteArrayAsync(address);
        if (address.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            int comma = address.IndexOf(',');
            string data = address[(comma + 1)..];
            return address[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase) ? Convert.FromBase64String(data.Trim()) : System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(data));
        }
        if (new FileInfo(address).Length > LargestFile) throw new IOException("The picture is too large.");
        return await File.ReadAllBytesAsync(address);
    }

    private static void Decode(ImageEntry entry, byte[] bytes)
    {
        if (Svg.LooksLikeSvg(bytes))
        {
            var (drawing, size) = Svg.Render(System.Text.Encoding.UTF8.GetString(bytes));
            var image = new DrawingImage(drawing);
            image.Freeze();
            (entry.Source, entry.Size, entry.IsVector) = (image, size, true);
            return;
        }
        var header = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
        int width = header.PixelWidth, height = header.PixelHeight;
        int turn = Orientation(header);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.StreamSource = new MemoryStream(bytes);
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        // A photo of 50 megapixels would take 200 MB. Nothing on screen needs more than this.
        const int Enough = 2400;
        if (width > Enough && width >= height) bitmap.DecodePixelWidth = Enough;
        else if (height > Enough * 2) bitmap.DecodePixelHeight = Enough * 2;
        bitmap.Rotation = turn switch { 3 or 4 => Rotation.Rotate180, 5 or 6 => Rotation.Rotate90, 7 or 8 => Rotation.Rotate270, _ => Rotation.Rotate0 };
        bitmap.EndInit();
        bitmap.Freeze();
        (entry.Source, entry.Size) = (bitmap, turn >= 5 ? new Size(height, width) : new Size(width, height));
    }

    private static int Orientation(BitmapFrame frame)
    {
        try { return frame.Metadata is BitmapMetadata metadata && metadata.GetQuery("System.Photo.Orientation") is ushort value ? value : 1; }
        catch (Exception e) when (e is NotSupportedException or ArgumentException or InvalidOperationException or IOException) { return 1; }
    }
}

/// <summary>A picture in a line, or the box that stands for one that is loading, missing or blocked.</summary>
internal sealed class ImageVisual : InlineVisual
{
    private readonly Palette _palette;
    private readonly FormattedText? _label;

    public override bool LooksLike(InlineVisual other) =>
        other is ImageVisual image && ReferenceEquals(image.Entry, Entry) && (image.Width, image.Height) == (Width, Height) && image._label?.Text == _label?.Text;

    public ImageVisual(Palette palette, ImageEntry entry, double maxWidth, double? width, double? height, string alt, string blockedText, double maxHeight = double.PositiveInfinity)
    {
        _palette = palette;
        Entry = entry;
        double zoom = palette.Zoom;
        if (entry.State == ImageState.Ready)
        {
            double w = entry.Size.Width, h = entry.Size.Height;
            if (width is { } wantedWidth && height is { } wantedHeight) (w, h) = (wantedWidth, wantedHeight);
            else if (width is { } onlyWidth) (w, h) = (onlyWidth, h * onlyWidth / Math.Max(1, w));
            else if (height is { } onlyHeight) (w, h) = (w * onlyHeight / Math.Max(1, h), onlyHeight);
            (w, h) = (w * zoom, h * zoom);
            if (w > maxWidth) (w, h) = (maxWidth, h * maxWidth / w);
            if (h > maxHeight) (w, h) = (w * maxHeight / h, maxHeight);
            Width = Math.Max(1, Math.Round(w));
            Height = Math.Max(1, Math.Round(h));
            return;
        }
        string text = entry.State switch
        {
            ImageState.Blocked => $"{blockedText}  {(alt.Length > 0 ? alt : entry.Address)}",
            ImageState.Failed => alt.Length > 0 ? alt : entry.Address,
            _ => "…",
        };
        _label = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(Fonts.Interface, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            palette.FontSize * 0.85, palette.Brush("editorColor50"), null, palette.Formatting, palette.PixelsPerDip)
        { MaxTextWidth = Math.Max(20, maxWidth - 24 - palette.FontSize * 2), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        Width = Math.Min(maxWidth, Math.Ceiling(_label.WidthIncludingTrailingWhitespace) + palette.FontSize * 2 + 16);
        Height = Math.Round(palette.FontSize * 1.9);
    }

    public ImageEntry Entry { get; }
    public override double Width { get; }
    public override double Height { get; }
    public override double Baseline => _label is null ? Height : Height * 0.7;

    public override void Draw(DrawingContext dc, Point origin)
    {
        var bounds = new Rect(origin, new Size(Width, Height));
        if (_label is null)
        {
            dc.DrawImage(Entry.Source, bounds);
            return;
        }
        dc.DrawRoundedRectangle(_palette.Brush("editorColor04"), _palette.Pen("editorColor10", 1), bounds, 4, 4);
        double size = _palette.FontSize, x = bounds.X + 8, y = bounds.Y + (Height - size) / 2;
        var pen = new Pen(Entry.State == ImageState.Failed ? _palette.Brush("deleteColor") : _palette.Brush("editorColor50"), 1.2);
        dc.DrawRoundedRectangle(null, pen, new Rect(x, y, size * 1.2, size), 2, 2);
        dc.DrawLine(pen, new Point(x + 2, y + size - 3), new Point(x + size * 0.45, y + size * 0.45));
        dc.DrawLine(pen, new Point(x + size * 0.45, y + size * 0.45), new Point(x + size, y + size - 2));
        dc.DrawText(_label, new Point(x + size * 1.2 + 8, bounds.Y + (Height - _label.Height) / 2));
    }
}
