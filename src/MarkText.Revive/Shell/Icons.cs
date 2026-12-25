namespace MarkText.Revive.Shell;

/// <summary>Line icons on a grid of 24 units, drawn in the color of the text around them.</summary>
internal sealed class Icon : FrameworkElement
{
    private static readonly Dictionary<string, Geometry> s_cache = [];

    private static readonly Dictionary<string, string> s_data = new()
    {
        ["menu"] = "M4,7 H20 M4,12 H20 M4,17 H20",
        ["minimize"] = "M5,12 H19", ["maximize"] = "M6,6 H18 V18 H6 Z", ["restore"] = "M6,9 H15 V18 H6 Z M9,9 V6 H18 V15 H15", ["close"] = "M6,6 L18,18 M18,6 L6,18",
        ["pin"] = "M15.18,3.868 L20.13,8.818 M16.24,4.929 L12.35,8.818 L7.05,9.879 L14.12,16.95 L15.18,11.65 L19.07,7.757 M10.59,13.41 L5.99,18.01", ["pinned"] = "M8.5,4 H15.5 M10,4 V9.5 L7,14 H17 L14,9.5 V4 M12,14 V20.5",
        ["file"] = "M6,3 H14 L19,8 V21 H6 Z M14,3 V8 H19", ["folder"] = "M3,6 H10 L12,8 H21 V19 H3 Z", ["folder-open"] = "M3,19 V6 H10 L12,8 H19 V11 M3,19 L6,11 H22 L19,19 Z",
        ["folder-add"] = "M3,6 H10 L12,8 H21 V19 H3 Z M12,10.5 V16.5 M9,13.5 H15", ["file-add"] = "M6,3 H14 L19,8 V21 H6 Z M14,3 V8 H19 M12.5,11 V17 M9.5,14 H15.5",
        ["search"] = "M10.5,4 A6.5,6.5 0 1 1 10.49,4 Z M15.3,15.3 L20,20", ["settings"] = "M4,7 H10 M14,7 H20 M4,17 H6 M10,17 H20 M12,5 A2,2 0 1 1 11.99,5 Z M8,15 A2,2 0 1 1 7.99,15 Z",
        ["list"] = "M8,6 H20 M8,12 H20 M8,18 H20 M4,6 H4.5 M4,12 H4.5 M4,18 H4.5", ["toc"] = "M4,6 H20 M8,12 H20 M12,18 H20",
        ["plus"] = "M12,5 V19 M5,12 H19", ["chevron-right"] = "M9,6 L15,12 L9,18", ["chevron-down"] = "M6,9 L12,15 L18,9", ["chevron-up"] = "M6,15 L12,9 L18,15",
        ["arrow-up"] = "M12,19 V5 M6,11 L12,5 L18,11", ["arrow-down"] = "M12,5 V19 M6,13 L12,19 L18,13", ["arrow-left"] = "M19,12 H5 M11,6 L5,12 L11,18", ["arrow-right"] = "M5,12 H19 M13,6 L19,12 L13,18",
        ["lock"] = "M6,11 H18 V20 H6 Z M8.5,11 V8 A3.5,3.5 0 0 1 15.5,8 V11", ["unlock"] = "M6,11 H18 V20 H6 Z M8.5,11 V8 A3.5,3.5 0 0 1 15.2,6.8", ["eye"] = "M2,12 C6,5 18,5 22,12 C18,19 6,19 2,12 Z M12,9 A3,3 0 1 1 11.99,9 Z",
        ["case"] = "M3,18 L7.5,6 L12,18 M4.5,14 H10.5 M17.5,11.5 A3.25,3.25 0 1 1 17.49,11.5 Z M20.8,11.5 V18", ["word"] = "M7,10 A3,3 0 1 1 6.99,10 Z M10,8 V16 M14,6 V16 M17,10 A3,3 0 1 1 16.99,10 Z M3,19 V20.5 H21 V19",
        ["regex"] = "M15,4 V13 M11.1,6.2 L18.9,10.8 M18.9,6.2 L11.1,10.8 M5,16 H8 V19 H5 Z",
        ["replace"] = "M4,6 H14 M4,12 H9 M13,13 H20 M17,10 L20,13 L17,16 M4,18 H9", ["replace-all"] = "M4,5 H12 M4,9 H12 M4,15 H9 M13,15 H20 M17,12 L20,15 L17,18 M4,19 H9",
        ["copy"] = "M9,9 H20 V20 H9 Z M5,15 H4 V4 H15 V5", ["check"] = "M5,12.5 L10,17.5 L19,7", ["trash"] = "M4,7 H20 M9,7 V4 H15 V7 M6,7 L7,20 H17 L18,7 M10,11 V16 M14,11 V16", ["edit"] = "M4,20 L5,15.5 L16,4.5 L19.5,8 L8.5,19 Z M13.5,7 L17,10.5",
        ["paragraph"] = "M10,20 V4 H18 M14,4 V20 M10,12 H9 A4,4 0 0 1 9,4 H10", ["quote"] = "M5,5 V19 M9,7 H20 M9,12 H20 M9,17 H16", ["rule"] = "M4,12 H20 M7,6 H17 M7,18 H17",
        ["code"] = "M8,7 L3,12 L8,17 M16,7 L21,12 L16,17 M13.5,5 L10.5,19", ["math"] = "M17,5 H7 L13,12 L7,19 H17", ["html"] = "M8,8 L4,12 L8,16 M16,8 L20,12 L16,16", ["diagram"] = "M4,4 H10 V9 H4 Z M14,15 H20 V20 H14 Z M7,9 V17.5 H14",
        ["table"] = "M4,5 H20 V19 H4 Z M4,10 H20 M4,14.5 H20 M10,5 V19", ["bullet-list"] = "M9,6 H20 M9,12 H20 M9,18 H20 M4.5,5 A1,1 0 1 1 4.49,5 Z M4.5,11 A1,1 0 1 1 4.49,11 Z M4.5,17 A1,1 0 1 1 4.49,17 Z",
        ["order-list"] = "M10,6 H20 M10,12 H20 M10,18 H20 M4,4.5 L5.5,4 V8 M4,11 H6.5 L4,14 H6.5 M4,16.5 H6.5 L5,18 A1,1 0 0 1 4,20", ["task-list"] = "M4,5 H9 V10 H4 Z M4,14 H9 V19 H4 Z M13,7.5 H20 M13,16.5 H20 M5.3,16.5 L6.3,17.5 L8,15.5",
        ["front-matter"] = "M4,5 H20 M4,9 H14 M4,13 H17 M4,17 H20", ["bold"] = "M8,5 H13 A3.5,3.5 0 0 1 13,12 H8 Z M8,12 H14 A3.5,3.5 0 0 1 14,19 H8 Z", ["italic"] = "M10,5 H17 M7,19 H14 M14,5 L10,19",
        ["underline"] = "M7,4 V11 A5,5 0 0 0 17,11 V4 M5,20 H19", ["strike"] = "M4,12 H20 M17,7.5 A4.5,3.5 0 0 0 12.5,5 H11.5 A4,3.5 0 0 0 7.5,8.5 M7,16 A4.5,3.5 0 0 0 11.5,19 H12.5 A4.2,3.5 0 0 0 16.7,15.5",
        ["highlight"] = "M5,20 H19 M8,16 L7,13 L15,5 L18.5,8.5 L10.5,16.5 Z", ["link"] = "M10,14 A4,4 0 0 0 15.7,14 L19,10.7 A4,4 0 0 0 13.3,5 L12,6.3 M14,10 A4,4 0 0 0 8.3,10 L5,13.3 A4,4 0 0 0 10.7,19 L12,17.7", ["unlink"] = "M15,14.7 L19,10.7 A4,4 0 0 0 13.3,5 L12,6.3 M9,9.3 L5,13.3 A4,4 0 0 0 10.7,19 L12,17.7 M4,4 L20,20",
        ["image"] = "M4,5 H20 V19 H4 Z M4,16 L9,11 L13,15 L15.5,12.5 L20,17 M15.5,8 A1,1 0 1 1 15.49,8 Z", ["clear"] = "M7,5 H18 M12,5 L10,13 M5,20 H11 M14,14 L20,20 M20,14 L14,20",
        ["superscript"] = "M4,8 L12,19 M12,8 L4,19 M16,6 A2,2 0 1 1 19.5,7.2 L16,11 H20", ["subscript"] = "M4,5 L12,16 M12,5 L4,16 M16,15 A2,2 0 1 1 19.5,16.2 L16,20 H20",
        ["align-left"] = "M4,6 H20 M4,10 H14 M4,14 H20 M4,18 H14", ["align-center"] = "M4,6 H20 M7,10 H17 M4,14 H20 M7,18 H17", ["align-right"] = "M4,6 H20 M10,10 H20 M4,14 H20 M10,18 H20",
        ["duplicate"] = "M8,8 H20 V20 H8 Z M4,16 V4 H16 M14,11 V17 M11,14 H17", ["drag"] = "M9,5.5 H9.5 M14.5,5.5 H15 M9,12 H9.5 M14.5,12 H15 M9,18.5 H9.5 M14.5,18.5 H15", ["external"] = "M13,4 H20 V11 M20,4 L11,13 M18,14 V20 H4 V6 H10",
        ["warning"] = "M12,4 L21,19 H3 Z M12,10 V14 M12,16.4 V16.6", ["info"] = "M12,4 A8,8 0 1 1 11.99,4 Z M12,11 V16 M12,8 V8.2", ["zoom-in"] = "M10.5,4 A6.5,6.5 0 1 1 10.49,4 Z M15.3,15.3 L20,20 M10.5,7.5 V13.5 M7.5,10.5 H13.5", ["zoom-out"] = "M10.5,4 A6.5,6.5 0 1 1 10.49,4 Z M15.3,15.3 L20,20 M7.5,10.5 H13.5",
        ["fit"] = "M4,9 V4 H9 M15,4 H20 V9 M20,15 V20 H15 M9,20 H4 V15", ["save"] = "M5,4 H16 L20,8 V20 H5 Z M8,4 V9 H15 V4 M8,20 V14 H16 V20", ["reveal"] = "M4,6 H20 V18 H4 Z M9,6 V18", ["collapse-all"] = "M8,4 L12,8 L16,4 M8,20 L12,16 L16,20 M4,12 H20", ["refresh"] = "M19,12 A7,7 0 1 1 16.5,6.6 M17,3 V7 H13",
        ["row-below"] = "M4,4 H20 V12 H4 Z M12,4 V12 M12,15 V21 M9,18 H15", ["column-right"] = "M4,4 H12 V20 H4 Z M4,12 H12 M15,12 H21 M18,9 V15", ["text-color"] = "M7,16 L12,4 L17,16 M8.8,12 H15.2 M5,20 H19",
        ["h1"] = "M4,5 V19 M12,5 V19 M4,12 H12 M15.8,13.6 L18,12 V19", ["h2"] = "M4,5 V19 M12,5 V19 M4,12 H12 M15.6,14 A2,2 0 0 1 19.6,14 C19.6,15.6 15.6,17.6 15.6,19 H20", ["h3"] = "M4,5 V19 M12,5 V19 M4,12 H12 M15.6,12 H19.6 L17.4,14.8 A2.1,2.1 0 1 1 15.4,17.8", ["h4"] = "M4,5 V19 M12,5 V19 M4,12 H12 M18.8,19 V12 L15.2,17 H20.4", ["h5"] = "M4,5 V19 M12,5 V19 M4,12 H12 M19.6,12 H16.2 L15.8,15 A2.2,2.2 0 1 1 15.4,18", ["h6"] = "M4,5 V19 M12,5 V19 M4,12 H12 M18.8,12 L15.9,15.8 M17.7,14.8 A2.1,2.1 0 1 1 17.69,14.8 Z",
        ["emoji"] = "M12,4 A8,8 0 1 1 11.99,4 Z M8.5,14 A4,4 0 0 0 15.5,14 M9,9.5 V10 M15,9.5 V10", ["alert"] = "M5,5 V19 M9,7 H20 M9,12 H16 M9,17 H18", ["more"] = "M6,12 H6.5 M12,12 H12.5 M18,12 H18.5",
    };

    public Icon(string name, double size = 18)
    {
        Name_ = name;
        Width = Height = size;
        SnapsToDevicePixels = false;
        IsHitTestVisible = false;
    }

    public string Name_
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            InvalidateVisual();
        }
    }

    /// <summary>A fixed color instead of that of the text.</summary>
    public Brush? Color { get; set; }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == System.Windows.Documents.TextElement.ForegroundProperty) InvalidateVisual();
    }

    private static Geometry Of(string name)
    {
        if (s_cache.TryGetValue(name, out var geometry)) return geometry;
        geometry = Geometry.Parse(s_data[name]);
        geometry.Freeze();
        return s_cache[name] = geometry;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double scale = ActualWidth / 24;
        var pen = new Pen(Color ?? System.Windows.Documents.TextElement.GetForeground(this), Math.Max(1.5, 1.2 / scale)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.PushTransform(new ScaleTransform(scale, scale));
        dc.DrawGeometry(null, pen, Of(Name_));
        dc.Pop();
    }
}
