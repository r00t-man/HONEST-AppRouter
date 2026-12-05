using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Honest.AppRouter.UI.Controls;

/// <summary>Пилюля-статус: точка + текст, цвет по тону.</summary>
public sealed class StatusBadge : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(StatusBadge),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone), typeof(string), typeof(StatusBadge),
        new FrameworkPropertyMetadata("neutral", FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ShowDotProperty = DependencyProperty.Register(
        nameof(ShowDot), typeof(bool), typeof(StatusBadge),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Typeface Face = new(
        new FontFamily("Segoe UI Variable Text, Segoe UI"),
        FontStyles.Normal,
        FontWeights.SemiBold,
        FontStretches.Normal);

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public string Tone
    {
        get => (string)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public bool ShowDot
    {
        get => (bool)GetValue(ShowDotProperty);
        set => SetValue(ShowDotProperty, value);
    }

    private (Color Fore, Color Back) Palette()
    {
        var tone = (Tone ?? "neutral").ToLowerInvariant();

        return tone switch
        {
            "success" or "running" => (Color.FromRgb(0x32, 0xD5, 0x83), Color.FromArgb(0x24, 0x32, 0xD5, 0x83)),
            "error" or "failed" => (Color.FromRgb(0xFF, 0x52, 0x77), Color.FromArgb(0x24, 0xFF, 0x52, 0x77)),
            "warning" or "warn" => (Color.FromRgb(0xFF, 0xAD, 0x19), Color.FromArgb(0x26, 0xFF, 0xAD, 0x19)),
            "info" or "active" => (Color.FromRgb(0x00, 0xD9, 0xFF), Color.FromArgb(0x24, 0x00, 0xD9, 0xFF)),
            "brand" => (Color.FromRgb(0xB8, 0xB4, 0xF4), Color.FromArgb(0x2E, 0x88, 0x73, 0xDA)),
            _ => (Color.FromRgb(0xA9, 0xA2, 0xBC), Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF))
        };
    }

    private FormattedText BuildText(double pixelsPerDip)
    {
        var (fore, _) = Palette();
        return new FormattedText(
            Text ?? string.Empty,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            Face,
            11,
            new SolidColorBrush(fore),
            pixelsPerDip);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var text = BuildText(pixelsPerDip);
        var width = text.Width + (ShowDot ? 26 : 20);
        return new Size(width, 22);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var (fore, back) = Palette();
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var text = BuildText(pixelsPerDip);

        var width = Math.Max(text.Width + (ShowDot ? 26 : 20), 34);
        var rect = new Rect(0, 0, width, 22);
        var radius = 11.0;

        dc.DrawRoundedRectangle(new SolidColorBrush(back), null, rect, radius, radius);

        if (ShowDot)
        {
            dc.DrawEllipse(new SolidColorBrush(fore), null, new Point(10, 11), 3, 3);
        }

        var textOrigin = new Point(ShowDot ? 18 : 10, Math.Max(2, (22 - text.Height) / 2));
        dc.DrawText(text, textOrigin);
    }
}
