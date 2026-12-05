using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Honest.AppRouter.UI.Controls;

/// <summary>
/// Компактный график двух рядов (входящий/исходящий трафик) без сторонних библиотек.
/// Рисуется напрямую в DrawingContext: предсказуемая производительность и полный контроль вида.
/// </summary>
public sealed class TrafficChart : FrameworkElement
{
    public static readonly DependencyProperty DownValuesProperty = DependencyProperty.Register(
        nameof(DownValues), typeof(IEnumerable<double>), typeof(TrafficChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UpValuesProperty = DependencyProperty.Register(
        nameof(UpValues), typeof(IEnumerable<double>), typeof(TrafficChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(
        nameof(EmptyText), typeof(string), typeof(TrafficChart),
        new FrameworkPropertyMetadata("Нет данных", FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Typeface Face = new(
        new FontFamily("Segoe UI Variable Text, Segoe UI"),
        FontStyles.Normal,
        FontWeights.Normal,
        FontStretches.Normal);

    private static readonly Brush DownBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x00, 0xD9, 0xFF)));
    private static readonly Brush UpBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0x36, 0xAD)));
    private static readonly Brush GridBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush MutedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x7C, 0x76, 0x94)));

    public IEnumerable<double>? DownValues
    {
        get => (IEnumerable<double>?)GetValue(DownValuesProperty);
        set => SetValue(DownValuesProperty, value);
    }

    public IEnumerable<double>? UpValues
    {
        get => (IEnumerable<double>?)GetValue(UpValuesProperty);
        set => SetValue(UpValuesProperty, value);
    }

    public string EmptyText
    {
        get => (string)GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;

        if (width < 20 || height < 20)
        {
            return;
        }

        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        for (var i = 0; i <= 4; i++)
        {
            var y = Math.Round(height * i / 4.0) + 0.5;
            dc.DrawLine(new Pen(GridBrush, 1), new Point(0, y), new Point(width, y));
        }

        var down = DownValues?.ToArray() ?? Array.Empty<double>();
        var up = UpValues?.ToArray() ?? Array.Empty<double>();

        if (down.Length < 2 && up.Length < 2)
        {
            var text = new FormattedText(
                EmptyText,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                Face,
                12,
                MutedBrush,
                pixelsPerDip);

            dc.DrawText(text, new Point((width - text.Width) / 2, (height - text.Height) / 2));
            return;
        }

        var max = Math.Max(down.DefaultIfEmpty(0).Max(), up.DefaultIfEmpty(0).Max());
        if (max <= 0)
        {
            max = 1;
        }

        DrawSeries(dc, down, max, width, height, DownBrush, fill: true);
        DrawSeries(dc, up, max, width, height, UpBrush, fill: false);
    }

    private static void DrawSeries(
        DrawingContext dc,
        double[] values,
        double max,
        double width,
        double height,
        Brush brush,
        bool fill)
    {
        if (values.Length < 2)
        {
            return;
        }

        var bottom = height - 2;

        if (fill)
        {
            var area = new StreamGeometry();
            using (var context = area.Open())
            {
                context.BeginFigure(new Point(0, bottom), true, true);
                AppendPoints(context, values, max, width, height, startIndex: 0);
                context.LineTo(new Point(width, bottom), true, false);
            }

            area.Freeze();

            var fillBrush = new LinearGradientBrush(
                Color.FromArgb(0x46, 0x00, 0xD9, 0xFF),
                Color.FromArgb(0x00, 0x00, 0xD9, 0xFF),
                new Point(0, 0),
                new Point(0, 1));
            fillBrush.Freeze();
            dc.DrawGeometry(fillBrush, null, area);
        }

        var line = new StreamGeometry();
        using (var context = line.Open())
        {
            var step = width / (values.Length - 1);
            var firstY = bottom - Math.Clamp(values[0] / max, 0, 1) * (height - 10);
            context.BeginFigure(new Point(0, firstY), false, false);

            for (var i = 1; i < values.Length; i++)
            {
                var y = bottom - Math.Clamp(values[i] / max, 0, 1) * (height - 10);
                context.LineTo(new Point(i * step, y), true, false);
            }
        }

        line.Freeze();

        var pen = new Pen(brush, 1.8)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();

        dc.DrawGeometry(null, pen, line);
    }

    private static void AppendPoints(
        StreamGeometryContext context,
        double[] values,
        double max,
        double width,
        double height,
        int startIndex)
    {
        var step = width / (values.Length - 1);
        var bottom = height - 2;

        for (var i = startIndex; i < values.Length; i++)
        {
            var y = bottom - Math.Clamp(values[i] / max, 0, 1) * (height - 10);
            context.LineTo(new Point(i * step, y), true, false);
        }
    }
}
