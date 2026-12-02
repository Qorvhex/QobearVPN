using System.Windows;
using System.Windows.Media;
using QobearVPN.Core.Models;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using MediaPoint = System.Windows.Point;

namespace QobearVPN.App.Controls;

public sealed class SpeedSparklineControl : FrameworkElement
{
    public SpeedSparklineControl()
    {
        FlowDirection = System.Windows.FlowDirection.LeftToRight;
    }

    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples), typeof(IReadOnlyList<TrafficSample>), typeof(SpeedSparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsDarkThemeProperty = DependencyProperty.Register(
        nameof(IsDarkTheme), typeof(bool), typeof(SpeedSparklineControl),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<TrafficSample>? Samples
    {
        get => (IReadOnlyList<TrafficSample>?)GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public bool IsDarkTheme
    {
        get => (bool)GetValue(IsDarkThemeProperty);
        set => SetValue(IsDarkThemeProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        var green = IsDarkTheme
            ? MediaColor.FromRgb(0x22, 0xC5, 0x5E)
            : MediaColor.FromRgb(0x16, 0xA3, 0x4A);

        var pts = Samples is { Count: >= 2 } s
            ? s
            : new[] { new TrafficSample(0, 0), new TrafficSample(0, 0) };

        double maxVal = Math.Max(1024.0, pts.Max(p => Math.Max(p.RxPerSec, p.TxPerSec)));
        double stepX = w / Math.Max(1, pts.Count - 1);

        var lineGeo = new StreamGeometry();
        var fillGeo = new StreamGeometry();

        using (var lCtx = lineGeo.Open())
        using (var fCtx = fillGeo.Open())
        {
            for (int i = 0; i < pts.Count; i++)
            {
                double x = i * stepX;
                double y = h - (pts[i].RxPerSec / maxVal) * (h - 6.0) - 3.0;

                if (i == 0)
                {
                    lCtx.BeginFigure(new MediaPoint(x, y), false, false);
                    fCtx.BeginFigure(new MediaPoint(x, h), true, true);
                    fCtx.LineTo(new MediaPoint(x, y), true, false);
                }
                else
                {
                    double prevX = (i - 1) * stepX;
                    double prevY = h - (pts[i - 1].RxPerSec / maxVal) * (h - 6.0) - 3.0;
                    double midX = (prevX + x) / 2.0;
                    lCtx.BezierTo(new MediaPoint(midX, prevY), new MediaPoint(midX, y), new MediaPoint(x, y), true, true);
                    fCtx.BezierTo(new MediaPoint(midX, prevY), new MediaPoint(midX, y), new MediaPoint(x, y), true, true);
                }
            }
            fCtx.LineTo(new MediaPoint(w, h), true, false);
        }

        var fillBrush = new LinearGradientBrush(
            MediaColor.FromArgb(64, green.R, green.G, green.B),
            MediaColor.FromArgb(0, green.R, green.G, green.B),
            90.0);
        dc.DrawGeometry(fillBrush, null, fillGeo);

        var strokePen = new MediaPen(new SolidColorBrush(green), 2.0)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        dc.DrawGeometry(null, strokePen, lineGeo);
    }
}
