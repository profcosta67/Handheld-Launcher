using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace HandheldLauncher.App.Views;

/// <summary>0.29: anel de progresso (0–100) desenhado à mão — o Avalonia não traz um circular.</summary>
public sealed class ProgressRing : Control
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<ProgressRing, double>(nameof(Value));
    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<ProgressRing, IBrush?>(nameof(Stroke), Brushes.MediumSlateBlue);
    public static readonly StyledProperty<IBrush?> TrackProperty =
        AvaloniaProperty.Register<ProgressRing, IBrush?>(nameof(Track), new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)));
    public static readonly StyledProperty<double> ThicknessProperty =
        AvaloniaProperty.Register<ProgressRing, double>(nameof(Thickness), 10);

    static ProgressRing()
    {
        AffectsRender<ProgressRing>(ValueProperty, StrokeProperty, TrackProperty, ThicknessProperty);
    }

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public double Thickness { get => GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        var t = Thickness;
        var r = (size - t) / 2;
        if (r <= 0) return;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);

        if (Track is { } track) context.DrawEllipse(null, new Pen(track, t), c, r, r);

        var frac = Math.Clamp(Value / 100.0, 0, 1);
        if (frac <= 0 || Stroke is not { } stroke) return;
        var pen = new Pen(stroke, t, lineCap: PenLineCap.Round);
        if (frac >= 0.999) { context.DrawEllipse(null, pen, c, r, r); return; }

        var start = -Math.PI / 2;            // começa no topo, sentido horário
        var end = start + frac * 2 * Math.PI;
        var p0 = new Point(c.X + r * Math.Cos(start), c.Y + r * Math.Sin(start));
        var p1 = new Point(c.X + r * Math.Cos(end), c.Y + r * Math.Sin(end));
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(p0, false);
            g.ArcTo(p1, new Size(r, r), 0, frac > 0.5, SweepDirection.Clockwise);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
    }
}
