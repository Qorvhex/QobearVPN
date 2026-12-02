using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using QobearVPN.Core.Models;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using MediaPoint = System.Windows.Point;
using MediaBrushes = System.Windows.Media.Brushes;

namespace QobearVPN.App.Controls;

public sealed class DotMatrixConnectDial : FrameworkElement
{
    public static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
        nameof(Phase), typeof(ConnectionPhase), typeof(DotMatrixConnectDial),
        new FrameworkPropertyMetadata(ConnectionPhase.Disconnected, FrameworkPropertyMetadataOptions.AffectsRender, OnAnimStateChanged));

    public static readonly DependencyProperty RxSpeedBpsProperty = DependencyProperty.Register(
        nameof(RxSpeedBps), typeof(long), typeof(DotMatrixConnectDial),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TxSpeedBpsProperty = DependencyProperty.Register(
        nameof(TxSpeedBps), typeof(long), typeof(DotMatrixConnectDial),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsDarkThemeProperty = DependencyProperty.Register(
        nameof(IsDarkTheme), typeof(bool), typeof(DotMatrixConnectDial),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ClickCommandProperty = DependencyProperty.Register(
        nameof(ClickCommand), typeof(ICommand), typeof(DotMatrixConnectDial));

    public ConnectionPhase Phase
    {
        get => (ConnectionPhase)GetValue(PhaseProperty);
        set => SetValue(PhaseProperty, value);
    }

    public long RxSpeedBps
    {
        get => (long)GetValue(RxSpeedBpsProperty);
        set => SetValue(RxSpeedBpsProperty, value);
    }

    public long TxSpeedBps
    {
        get => (long)GetValue(TxSpeedBpsProperty);
        set => SetValue(TxSpeedBpsProperty, value);
    }

    public bool IsDarkTheme
    {
        get => (bool)GetValue(IsDarkThemeProperty);
        set => SetValue(IsDarkThemeProperty, value);
    }

    public ICommand? ClickCommand
    {
        get => (ICommand?)GetValue(ClickCommandProperty);
        set => SetValue(ClickCommandProperty, value);
    }

    private static readonly Typeface TagTypeface = new(
        new System.Windows.Media.FontFamily(new Uri("pack://application:,,,/Fonts/#DotGothic16"), "DotGothic16"),
        FontStyles.Normal,
        FontWeights.Normal,
        FontStretches.Normal);

    private static readonly Dictionary<uint, SolidColorBrush> FrozenBrushCache = new();
    private static readonly Dictionary<(uint ColorKey, int WidthTenths), MediaPen> FrozenPenCache = new();

    private static int _suspendAnimationsCount;

    public static void SetResizeSuspended(bool suspended)
    {
        if (suspended) Interlocked.Increment(ref _suspendAnimationsCount);
        else
        {
            int v = Interlocked.Decrement(ref _suspendAnimationsCount);
            if (v < 0) Interlocked.Exchange(ref _suspendAnimationsCount, 0);
        }
    }

    private double _radarAngle;
    private double _breathePhase;
    private long _lastTick;
    private long _lastRenderTick;
    private bool _pressed;
    private bool _hovered;
    private bool _renderingHooked;

    private string? _cachedTagText;
    private bool _cachedTagDark;
    private double _cachedTagDpi;
    private FormattedText? _cachedTagFormatted;

    public DotMatrixConnectDial()
    {
        FlowDirection = System.Windows.FlowDirection.LeftToRight;
        Width = 236;
        Height = 236;
        Cursor = System.Windows.Input.Cursors.Hand;
        Focusable = true;
        Loaded += (_, _) => UpdateRenderingSubscription();
        Unloaded += (_, _) => UnhookRendering();
        IsVisibleChanged += (_, _) => UpdateRenderingSubscription();
    }

    private static void OnAnimStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is DotMatrixConnectDial dial)
        {
            dial.UpdateRenderingSubscription();
            dial.InvalidateVisual();
        }
    }

    private void UpdateRenderingSubscription()
    {
        bool allowAnim = SystemParameters.ClientAreaAnimation;
        bool shouldAnimate = IsLoaded && IsVisible && allowAnim;
        if (shouldAnimate && !_renderingHooked)
        {
            long now = Environment.TickCount64;
            _lastTick = now;
            _lastRenderTick = 0;
            CompositionTarget.Rendering += OnCompositionRendering;
            _renderingHooked = true;
        }
        else if (!shouldAnimate && _renderingHooked)
        {
            UnhookRendering();
        }
    }

    private void UnhookRendering()
    {
        if (_renderingHooked)
        {
            CompositionTarget.Rendering -= OnCompositionRendering;
            _renderingHooked = false;
        }
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (!IsVisible || Volatile.Read(ref _suspendAnimationsCount) > 0) return;

        long now = Environment.TickCount64;
        long minIntervalMs = Phase is ConnectionPhase.Connecting or ConnectionPhase.Reconnecting or ConnectionPhase.Connected
            ? 33L
            : 66L;
        if (now - _lastRenderTick < minIntervalMs) return;
        _lastRenderTick = now;

        double dt = Math.Clamp((now - _lastTick) / 1000.0, 0.0, 0.1);
        _lastTick = now;

        _radarAngle = (_radarAngle + dt * 165.0) % 360.0;
        _breathePhase = (_breathePhase + dt * 2.2) % (Math.PI * 2.0);
        InvalidateVisual();
    }

    protected override void OnMouseEnter(System.Windows.Input.MouseEventArgs e)
    {
        _hovered = true;
        InvalidateVisual();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        _hovered = false;
        _pressed = false;
        InvalidateVisual();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _pressed = true;
        CaptureMouse();
        InvalidateVisual();
        base.OnMouseLeftButtonDown(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        bool fire = _pressed && _hovered;
        _pressed = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
        if (fire && ClickCommand?.CanExecute(null) == true)
            ClickCommand.Execute(null);
        base.OnMouseLeftButtonUp(e);
    }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space)
        {
            if (ClickCommand?.CanExecute(null) == true)
                ClickCommand.Execute(null);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        bool dark = IsDarkTheme;
        var cardBg = dark ? MediaColor.FromRgb(0x0E, 0x0E, 0x10) : MediaColor.FromRgb(0xFF, 0xFF, 0xFF);
        var hairline = dark ? MediaColor.FromRgb(0x27, 0x27, 0x2B) : MediaColor.FromRgb(0xE2, 0xE2, 0xE6);
        var red = dark ? MediaColor.FromRgb(0xD7, 0x19, 0x21) : MediaColor.FromRgb(0xC8, 0x14, 0x1C);
        var green = dark ? MediaColor.FromRgb(0x22, 0xC5, 0x5E) : MediaColor.FromRgb(0x16, 0xA3, 0x4A);
        var amber = dark ? MediaColor.FromRgb(0xF5, 0x9E, 0x0B) : MediaColor.FromRgb(0xD9, 0x77, 0x06);
        var dotInactive = dark ? MediaColor.FromRgb(0x2E, 0x2E, 0x34) : MediaColor.FromRgb(0xD4, 0xD4, 0xD8);
        var dotActive = dark ? MediaColor.FromRgb(0xF5, 0xF5, 0xF7) : MediaColor.FromRgb(0x11, 0x11, 0x13);
        var textPrimary = dotActive;
        var textSecondary = dark ? MediaColor.FromRgb(0xA1, 0xA1, 0xAA) : MediaColor.FromRgb(0x52, 0x52, 0x5B);

        var phase = Phase;
        var ringAccent = phase switch
        {
            ConnectionPhase.Connected => green,
            ConnectionPhase.Connecting or ConnectionPhase.Reconnecting => red,
            ConnectionPhase.Disconnecting => amber,
            ConnectionPhase.Error => red,
            _ => _hovered ? red : hairline,
        };

        double scale = _pressed ? 0.95 : (_hovered ? 1.015 : 1.0);
        double cx = w / 2.0;
        double cy = h / 2.0;
        double maxR = (Math.Min(w, h) / 2.0 - 8.0) * scale;
        double breathe = 0.25 + 0.75 * ((Math.Sin(_breathePhase) + 1.0) / 2.0);
        double activityBoost = Math.Min(2_000_000.0, RxSpeedBps + TxSpeedBps) / 2_000_000.0;

        // 5 concentric dot-matrix Glyph rings
        const int rings = 5;
        for (int ring = 1; ring <= rings; ring++)
        {
            double frac = (double)ring / rings;
            double r = maxR * (0.44 + 0.56 * frac);
            int dotCount = 16 + ring * 8;

            for (int i = 0; i < dotCount; i++)
            {
                double angleDeg = (360.0 / dotCount) * i - 90.0;
                double rad = angleDeg * (Math.PI / 180.0);
                double x = cx + Math.Cos(rad) * r;
                double y = cy + Math.Sin(rad) * r;

                MediaColor c;
                double dotRadius;

                switch (phase)
                {
                    case ConnectionPhase.Connecting:
                    case ConnectionPhase.Reconnecting:
                    {
                        double hit = SweepIntensity(angleDeg, _radarAngle, 85.0);
                        c = hit > 0.05
                            ? WithAlpha(red, 0.25 + 0.75 * hit)
                            : WithAlpha(dotInactive, 0.45);
                        dotRadius = 1.8 + hit * 1.6;
                        break;
                    }
                    case ConnectionPhase.Connected:
                    {
                        double wave = (Math.Sin((angleDeg * 3.0 + _radarAngle) * Math.PI / 180.0) + 1.0) / 2.0;
                        double intensity = Math.Clamp(0.35 + 0.45 * wave + 0.20 * activityBoost, 0.25, 1.0);
                        c = ring == rings
                            ? WithAlpha(green, intensity)
                            : WithAlpha(dotActive, 0.12 + 0.28 * wave);
                        dotRadius = 1.8 + (ring == rings ? 1.0 * wave : 0.0);
                        break;
                    }
                    case ConnectionPhase.Error:
                    {
                        c = ring == rings ? WithAlpha(red, 0.85) : WithAlpha(dotInactive, 0.35);
                        dotRadius = 2.0;
                        break;
                    }
                    case ConnectionPhase.Disconnecting:
                    {
                        c = WithAlpha(amber, 0.3 + 0.4 * breathe);
                        dotRadius = 2.0;
                        break;
                    }
                    default:
                    {
                        bool isTopMarker = ring == rings && i == 0;
                        if (isTopMarker)
                        {
                            c = WithAlpha(red, 0.45 + 0.55 * breathe);
                            dotRadius = 3.4;
                        }
                        else
                        {
                            c = WithAlpha(dotInactive, 0.55);
                            dotRadius = 1.8;
                        }
                        break;
                    }
                }

                dc.DrawEllipse(GetFrozenBrush(c), null, new MediaPoint(x, y), dotRadius, dotRadius);
            }
        }

        // Inner tactile core circle
        double coreR = maxR * 0.40;
        dc.DrawEllipse(
            GetFrozenBrush(cardBg),
            GetFrozenPen(ringAccent, 1.8),
            new MediaPoint(cx, cy),
            coreR,
            coreR);

        // Power glyph icon drawn cleanly in vector geometry
        var iconTint = phase switch
        {
            ConnectionPhase.Connected => green,
            ConnectionPhase.Connecting or ConnectionPhase.Reconnecting or ConnectionPhase.Error => red,
            ConnectionPhase.Disconnecting => amber,
            _ => textPrimary,
        };
        var iconPen = GetFrozenPen(iconTint, 2.8, roundedCap: true);
        double pR = 13.0 * scale;
        double pY = cy - 7.0;
        // Open arc from -52 deg to +232 deg (top gap for vertical stem)
        var startPt = new MediaPoint(cx + Math.Cos(-55 * Math.PI / 180.0) * pR, pY + Math.Sin(-55 * Math.PI / 180.0) * pR);
        var endPt = new MediaPoint(cx + Math.Cos(235 * Math.PI / 180.0) * pR, pY + Math.Sin(235 * Math.PI / 180.0) * pR);
        var arcGeo = new StreamGeometry();
        using (var gCtx = arcGeo.Open())
        {
            gCtx.BeginFigure(startPt, false, false);
            gCtx.ArcTo(endPt, new System.Windows.Size(pR, pR), 0, isLargeArc: true, SweepDirection.Clockwise, true, false);
        }
        arcGeo.Freeze();
        dc.DrawGeometry(null, iconPen, arcGeo);
        dc.DrawLine(iconPen, new MediaPoint(cx, pY - pR - 2.0), new MediaPoint(cx, pY - 2.0));

        // DotGothic16 state tag
        var tagText = phase switch
        {
            ConnectionPhase.Connected => "ON",
            ConnectionPhase.Connecting or ConnectionPhase.Reconnecting => "...",
            ConnectionPhase.Disconnecting => "OFF",
            ConnectionPhase.Error => "!",
            _ => "GO",
        };
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_cachedTagFormatted == null ||
            _cachedTagText != tagText ||
            _cachedTagDark != dark ||
            Math.Abs(_cachedTagDpi - dpi) > 0.01)
        {
            _cachedTagText = tagText;
            _cachedTagDark = dark;
            _cachedTagDpi = dpi;
            _cachedTagFormatted = new FormattedText(
                tagText,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Windows.FlowDirection.LeftToRight,
                TagTypeface,
                14,
                GetFrozenBrush(textSecondary),
                dpi);
        }
        dc.DrawText(_cachedTagFormatted, new MediaPoint(cx - _cachedTagFormatted.Width / 2.0, cy + 12.0));
    }

    private static SolidColorBrush GetFrozenBrush(MediaColor c)
    {
        // Quantize alpha slightly so animated brushes reuse a small bounded pool
        byte qa = c.A == 255 ? (byte)255 : (byte)((c.A / 8) * 8);
        uint key = ((uint)qa << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        if (!FrozenBrushCache.TryGetValue(key, out var b))
        {
            if (FrozenBrushCache.Count > 256) FrozenBrushCache.Clear();
            b = new SolidColorBrush(MediaColor.FromArgb(qa, c.R, c.G, c.B));
            b.Freeze();
            FrozenBrushCache[key] = b;
        }
        return b;
    }

    private static MediaPen GetFrozenPen(MediaColor c, double thickness, bool roundedCap = false)
    {
        uint colorKey = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        int wKey = (int)Math.Round(thickness * 10) * (roundedCap ? -1 : 1);
        var key = (colorKey, wKey);
        if (!FrozenPenCache.TryGetValue(key, out var p))
        {
            p = new MediaPen(GetFrozenBrush(c), thickness);
            if (roundedCap)
            {
                p.StartLineCap = PenLineCap.Round;
                p.EndLineCap = PenLineCap.Round;
            }
            p.Freeze();
            FrozenPenCache[key] = p;
        }
        return p;
    }

    private static double SweepIntensity(double dotAngleDeg, double radarAngleDeg, double tailSpanDeg)
    {
        double normDot = ((dotAngleDeg % 360.0) + 360.0) % 360.0;
        double normRadar = ((radarAngleDeg % 360.0) + 360.0) % 360.0;
        double delta = (((normRadar - normDot) % 360.0) + 360.0) % 360.0;
        return Math.Clamp(1.0 - (delta / tailSpanDeg), 0.0, 1.0);
    }

    private static MediaColor WithAlpha(MediaColor c, double alpha) =>
        MediaColor.FromArgb((byte)Math.Clamp(alpha * 255.0, 0, 255), c.R, c.G, c.B);
}
