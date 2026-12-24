using System.Windows.Controls;
using System.Windows.Media.Imaging;
using MarkText.Revive.Editor;
using Microsoft.Win32;

namespace MarkText.Revive.Shell;

/// <summary>Shows a picture or a diagram over the whole window, to zoom, move, copy and save it.</summary>
internal sealed class MediaViewer : Border
{
    private readonly MainWindow _window;
    private readonly ImageSource _picture;
    private readonly Size _size;
    private readonly string? _svg;
    private readonly MatrixTransform _transform = new();
    private readonly Grid _stage = new() { ClipToBounds = true, Background = Brushes.Transparent };
    private readonly TextBlock _percent = Ui.Text("100%", 12, "floatFontColor");
    private bool _isFitted = true;
    private Point? _drag;

    private MediaViewer(MainWindow window, ImageSource picture, Size size, string? svg)
    {
        (_window, _picture, _size, _svg) = (window, picture, size, svg);
        var services = window.Services;
        Focusable = true;
        FocusVisualStyle = null;
        this.Style(BackgroundProperty, "editorBgColor");
        var image = new Image { Source = picture, Width = size.Width, Height = size.Height, Stretch = Stretch.Fill, RenderTransform = _transform, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        _stage.Children.Add(new Canvas().Add(image));
        _percent.Width = 48;
        _percent.TextAlignment = TextAlignment.Center;
        string Text(string key) => services["editor.mediaViewer." + key];
        var tools = new StackPanel { Orientation = Orientation.Horizontal }.Add(Ui.IconButton("zoom-out", Text("zoomOut"), () => ZoomBy(1 / 1.25)), _percent, Ui.IconButton("zoom-in", Text("zoomIn"), () => ZoomBy(1.25)),
            Ui.IconButton("fit", Text("fit"), Fit), Ui.IconButton("image", Text("actualSize"), () => SetZoom(1, Center)), Ui.IconButton("copy", Text("copyImage"), CopyImage),
            svg is null ? null : Ui.IconButton("save", Text("saveSvg"), () => Save("svg")), Ui.IconButton("save", Text("savePng"), () => Save("png")), Ui.IconButton("close", Text("close"), Close));
        var bar = Ui.Card(tools);
        bar.HorizontalAlignment = HorizontalAlignment.Center;
        bar.VerticalAlignment = VerticalAlignment.Bottom;
        bar.Margin = new Thickness(0, 0, 0, 24);
        Child = new Grid().Add(_stage, bar);
        _stage.SizeChanged += (_, _) =>
        {
            if (_isFitted) Fit();
        };
        _stage.MouseLeftButtonDown += (_, e) =>
        {
            _drag = e.GetPosition(_stage);
            _stage.CaptureMouse();
        };
        _stage.MouseMove += (_, e) =>
        {
            if (_drag is not { } last || e.LeftButton != MouseButtonState.Pressed) return;
            var at = e.GetPosition(_stage);
            var matrix = _transform.Matrix;
            matrix.Translate(at.X - last.X, at.Y - last.Y);
            _transform.Matrix = matrix;
            _drag = at;
            _isFitted = false;
        };
        _stage.MouseLeftButtonUp += (_, _) =>
        {
            _drag = null;
            _stage.ReleaseMouseCapture();
        };
        MouseWheel += (_, e) =>
        {
            e.Handled = true;
            SetZoom(_transform.Matrix.M11 * Math.Pow(1.0015, e.Delta), e.GetPosition(_stage));
        };
        PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            switch (e.Key)
            {
                case Key.Escape: Close(); break;
                case Key.OemPlus or Key.Add: ZoomBy(1.25); break;
                case Key.OemMinus or Key.Subtract: ZoomBy(1 / 1.25); break;
                case Key.D0 or Key.NumPad0: Fit(); break;
                case Key.D1 or Key.NumPad1: SetZoom(1, Center); break;
                case Key.C when Keyboard.Modifiers == ModifierKeys.Control: CopyImage(); break;
                default: e.Handled = false; break;
            }
        };
        System.Windows.Automation.AutomationProperties.SetName(this, Text("title"));
    }

    private Point Center => new(_stage.ActualWidth / 2, _stage.ActualHeight / 2);

    public static void Show(MainWindow window, ImageEntry image)
    {
        if (image is { State: ImageState.Ready, Source: { } source }) Open(new MediaViewer(window, source, image.Size, null));
    }

    public static void Show(MainWindow window, DiagramEntry diagram)
    {
        if (diagram.Drawing is null) return;
        var bounds = new DrawingGroup();
        using (var dc = bounds.Open())
        {
            // The frame keeps the margins of the diagram, which a drawing alone does not have.
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(diagram.Size));
            dc.DrawDrawing(diagram.Drawing);
        }
        var picture = new DrawingImage(bounds);
        picture.Freeze();
        Open(new MediaViewer(window, picture, diagram.Size, diagram.Svg));
    }

    private static void Open(MediaViewer viewer)
    {
        viewer._window.Overlay(viewer);
        viewer.Focus();
    }

    private void Close()
    {
        _window.Overlay(null);
        _window.FocusEditor();
    }

    private void Fit()
    {
        double zoom = Math.Min(1, Math.Min((_stage.ActualWidth - 60) / _size.Width, (_stage.ActualHeight - 130) / _size.Height));
        if (zoom <= 0) return;
        _transform.Matrix = new Matrix(zoom, 0, 0, zoom, (_stage.ActualWidth - _size.Width * zoom) / 2, (_stage.ActualHeight - 60 - _size.Height * zoom) / 2);
        _isFitted = true;
        _percent.Text = $"{zoom:P0}";
    }

    private void ZoomBy(double factor) => SetZoom(_transform.Matrix.M11 * factor, Center);

    private void SetZoom(double zoom, Point center)
    {
        zoom = Math.Clamp(zoom, 0.05, 20);
        var matrix = _transform.Matrix;
        double factor = zoom / matrix.M11;
        matrix.ScaleAt(factor, factor, center.X, center.Y);
        _transform.Matrix = matrix;
        _isFitted = false;
        _percent.Text = $"{zoom:P0}";
    }

    /// <summary>The picture as pixels. Drawings come out at twice their size, on the color of the page.</summary>
    private BitmapSource ToBitmap()
    {
        if (_picture is BitmapSource bitmap) return bitmap;
        double scale = Math.Min(2, Math.Sqrt(60_000_000 / (_size.Width * _size.Height)));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle((Brush)FindResource("editorBgColor"), null, new Rect(_size));
            dc.DrawImage(_picture, new Rect(_size));
        }
        var target = new RenderTargetBitmap(Math.Max(1, (int)(_size.Width * scale)), Math.Max(1, (int)(_size.Height * scale)), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        target.Render(visual);
        return target;
    }

    private void CopyImage()
    {
        try
        {
            Clipboard.SetImage(ToBitmap());
            _window.Notify(_window.Services["editor.mediaViewer.copied"]);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.ExternalException or OutOfMemoryException) { Report("copyFailed", e); }
    }

    private void Save(string format)
    {
        var dialog = new SaveFileDialog { Title = _window.Services["editor.mediaViewer.saveTitle"], Filter = $"{format.ToUpperInvariant()}|*.{format}", FileName = "image." + format, AddExtension = true };
        if (dialog.ShowDialog(_window) != true) return;
        try
        {
            if (format == "svg") File.WriteAllText(dialog.FileName, _svg);
            else File.WriteAllBytes(dialog.FileName, ImageTools.ToPng(ToBitmap()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Report("saveFailed", e); }
    }

    private void Report(string key, Exception error) => _window.Notify(_window.Services["editor.mediaViewer." + key].Replace("{error}", error.Message, StringComparison.Ordinal), isError: true);
}
