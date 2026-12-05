using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Honest.AppRouter.Setup;

/// <summary>
/// Фирменная полоса прогресса: тёмный трек, фиолетовый градиент, светящийся передний край,
/// движущиеся диагональные полосы и блик. Значение — реальный прогресс Inno Setup.
/// </summary>
public sealed class CyberProgressBar : FrameworkElement
{
    private static readonly Brush TrackFill = Freeze(new SolidColorBrush(Color.FromArgb(0xFF, 0x1B, 0x18, 0x38)));
    private static readonly Brush TrackBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x99, 0x51, 0x41, 0x9A)));
    private static readonly Brush FillBrush = Freeze(new LinearGradientBrush(
        Color.FromRgb(0x51, 0x41, 0x9A), Color.FromRgb(0xA8, 0x55, 0xF7), new Point(0, 0), new Point(1, 0)));
    private static readonly Brush StripeBrush;
    private static readonly Typeface MonoBold = new(new FontFamily("Cascadia Mono, Consolas, Courier New"),
        FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private double _value;
    private double _phase;
    private bool _indeterminate;

    static CyberProgressBar()
    {
        var group = new DrawingGroup();
        var stripe = new GeometryDrawing(
            new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)), null,
            new RectangleGeometry(new Rect(0, 0, 7, 24)));
        group.Children.Add(stripe);
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 14, 14),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 14, 14),
            ViewboxUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        StripeBrush = brush;
    }

    public double Value
    {
        get => _value;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);

            if (Math.Abs(clamped - _value) < 0.01)
            {
                return;
            }

            _value = clamped;
            InvalidateVisual();
        }
    }

    public bool IsIndeterminate
    {
        get => _indeterminate;
        set
        {
            _indeterminate = value;
            InvalidateVisual();
        }
    }

    public CyberProgressBar()
    {
        Height = 26;
        IsHitTestVisible = false;
    }

    public void Tick(double seconds)
    {
        _phase += seconds;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;

        if (w <= 4 || h <= 4)
        {
            return;
        }

        var radius = h / 2;
        var track = new Rect(0, 0, w, h);

        dc.DrawRoundedRectangle(TrackFill, new Pen(TrackBorder, 1), track, radius, radius);

        var progressArea = w - 4;
        double filled;

        if (_indeterminate)
        {
            filled = progressArea * 0.32;
        }
        else
        {
            filled = progressArea * (_value / 100.0);
        }

        if (filled > 2)
        {
            var start = _indeterminate
                ? (progressArea - filled) * (0.5 + 0.5 * Math.Sin(_phase * 1.8))
                : 2.0;

            var fillRect = new Rect(start, 2, Math.Max(radius * 2, filled), h - 4);
            var clipRadius = (h - 4) / 2;

            dc.PushClip(new RectangleGeometry(fillRect, clipRadius, clipRadius));
            dc.DrawRoundedRectangle(FillBrush, null, fillRect, clipRadius, clipRadius);

            // диагональные полосы
            var stripeOffset = (_phase * 26) % 14;
            dc.PushTransform(new TranslateTransform(-stripeOffset, 0));
            dc.DrawRectangle(StripeBrush, null, new Rect(fillRect.X, fillRect.Y, fillRect.Width + 14, fillRect.Height));
            dc.Pop();

            // блик у переднего края
            var headX = fillRect.Right;
            var headBrush = new LinearGradientBrush(
                Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF), new Point(0, 0), new Point(1, 0));
            dc.DrawRectangle(headBrush, null, new Rect(Math.Max(fillRect.X, headX - 26), fillRect.Y, 26, fillRect.Height));
            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromArgb(0xEE, 0xFF, 0x36, 0xAD)), null,
                new Rect(Math.Max(fillRect.X, headX - 3), fillRect.Y, 3, fillRect.Height), 1.5, 1.5);

            dc.Pop();
        }

        // процент справа (внутри трека, поверх)
        var text = _indeterminate ? "···" : $"{Math.Round(_value),0}%";
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            MonoBold, 11, new SolidColorBrush(Color.FromArgb(0xFF, 0xF5, 0xF4, 0xFF)), 1.0);

        dc.DrawText(formatted, new Point(w - formatted.Width - 10, (h - formatted.Height) / 2));
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
