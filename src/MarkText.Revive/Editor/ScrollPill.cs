using System.Windows.Media.Animation;

namespace MarkText.Revive.Editor;

/// <summary>The visible part of a scroll bar: a slim bar with round ends that grows while the mouse is near.</summary>
internal sealed class ScrollPill : FrameworkElement
{
    internal const double Slim = 4, Wide = 8, Edge = 4;

    public static readonly DependencyProperty IsWideProperty = DependencyProperty.Register(nameof(IsWide), typeof(bool), typeof(ScrollPill), new PropertyMetadata(false, static (d, _) => ((ScrollPill)d).Resize()));
    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(nameof(Thickness), typeof(double), typeof(ScrollPill), new FrameworkPropertyMetadata(Slim, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(ScrollPill), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool IsWide
    {
        get => (bool)GetValue(IsWideProperty);
        set => SetValue(IsWideProperty, value);
    }

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    private void Resize()
    {
        double wanted = IsWide ? Wide : Slim;
        if (SystemParameters.ClientAreaAnimation && IsVisible)
        {
            // It waits a little before it gets slim again, so that it does not flicker when the mouse just leaves it.
            BeginAnimation(ThicknessProperty, new DoubleAnimation(wanted, TimeSpan.FromMilliseconds(110)) { BeginTime = TimeSpan.FromMilliseconds(IsWide ? 0 : 300) });
            return;
        }
        BeginAnimation(ThicknessProperty, null);
        Thickness = wanted;
    }

    protected override void OnRender(DrawingContext drawingContext) => Draw(drawingContext, new Rect(RenderSize), Thickness, Fill, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>Draws the bar along the right or the lower edge of the space that belongs to it.</summary>
    internal static void Draw(DrawingContext dc, Rect space, double thickness, Brush? brush, double pixelsPerDip)
    {
        thickness = Math.Round(thickness * pixelsPerDip) / pixelsPerDip;
        double edge = Math.Round(Edge * pixelsPerDip) / pixelsPerDip;
        var bar = space.Height >= space.Width
            ? new Rect(space.Right - edge - thickness, space.Top + 2, thickness, Math.Max(thickness, space.Height - 4))
            : new Rect(space.Left + 2, space.Bottom - edge - thickness, Math.Max(thickness, space.Width - 4), thickness);
        dc.DrawRoundedRectangle(brush, null, bar, thickness / 2, thickness / 2);
    }
}
