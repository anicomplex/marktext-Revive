using System.Globalization;
using System.Text;
using System.Windows.Media.Imaging;
using MarkText.Revive.Core.Export;

namespace MarkText.Revive.Printing;

/// <summary>A place on a page that leads somewhere: to an address, or to another place in the document.</summary>
internal readonly record struct PageLink(Rect Bounds, string Address);

/// <summary>Turns WPF drawings into the pages of a PDF file. Text stays text, with fonts reduced to the glyphs in use.</summary>
internal sealed class PdfWriter
{
    private const double PointsPerUnit = 0.75;
    private readonly PdfFile _file;
    private readonly int _pages, _resources;
    private readonly List<int> _pageIds = [];
    private readonly Dictionary<(Uri, int), PdfFont> _fonts = [];
    private readonly Dictionary<ImageSource, string> _images = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> _imageIds = [];
    private readonly SortedSet<int> _opacities = [];
    private readonly StringBuilder _out = new();
    private readonly List<(int Page, PageLink Link, int Id)> _internalLinks = [];
    private double _opacity = 1;

    public PdfWriter(Stream stream)
    {
        _file = new PdfFile(stream);
        (_pages, _resources) = (_file.Reserve(), _file.Reserve());
    }

    private static string N(double value) => PdfFile.Number(value);

    // ---- Pages -------------------------------------------------------------------------------------------------

    public void AddPage(Size size, Drawing drawing, IEnumerable<PageLink> links)
    {
        _out.Clear();
        _opacity = 1;
        // PDF counts from the bottom in points, WPF from the top in units of 1/96 inch.
        _out.Append($"{N(PointsPerUnit)} 0 0 {N(-PointsPerUnit)} 0 {N(size.Height * PointsPerUnit)} cm\n");
        Draw(drawing, Matrix.Identity, new Rect(size));
        int content = _file.WriteStream("", Encoding.Latin1.GetBytes(_out.ToString()));
        int page = _file.Reserve();
        var annotations = new List<int>();
        foreach (var link in links)
        {
            if (link.Address.StartsWith('#'))
            {
                int id = _file.Reserve();
                _internalLinks.Add((_pageIds.Count, link with { Bounds = Flip(link.Bounds) }, id));
                annotations.Add(id);
            }
            else annotations.Add(_file.Write($"<</Type/Annot/Subtype/Link/Rect[{Corners(Flip(link.Bounds))}]/Border[0 0 0]/A<</S/URI/URI{PdfFile.Text(Uri.TryCreate(link.Address, UriKind.Absolute, out var uri) ? uri.AbsoluteUri : link.Address)}>>>>"));
        }
        string notes = annotations.Count > 0 ? $"/Annots[{string.Join(' ', annotations.Select(static a => $"{a} 0 R"))}]" : "";
        _file.Write($"<</Type/Page/Parent {_pages} 0 R/MediaBox[0 0 {N(size.Width * PointsPerUnit)} {N(size.Height * PointsPerUnit)}]/Resources {_resources} 0 R/Contents {content} 0 R{notes}>>", page);
        _pageIds.Add(page);

        Rect Flip(Rect r) => new(r.X * PointsPerUnit, (size.Height - r.Bottom) * PointsPerUnit, r.Width * PointsPerUnit, r.Height * PointsPerUnit);
    }

    private static string Corners(Rect r) => $"{N(r.Left)} {N(r.Top)} {N(r.Right)} {N(r.Bottom)}";

    /// <param name="headings">Title, level and place of each heading. The place is the distance from the top of its page.</param>
    /// <param name="anchors">Where links inside of the document lead to.</param>
    public void Finish(string title, string language, IReadOnlyList<(string Title, int Level, int Page, double Top)> headings, IReadOnlyDictionary<string, (int Page, double Top)> anchors, double pageHeight)
    {
        string Destination(int page, double top) => $"[{_pageIds[Math.Clamp(page, 0, _pageIds.Count - 1)]} 0 R/XYZ null {N((pageHeight - top) * PointsPerUnit)} null]";
        foreach (var (_, link, id) in _internalLinks)
        {
            string target = anchors.TryGetValue(Uri.UnescapeDataString(link.Address[1..]).ToLowerInvariant(), out var place) ? $"/Dest{Destination(place.Page, place.Top)}" : "";
            _file.Write($"<</Type/Annot/Subtype/Link/Rect[{Corners(link.Bounds)}]/Border[0 0 0]{target}>>", id);
        }

        var fonts = new StringBuilder();
        foreach (var font in _fonts.Values) foreach (var (name, id) in font.Write(_file)) fonts.Append($"/{name} {id} 0 R");
        string images = string.Concat(_imageIds.Select(static i => $"/{i.Key} {i.Value} 0 R")), states = string.Concat(_opacities.Select(static o => $"/G{o}<</ca {N(o / 1000.0)}/CA {N(o / 1000.0)}>>"));
        _file.Write($"<</Font<<{fonts}>>/XObject<<{images}>>/ExtGState<<{states}>>>>", _resources);
        _file.Write($"<</Type/Pages/Count {_pageIds.Count}/Kids[{string.Join(' ', _pageIds.Select(static p => $"{p} 0 R"))}]>>", _pages);

        string outlines = "";
        if (headings.Count > 0) outlines = $"/Outlines {WriteOutline(headings, Destination)} 0 R/PageMode/UseOutlines";
        int catalog = _file.Write($"<</Type/Catalog/Pages {_pages} 0 R/Lang{PdfFile.Text(language)}/ViewerPreferences<</DisplayDocTitle true>>{outlines}>>");
        var now = DateTimeOffset.Now;
        string offset = now.Offset < TimeSpan.Zero ? "-" : "+";
        int info = _file.Write($"<</Title{PdfFile.Text(title)}/Producer(MarkText Revive)/CreationDate(D:{now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}{offset}{now.Offset.Duration():hh\\'mm\\'})>>");
        _file.Finish(catalog, info);
    }

    private int WriteOutline(IReadOnlyList<(string Title, int Level, int Page, double Top)> headings, Func<int, double, string> destination)
    {
        int root = _file.Reserve();
        int[] ids = [.. headings.Select(_ => _file.Reserve())], parents = new int[headings.Count];
        var children = new Dictionary<int, List<int>> { [-1] = [] };
        var open = new Stack<int>();
        for (int i = 0; i < headings.Count; i++)
        {
            while (open.TryPeek(out int above) && headings[above].Level >= headings[i].Level) open.Pop();
            parents[i] = open.TryPeek(out int parent) ? parent : -1;
            children[parents[i]].Add(i);
            children[i] = [];
            open.Push(i);
        }
        for (int i = 0; i < headings.Count; i++)
        {
            var siblings = children[parents[i]];
            int at = siblings.IndexOf(i);
            string text = $"<</Title{PdfFile.Text(headings[i].Title)}/Parent {(parents[i] < 0 ? root : ids[parents[i]])} 0 R/Dest{destination(headings[i].Page, headings[i].Top)}";
            if (at > 0) text += $"/Prev {ids[siblings[at - 1]]} 0 R";
            if (at + 1 < siblings.Count) text += $"/Next {ids[siblings[at + 1]]} 0 R";
            if (children[i].Count > 0) text += $"/First {ids[children[i][0]]} 0 R/Last {ids[children[i][^1]]} 0 R/Count {-children[i].Count}";
            _file.Write(text + ">>", ids[i]);
        }
        return _file.Write($"<</Type/Outlines/First {ids[children[-1][0]]} 0 R/Last {ids[children[-1][^1]]} 0 R/Count {children[-1].Count}>>", root);
    }

    // ---- Drawings ----------------------------------------------------------------------------------------------

    private void Draw(Drawing drawing, Matrix toPage, Rect clip)
    {
        switch (drawing)
        {
            case DrawingGroup group: DrawGroup(group, toPage, clip); break;
            case GlyphRunDrawing { GlyphRun: { } run, ForegroundBrush: { } brush }: DrawGlyphs(run, brush, toPage, clip); break;
            case GeometryDrawing { Geometry: { } geometry } shape: DrawGeometry(shape, geometry, toPage, clip); break;
            case ImageDrawing { ImageSource: { } source } image when image.Rect is { Width: > 0, Height: > 0 }: DrawImage(source, image.Rect, toPage, clip); break;
        }
    }

    private void DrawGroup(DrawingGroup group, Matrix toPage, Rect clip)
    {
        if (group.Opacity <= 0) return;
        _out.Append("q\n");
        double outer = _opacity;
        _opacity *= group.Opacity;
        if (group.Transform is { } transform && !transform.Value.IsIdentity)
        {
            var m = transform.Value;
            _out.Append($"{N(m.M11)} {N(m.M12)} {N(m.M21)} {N(m.M22)} {N(m.OffsetX)} {N(m.OffsetY)} cm\n");
            toPage = m * toPage;
        }
        if (group.ClipGeometry is { } shape)
        {
            clip.Intersect(Rect.Transform(shape.Bounds, toPage));
            var path = ToPath(shape);
            AppendPath(path, onlyFilled: true);
            _out.Append(path.FillRule == FillRule.EvenOdd ? "W* n\n" : "W n\n");
        }
        if (!clip.IsEmpty) foreach (var child in group.Children) Draw(child, toPage, clip);
        _opacity = outer;
        _out.Append("Q\n");
    }

    private bool IsVisible(Rect bounds, Matrix toPage, Rect clip)
    {
        if (bounds.IsEmpty) return false;
        bounds.Transform(toPage);
        return bounds.IntersectsWith(clip);
    }

    private void SetColor(Color color, double opacity, bool isStroke)
    {
        _out.Append($"{N(color.R / 255.0)} {N(color.G / 255.0)} {N(color.B / 255.0)} {(isStroke ? "RG" : "rg")}\n");
        SetOpacity(opacity * color.A / 255.0);
    }

    private void SetOpacity(double opacity)
    {
        int thousandths = Math.Clamp((int)Math.Round(opacity * _opacity * 1000), 0, 1000);
        _opacities.Add(thousandths);
        _out.Append($"/G{thousandths} gs\n");
    }

    private void DrawGeometry(GeometryDrawing drawing, Geometry geometry, Matrix toPage, Rect clip)
    {
        var bounds = geometry.GetRenderBounds(drawing.Pen);
        if (!IsVisible(bounds, toPage, clip)) return;
        if (drawing.Brush is not (null or SolidColorBrush) || drawing.Pen?.Brush is not (null or SolidColorBrush))
        {
            DrawAsPicture(drawing, bounds, toPage);
            return;
        }
        var path = ToPath(geometry);
        bool isEvenOdd = path.FillRule == FillRule.EvenOdd;
        if (drawing.Brush is SolidColorBrush { Color.A: > 0 } brush)
        {
            SetColor(brush.Color, brush.Opacity, isStroke: false);
            if (AppendPath(path, onlyFilled: true)) _out.Append(isEvenOdd ? "f*\n" : "f\n");
        }
        if (drawing.Pen is not { Brush: SolidColorBrush { Color.A: > 0 } line, Thickness: > 0 } pen) return;
        SetColor(line.Color, line.Opacity, isStroke: true);
        _out.Append($"{N(pen.Thickness)} w {(pen.StartLineCap == PenLineCap.Round ? 1 : pen.StartLineCap == PenLineCap.Square ? 2 : 0)} J {(pen.LineJoin == PenLineJoin.Round ? 1 : pen.LineJoin == PenLineJoin.Bevel ? 2 : 0)} j {N(Math.Max(1, pen.MiterLimit))} M\n");
        var dashes = pen.DashStyle?.Dashes;
        _out.Append(dashes is { Count: > 0 } ? $"[{string.Join(' ', dashes.Select(d => N(d * pen.Thickness)))}] {N(pen.DashStyle!.Offset * pen.Thickness)} d\n" : "[] 0 d\n");
        if (AppendPath(path, onlyFilled: false)) _out.Append("S\n");
    }

    /// <summary>Gradients are rare in documents and are drawn as pictures of a high resolution.</summary>
    private void DrawAsPicture(Drawing drawing, Rect bounds, Matrix toPage)
    {
        double scale = Math.Min(3 * Math.Sqrt(Math.Abs(toPage.Determinant)), Math.Sqrt(16_000_000 / Math.Max(1, bounds.Width * bounds.Height)));
        int width = Math.Max(1, (int)Math.Ceiling(bounds.Width * scale)), height = Math.Max(1, (int)Math.Ceiling(bounds.Height * scale));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new MatrixTransform(width / bounds.Width, 0, 0, height / bounds.Height, -bounds.X * width / bounds.Width, -bounds.Y * height / bounds.Height));
            dc.DrawDrawing(drawing);
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        PlaceBitmap(bitmap, bounds);
    }

    private static PathGeometry ToPath(Geometry geometry) => geometry as PathGeometry is { Transform: null or { Value.IsIdentity: true } } path ? path : PathGeometry.CreateFromGeometry(geometry);

    private static string P(Point p) => $"{N(p.X)} {N(p.Y)}";

    private bool AppendPath(PathGeometry path, bool onlyFilled)
    {
        bool any = false;
        foreach (var figure in path.Figures)
        {
            if (onlyFilled && !figure.IsFilled) continue;
            any = true;
            var at = figure.StartPoint;
            _out.Append($"{P(at)} m\n");
            foreach (var segment in figure.Segments)
            {
                // A gap in the line is only a gap for the pen.
                if (!onlyFilled && !segment.IsStroked)
                {
                    at = EndOf(segment, at);
                    _out.Append($"{P(at)} m\n");
                    continue;
                }
                switch (segment)
                {
                    case LineSegment line: Line(line.Point); break;
                    case PolyLineSegment lines: foreach (var p in lines.Points) Line(p); break;
                    case BezierSegment b: Curve(b.Point1, b.Point2, b.Point3); break;
                    case PolyBezierSegment b: for (int i = 0; i + 2 < b.Points.Count; i += 3) Curve(b.Points[i], b.Points[i + 1], b.Points[i + 2]); break;
                    case QuadraticBezierSegment q: Quadratic(q.Point1, q.Point2); break;
                    case PolyQuadraticBezierSegment q: for (int i = 0; i + 1 < q.Points.Count; i += 2) Quadratic(q.Points[i], q.Points[i + 1]); break;
                    case ArcSegment arc:
                        var flat = new PathGeometry([new PathFigure(at, [arc.CloneCurrentValue()], false)]).GetFlattenedPathGeometry(0.02, ToleranceType.Absolute);
                        foreach (var part in flat.Figures[0].Segments)
                        {
                            if (part is PolyLineSegment many) foreach (var p in many.Points) Line(p);
                            else if (part is LineSegment one) Line(one.Point);
                        }
                        Line(arc.Point);
                        break;
                }
            }
            if (figure.IsClosed) _out.Append("h\n");

            void Line(Point p)
            {
                _out.Append($"{P(p)} l\n");
                at = p;
            }

            void Curve(Point a, Point b, Point c)
            {
                _out.Append($"{P(a)} {P(b)} {P(c)} c\n");
                at = c;
            }

            void Quadratic(Point control, Point end) => Curve(at + (control - at) * 2 / 3, end + (control - end) * 2 / 3, end);
        }
        return any;

        static Point EndOf(PathSegment segment, Point at) => segment switch
        {
            LineSegment s => s.Point, PolyLineSegment { Points.Count: > 0 } s => s.Points[^1], BezierSegment s => s.Point3, PolyBezierSegment { Points.Count: > 0 } s => s.Points[^1],
            QuadraticBezierSegment s => s.Point2, PolyQuadraticBezierSegment { Points.Count: > 0 } s => s.Points[^1], ArcSegment s => s.Point, _ => at,
        };
    }

    // ---- Pictures ----------------------------------------------------------------------------------------------

    private void DrawImage(ImageSource source, Rect bounds, Matrix toPage, Rect clip)
    {
        if (!IsVisible(bounds, toPage, clip)) return;
        if (source is DrawingImage { Drawing: { } drawing } && source is { Width: > 0, Height: > 0 })
        {
            // A drawing as a picture is cut and stretched to its bounds.
            var inner = drawing.Bounds;
            var matrix = new Matrix(bounds.Width / inner.Width, 0, 0, bounds.Height / inner.Height, bounds.X - inner.X * bounds.Width / inner.Width, bounds.Y - inner.Y * bounds.Height / inner.Height);
            _out.Append($"q {N(matrix.M11)} 0 0 {N(matrix.M22)} {N(matrix.OffsetX)} {N(matrix.OffsetY)} cm\n");
            Draw(drawing, matrix * toPage, clip);
            _out.Append("Q\n");
        }
        else if (source is BitmapSource bitmap) PlaceBitmap(bitmap, bounds);
    }

    private void PlaceBitmap(BitmapSource bitmap, Rect bounds)
    {
        if (!_images.TryGetValue(bitmap, out string? name))
        {
            name = _images[bitmap] = $"I{_images.Count}";
            _imageIds[name] = WriteBitmap(bitmap);
        }
        SetOpacity(1);
        _out.Append($"q {N(bounds.Width)} 0 0 {N(-bounds.Height)} {N(bounds.X)} {N(bounds.Bottom)} cm /{name} Do Q\n");
    }

    private int WriteBitmap(BitmapSource bitmap)
    {
        var source = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        int width = source.PixelWidth, height = source.PixelHeight;
        byte[] colors = new byte[width * height * 3], alpha = new byte[width * height], row = new byte[width * 4];
        bool isOpaque = true;
        for (int y = 0, at = 0; y < height; y++)
        {
            source.CopyPixels(new Int32Rect(0, y, width, 1), row, row.Length, 0);
            for (int x = 0; x < width; x++, at++)
            {
                colors[at * 3] = row[x * 4 + 2];
                colors[at * 3 + 1] = row[x * 4 + 1];
                colors[at * 3 + 2] = row[x * 4];
                isOpaque &= (alpha[at] = row[x * 4 + 3]) == 255;
            }
        }
        string entries = $"/Type/XObject/Subtype/Image/Width {width}/Height {height}/ColorSpace/DeviceRGB/BitsPerComponent 8";
        byte[] packed = PdfFile.Compress(colors);
        if (!isOpaque) entries += $"/SMask {_file.WriteStream($"/Type/XObject/Subtype/Image/Width {width}/Height {height}/ColorSpace/DeviceGray/BitsPerComponent 8", alpha)} 0 R";
        else if (packed.Length > 200_000)
        {
            // A photo that does not compress without loss is stored the way photos are.
            var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
            encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bitmap, PixelFormats.Bgr24, null, 0)));
            using var jpeg = new MemoryStream();
            encoder.Save(jpeg);
            if (jpeg.Length < packed.Length / 3) return _file.WriteStream(entries, jpeg.ToArray(), filter: "DCTDecode");
        }
        return _file.WriteStream(entries, packed, filter: "FlateDecode");
    }

    // ---- Text --------------------------------------------------------------------------------------------------

    private void DrawGlyphs(GlyphRun run, Brush brush, Matrix toPage, Rect clip)
    {
        double size = run.FontRenderingEmSize, width = run.AdvanceWidths.Sum();
        bool isRightToLeft = (run.BidiLevel & 1) != 0;
        var origin = run.BaselineOrigin;
        var bounds = new Rect(isRightToLeft ? origin.X - width : origin.X, origin.Y - size * 0.75, Math.Max(width, 0.1), size * 0.8);
        if (run.GlyphIndices.Count == 0 || !IsVisible(bounds, toPage, clip)) return;
        if (brush is not SolidColorBrush solid)
        {
            DrawAsPicture(new GlyphRunDrawing(brush, run), run.ComputeInkBoundingBox() is { IsEmpty: false } ink ? Rect.Offset(ink, origin.X, origin.Y) : bounds, toPage);
            return;
        }
        var face = run.GlyphTypeface;
        var key = (face.FontUri, (int)face.StyleSimulations);
        if (!_fonts.TryGetValue(key, out var font)) font = _fonts[key] = new PdfFont(face, _fonts.Count);
        SetColor(solid.Color, solid.Opacity, isStroke: false);
        bool isBold = face.StyleSimulations.HasFlag(StyleSimulations.BoldSimulation);
        double slant = face.StyleSimulations.HasFlag(StyleSimulations.ItalicSimulation) ? 0.34 : 0;
        _out.Append("BT\n");
        if (isBold)
        {
            SetColor(solid.Color, solid.Opacity, isStroke: true);
            _out.Append($"2 Tr {N(size / 40)} w 1 j\n");
        }
        else _out.Append("0 Tr\n");

        string current = "";
        double x = origin.X, pen = double.NaN, penY = 0;
        bool isOpen = false;
        for (int i = 0; i < run.GlyphIndices.Count; i++)
        {
            ushort glyph = run.GlyphIndices[i];
            double advance = run.AdvanceWidths[i];
            if (isRightToLeft) x -= advance;
            var offset = run.GlyphOffsets is { Count: > 0 } offsets ? offsets[i] : default;
            double left = x + (isRightToLeft ? -offset.X : offset.X), top = origin.Y - offset.Y;
            var (name, code) = font.Use(glyph, TextOf(run, i));
            if (name != current || double.IsNaN(pen) || Math.Abs(top - penY) > 0.001 || Math.Abs(left - pen) > size * 4)
            {
                if (isOpen) _out.Append(">]TJ\n");
                if (name != current) _out.Append($"/{name} 1 Tf\n");
                _out.Append($"{N(size)} 0 {N(slant * size)} {N(-size)} {N(left)} {N(top)} Tm\n[<");
                (current, isOpen, pen, penY) = (name, true, left, top);
            }
            else if (Math.Abs(left - pen) > size * 0.0005) _out.Append($">{N((pen - left) / size * 1000)}<");
            _out.Append(code);
            pen = left + font.WidthOf(glyph) * size;
            if (!isRightToLeft) x += advance;
        }
        if (isOpen) _out.Append(">]TJ\n");
        _out.Append("ET\n");
    }

    /// <summary>The characters a glyph stands for. The first glyph of a group gets all of them.</summary>
    private static string TextOf(GlyphRun run, int glyph)
    {
        if (run.Characters is not { Count: > 0 } characters) return "";
        if (run.ClusterMap is not { Count: > 0 } clusters) return glyph < characters.Count ? characters[glyph].ToString() : "";
        // Clusters grow with the text, so the search can start at the glyph itself in the usual case of one glyph per character.
        int first = -1;
        for (int i = 0; i < clusters.Count; i++)
        {
            if (clusters[i] == glyph)
            {
                first = i;
                break;
            }
            if (clusters[i] > glyph) break;
        }
        if (first < 0) return "";
        int end = first + 1;
        while (end < clusters.Count && clusters[end] == glyph) end++;
        return string.Concat(characters.Skip(first).Take(end - first));
    }

    /// <summary>One face with the glyphs that were used of it.</summary>
    private sealed class PdfFont(GlyphTypeface face, int number)
    {
        private readonly Dictionary<ushort, string> _used = [];
        private readonly List<ushort> _order = [];
        private readonly Dictionary<ushort, int> _codes = [];
        private readonly byte[]? _data = Read(face);

        private static byte[]? Read(GlyphTypeface face)
        {
            // Fonts whose license forbids embedding, and those without TrueType outlines, are stored as drawings of their glyphs.
            if (face.EmbeddingRights is FontEmbeddingRight.RestrictedLicense) return null;
            try
            {
                using var stream = face.GetFontStream();
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                byte[] data = copy.ToArray();
                return TrueTypeSubset.Create(data, FaceOf(face), [0]) is null ? null : data;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
        }

        private static int FaceOf(GlyphTypeface face) => int.TryParse(face.FontUri.Fragment.TrimStart('#'), CultureInfo.InvariantCulture, out int index) ? index : 0;

        public double WidthOf(ushort glyph) => face.AdvanceWidths.TryGetValue(glyph, out double width) ? width : 0;

        public (string Name, string Code) Use(ushort glyph, string text)
        {
            if (!_used.TryGetValue(glyph, out string? known) || known.Length == 0) _used[glyph] = text;
            if (_data is not null) return ($"F{number}", glyph.ToString("X4", CultureInfo.InvariantCulture));
            if (!_codes.TryGetValue(glyph, out int code))
            {
                code = _codes[glyph] = _order.Count;
                _order.Add(glyph);
            }
            return ($"F{number}x{code / 256}", (code % 256).ToString("X2", CultureInfo.InvariantCulture));
        }

        public IEnumerable<(string Name, int Id)> Write(PdfFile file)
        {
            if (_data is null)
            {
                for (int part = 0; part * 256 < _order.Count; part++) yield return ($"F{number}x{part}", WriteDrawn(file, _order.GetRange(part * 256, Math.Min(256, _order.Count - part * 256))));
                yield break;
            }
            byte[] subset = TrueTypeSubset.Create(_data, FaceOf(face), _used.Keys)!;
            int data = file.WriteStream($"/Length1 {subset.Length}", subset);
            string name = $"MTREVI+{new string([.. face.FamilyNames.Values.First().Where(char.IsAsciiLetterOrDigit)])}{number}";
            int descriptor = file.Write($"<</Type/FontDescriptor/FontName/{name}/Flags 4/FontBBox[-1000 -1000 2000 2000]/ItalicAngle 0/Ascent {N(face.Baseline * 1000)}/Descent {N((face.Baseline - face.Height) * 1000)}/CapHeight {N(face.CapsHeight * 1000)}/StemV 80/FontFile2 {data} 0 R>>");
            string widths = string.Concat(_used.Keys.Order().Select(g => $"{g}[{N(WidthOf(g) * 1000)}]"));
            int inner = file.Write($"<</Type/Font/Subtype/CIDFontType2/BaseFont/{name}/CIDSystemInfo<</Registry(Adobe)/Ordering(Identity)/Supplement 0>>/FontDescriptor {descriptor} 0 R/CIDToGIDMap/Identity/DW 1000/W[{widths}]>>");
            int unicode = file.WriteStream("", PdfFile.ToUnicode(_used.Where(static g => g.Value.Length > 0)));
            yield return ($"F{number}", file.Write($"<</Type/Font/Subtype/Type0/BaseFont/{name}/Encoding/Identity-H/DescendantFonts[{inner} 0 R]/ToUnicode {unicode} 0 R>>"));
        }

        private int WriteDrawn(PdfFile file, List<ushort> glyphs)
        {
            var procedures = new StringBuilder();
            var pen = new PdfWriter(Stream.Null);
            for (int i = 0; i < glyphs.Count; i++)
            {
                var outline = face.GetGlyphOutline(glyphs[i], 1000, 1000);
                var box = outline.Bounds;
                pen._out.Clear();
                pen._out.Append(box.IsEmpty ? $"{N(WidthOf(glyphs[i]) * 1000)} 0 0 0 0 0 d1\n" : $"{N(WidthOf(glyphs[i]) * 1000)} 0 {N(box.Left)} {N(-box.Bottom)} {N(box.Right)} {N(-box.Top)} d1\n1 0 0 -1 0 0 cm\n");
                var path = ToPath(outline);
                if (!box.IsEmpty && pen.AppendPath(path, onlyFilled: true)) pen._out.Append(path.FillRule == FillRule.EvenOdd ? "f*\n" : "f\n");
                procedures.Append($"/g{i} {file.WriteStream("", Encoding.Latin1.GetBytes(pen._out.ToString()))} 0 R");
            }
            int unicode = file.WriteStream("", PdfFile.ToUnicode(glyphs.Select((g, i) => KeyValuePair.Create((ushort)i, _used[g])).Where(static g => g.Value.Length > 0), digits: 2));
            string names = string.Concat(glyphs.Select(static (_, i) => $"/g{i}")), widths = string.Join(' ', glyphs.Select(g => N(WidthOf(g) * 1000)));
            return file.Write($"<</Type/Font/Subtype/Type3/FontBBox[0 0 0 0]/FontMatrix[0.001 0 0 0.001 0 0]/CharProcs<<{procedures}>>/Encoding<</Type/Encoding/Differences[0{names}]>>/FirstChar 0/LastChar {glyphs.Count - 1}/Widths[{widths}]/Resources<<>>/ToUnicode {unicode} 0 R>>");
        }
    }
}
