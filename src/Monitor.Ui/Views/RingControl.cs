using System.Windows;
using System.Windows.Media;

namespace LMonitor.Ui.Views;

/// <summary>自绘圆环（弧线 + 底环），用于 ring 型指标与悬浮球。</summary>
public sealed class RingControl : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(RingControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RingColorProperty = DependencyProperty.Register(
        nameof(RingColor), typeof(Color), typeof(RingControl),
        new FrameworkPropertyMetadata(Color.FromRgb(0x3F, 0xB9, 0x50), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackColorProperty = DependencyProperty.Register(
        nameof(TrackColor), typeof(Color), typeof(RingControl),
        new FrameworkPropertyMetadata(Color.FromRgb(0x30, 0x36, 0x3D), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(RingControl),
        new FrameworkPropertyMetadata(9.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public Color RingColor
    {
        get => (Color)GetValue(RingColorProperty);
        set => SetValue(RingColorProperty, value);
    }

    public Color TrackColor
    {
        get => (Color)GetValue(TrackColorProperty);
        set => SetValue(TrackColorProperty, value);
    }

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        var thickness = Math.Max(1, Math.Min(Thickness, Math.Min(w, h) / 3));
        var radius = Math.Min(w, h) / 2 - thickness / 2 - 1;
        if (radius <= 0) return;
        var center = new Point(w / 2, h / 2);

        var trackPen = new Pen(new SolidColorBrush(TrackColor), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        trackPen.Freeze();
        dc.DrawEllipse(null, trackPen, center, radius, radius);

        var percent = Math.Clamp(Value, 0, 100);
        if (percent <= 0.01) return;
        if (percent >= 99.99)
        {
            var fullPen = new Pen(new SolidColorBrush(RingColor), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            fullPen.Freeze();
            dc.DrawEllipse(null, fullPen, center, radius, radius);
            return;
        }

        var sweep = percent / 100.0 * 360.0;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            var start = PointOnCircle(center, radius, -90);
            var end = PointOnCircle(center, radius, -90 + sweep);
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new Size(radius, radius), 0, sweep > 180, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        var pen = new Pen(new SolidColorBrush(RingColor), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static Point PointOnCircle(Point center, double radius, double angleDegrees)
    {
        var rad = angleDegrees * Math.PI / 180.0;
        return new Point(center.X + radius * Math.Cos(rad), center.Y + radius * Math.Sin(rad));
    }
}
