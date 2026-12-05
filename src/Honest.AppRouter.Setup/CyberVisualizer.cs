using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Honest.AppRouter.Setup;

/// <summary>
/// HONEST Network Visualizer — живая анимированная сцена левой панели.
/// Слои: цифровая карта мира, узлы и пакеты, VPN-тоннель, серверные стойки,
/// график задержки (декоративный, помечен SIM), сетка и HUD.
/// Всё рисуется в OnRender; кадры вызывает таймер окна.
/// </summary>
public sealed class CyberVisualizer : FrameworkElement
{
    private static readonly Color CViolet = Color.FromRgb(0x51, 0x41, 0x9A);
    private static readonly Color CNeonViolet = Color.FromRgb(0xA8, 0x55, 0xF7);
    private static readonly Color CNeonCyan = Color.FromRgb(0x00, 0xD9, 0xFF);
    private static readonly Color CNeonMagenta = Color.FromRgb(0xFF, 0x36, 0xAD);
    private static readonly Color CGold = Color.FromRgb(0xFF, 0xAD, 0x19);
    private static readonly Color CLavender = Color.FromRgb(0xB8, 0xB4, 0xF4);

    private static readonly Brush BgGradient = Freeze(new LinearGradientBrush(
        Color.FromRgb(0x10, 0x10, 0x1F), Color.FromRgb(0x1B, 0x17, 0x3A), new Point(0, 0), new Point(0.35, 1)));

    private static readonly Brush GridBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x24, 0x88, 0x73, 0xDA)));
    private static readonly Brush DotBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x3A, 0x88, 0x73, 0xDA)));
    private static readonly Brush DotBright = Freeze(new SolidColorBrush(Color.FromArgb(0x66, 0xB8, 0xB4, 0xF4)));
    private static readonly Pen GridPen = Freeze(new Pen(GridBrush, 1));
    private static readonly Pen ArcPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x77, 0x51, 0x41, 0x9A)), 1.2));
    private static readonly Pen RingPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x55, 0xA8, 0x55, 0xF7)), 1.1));
    private static readonly Pen CyanPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0xAA, 0x00, 0xD9, 0xFF)), 1.3));
    private static readonly Pen RackPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x66, 0x88, 0x73, 0xDA)), 1));

    private static readonly Typeface Mono = new(new FontFamily("Cascadia Mono, Consolas, Courier New"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface MonoBold = new(new FontFamily("Cascadia Mono, Consolas, Courier New"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private sealed record Node(string Label, double X, double Y, Color Color);

    private static readonly Node[] Nodes =
    {
        new("US", 0.17, 0.36, CNeonCyan),
        new("DE", 0.50, 0.29, CNeonViolet),
        new("NL", 0.47, 0.32, CNeonViolet),
        new("EE", 0.57, 0.24, CNeonMagenta),
        new("SE", 0.55, 0.19, CNeonMagenta),
        new("FI", 0.60, 0.16, CNeonCyan),
        new("GLOBAL", 0.80, 0.60, CGold)
    };

    private static readonly (int From, int To)[] Routes =
    {
        (0, 2), (2, 1), (1, 3), (3, 4), (4, 5), (2, 6), (1, 5), (0, 6)
    };

    // Континенты приблизительно (доли карты): x, y, w, h, плотность
    private static readonly (double X, double Y, double W, double H)[] Continents =
    {
        (0.08, 0.22, 0.20, 0.30),  // Северная Америка
        (0.20, 0.55, 0.09, 0.28),  // Южная Америка
        (0.43, 0.18, 0.10, 0.16),  // Европа
        (0.44, 0.34, 0.11, 0.32),  // Африка
        (0.55, 0.16, 0.30, 0.30),  // Азия
        (0.76, 0.62, 0.12, 0.16)   // Австралия
    };

    private readonly Random _random = new(20261125);
    private double _phase;

    private string _caption = "INITIALIZING";

    /// <summary>Текущий этап установки: prepare | extract | xray | proxybridge | windivert | verify | done.</summary>
    public string Stage { get; set; } = "prepare";

    /// <summary>Общая интенсивность свечения (0..1), растёт по ходу установки.</summary>
    public double Intensity { get; set; } = 0.35;

    public string Caption
    {
        get => _caption;
        set
        {
            _caption = value;
            InvalidateVisual();
        }
    }

    public CyberVisualizer()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
    }

    public void Tick(double seconds, bool reducedMotion)
    {
        _phase += reducedMotion ? seconds * 0.15 : seconds;
        InvalidateVisual();
    }

    private double StageWeight(params string[] stages)
    {
        return Array.IndexOf(stages, Stage) >= 0 ? 1 : 0;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;

        if (w <= 4 || h <= 4)
        {
            return;
        }

        // Raster background asset provides the static scene; only animated layers are drawn here.
        DrawMap(dc, w, h);
        DrawRoutes(dc, w, h);
        DrawTunnel(dc, w, h);
        DrawLatency(dc, w, h);
        DrawHud(dc, w, h);
    }

    private void DrawGrid(DrawingContext dc, double w, double h)
    {
        var horizon = h * 0.62;
        var step = w / 12.0;

        for (var i = 0; i <= 12; i++)
        {
            var x = i * step;
            dc.DrawLine(GridPen, new Point(x, horizon), new Point(w * 0.5 + (x - w * 0.5) * 2.1, h));
        }

        var rows = 7;

        for (var i = 1; i <= rows; i++)
        {
            var t = i / (double)rows;
            var y = horizon + Math.Pow(t, 1.8) * (h - horizon);
            dc.DrawLine(GridPen, new Point(0, y), new Point(w, y));
        }
    }

    private void DrawMap(DrawingContext dc, double w, double h)
    {
        var mapTop = h * 0.30;
        var mapHeight = h * 0.48;
        var mapWidth = w * 0.96;
        var mapLeft = w * 0.02;

        var cols = 54;
        var rowsCount = 26;
        var cellW = mapWidth / cols;
        var cellH = mapHeight / rowsCount;
        var scan = (_phase * 0.35) % 1.0;

        for (var row = 0; row < rowsCount; row++)
        {
            for (var col = 0; col < cols; col++)
            {
                var fx = col / (double)cols;
                var fy = row / (double)rowsCount;

                if (!IsLand(fx, fy))
                {
                    continue;
                }

                var x = mapLeft + col * cellW;
                var y = mapTop + row * cellH;
                var distance = Math.Abs(fy - scan);
                var highlight = distance < 0.06 ? 1 : 0;

                if (highlight > 0)
                {
                    dc.DrawRectangle(DotBright, null, new Rect(x, y, Math.Max(1.1, cellW * 0.55), Math.Max(1.1, cellH * 0.55)));
                }
                else if ((col + row) % 3 == 0)
                {
                    dc.DrawRectangle(DotBrush, null, new Rect(x, y, Math.Max(1, cellW * 0.42), Math.Max(1, cellH * 0.42)));
                }
            }
        }
    }

    private static bool IsLand(double fx, double fy)
    {
        foreach (var (x, y, cw, ch) in Continents)
        {
            if (fx >= x && fx <= x + cw && fy >= y && fy <= y + ch)
            {
                // рваный край: вырезаем углы и случайные точки для «цифрового» вида
                var edgeX = Math.Min(fx - x, x + cw - fx) / cw;
                var edgeY = Math.Min(fy - y, y + ch - fy) / ch;

                if (edgeX < 0.08 && edgeY < 0.10)
                {
                    return false;
                }

                return ((int)(fx * 97) + (int)(fy * 61)) % 11 != 0;
            }
        }

        return false;
    }

    private Point MapPoint(double fx, double fy, double w, double h)
    {
        return new Point(w * 0.02 + w * 0.96 * fx, h * 0.30 + h * 0.48 * fy);
    }

    private void DrawRoutes(DrawingContext dc, double w, double h)
    {
        var active = Math.Max(0.35, Intensity);

        for (var i = 0; i < Routes.Length; i++)
        {
            var (from, to) = Routes[i];
            var a = MapPoint(Nodes[from].X, Nodes[from].Y, w, h);
            var b = MapPoint(Nodes[to].X, Nodes[to].Y, w, h);
            var mid = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2 - Math.Abs(b.X - a.X) * 0.22);

            var geometry = new StreamGeometry();

            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(a, false, false);
                ctx.QuadraticBezierTo(mid, b, true, false);
            }

            geometry.Freeze();

            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(26 * active), 0xFF, 0x36, 0xAD)), 9), geometry);
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(110 * active), 0xFF, 0x00, 0xD4)), 3.4), geometry);
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(210 * active), 0xA8, 0x55, 0xF7)), 1.9), geometry);
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(240 * active), 0xFF, 0xD6, 0xFF)), 0.9), geometry);

            for (var p = 0; p < 3; p++)
            {
                var t0 = ((_phase * 0.20) + p * 0.33 + i * 0.11) % 1.0;

                for (var trail = 5; trail >= 1; trail--)
                {
                    var tt = t0 - trail * 0.012;

                    if (tt < 0)
                    {
                        continue;
                    }

                    var tp = Quadratic(a, mid, b, tt);
                    var fade = (byte)(70 * (1 - trail / 6.0) * active);
                    dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(fade, 0xFF, 0x36, 0xAD)), null, tp, 2.6 - trail * 0.3, 2.6 - trail * 0.3);
                }

                var point = Quadratic(a, mid, b, t0);
                var core = new SolidColorBrush(Color.FromArgb((byte)(255 * active), 0xFF, 0xD6, 0xFF));
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(90 * active), 0xFF, 0x00, 0xD4)), null, point, 5.2, 5.2);
                dc.DrawEllipse(core, null, point, 2.1, 2.1);
            }
        }

        for (var i = 0; i < Nodes.Length; i++)
        {
            var node = Nodes[i];
            var point = MapPoint(node.X, node.Y, w, h);
            var pulse = (_phase * 0.55 + i * 0.17) % 1.0;
            var emphasize = IsEmphasized(node.Label) ? 1.0 : 0.5;

            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(110 * (1 - pulse) * active),
                node.Color.R, node.Color.G, node.Color.B)), 1.1), point, 3 + pulse * 13, 3 + pulse * 13);

            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(70 * emphasize), node.Color.R, node.Color.G, node.Color.B)),
                null, point, 7.5, 7.5);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(245, node.Color.R, node.Color.G, node.Color.B)), null, point, 2.6, 2.6);

            var label = new FormattedText(node.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                Mono, 8.5, new SolidColorBrush(Color.FromArgb((byte)(210 * emphasize), node.Color.R, node.Color.G, node.Color.B)), 1.0);

            dc.DrawText(label, new Point(point.X + 6, point.Y - 11));
        }
    }

    private bool IsEmphasized(string label)
    {
        return Stage switch
        {
            "xray" => label is "DE" or "NL" or "GLOBAL",
            "proxybridge" => label is "NL" or "SE" or "US",
            "windivert" => label is "FI" or "EE",
            "verify" or "done" => true,
            _ => label is "DE" or "NL"
        };
    }

    private void DrawTunnel(DrawingContext dc, double w, double h)
    {
        var weight = StageWeight("xray", "proxybridge", "windivert", "verify", "done");

        if (weight <= 0)
        {
            return;
        }

        var center = new Point(w * 0.5, h * 0.63);

        for (var i = 0; i < 6; i++)
        {
            var t = ((_phase * 0.18) + i * 0.17) % 1.0;
            var radius = 12 + t * w * 0.46;
            var alpha = (byte)(120 * (1 - t) * weight);
            var color = i % 2 == 0 ? CNeonMagenta : CNeonViolet;

            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(alpha / 3), color.R, color.G, color.B)), 5), center, radius, radius * 0.5);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B)), 1.2), center, radius, radius * 0.5);
        }

        for (var i = 4; i >= 1; i--)
        {
            var r = 6 + i * 7;
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(16 * i * weight), 0xFF, 0x36, 0xAD)), null, center, r, r * 0.55);
        }

        for (var i = 0; i < 9; i++)
        {
            var t = ((_phase * 0.42) + i * 0.11) % 1.0;
            var radius = (1 - t) * w * 0.42 + 5;
            var angle = i * 0.7 + _phase * 0.5;
            var point = new Point(center.X + Math.Cos(angle) * radius, center.Y + Math.Sin(angle) * radius * 0.5);
            var alpha = (byte)(220 * t * weight);

            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(alpha / 3), 0xFF, 0xD6, 0xFF)), null, point, 4, 4);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(alpha, 0xFF, 0xD6, 0xFF)), null, point, 1.5, 1.5);
        }
    }

    private void DrawRacks(DrawingContext dc, double w, double h)
    {
        var weight = StageWeight("extract", "xray", "proxybridge", "windivert", "verify", "done");
        var baseY = h * 0.80;
        var rackW = w * 0.11;
        var rackH = h * 0.17;

        for (var r = 0; r < 2; r++)
        {
            var x = w * (0.06 + r * 0.145);
            var rect = new Rect(x, baseY - rackH, rackW, rackH);
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x66, 0x25, 0x23, 0x43)), RackPen, rect);

            for (var unit = 0; unit < 5; unit++)
            {
                var y = rect.Top + 6 + unit * (rackH - 10) / 5;
                dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(0x33, 0x88, 0x73, 0xDA)), 1),
                    new Point(rect.Left + 4, y + 6), new Point(rect.Right - 4, y + 6));

                var blink = 0.5 + 0.5 * Math.Sin(_phase * 3.4 + unit * 1.7 + r);
                var alpha = (byte)((60 + 160 * blink) * Math.Max(0.25, weight));
                var color = unit % 2 == 0 ? CNeonCyan : CGold;

                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B)), null,
                    new Point(rect.Right - 8, y + 2), 1.5, 1.5);
            }
        }
    }

    private void DrawLatency(DrawingContext dc, double w, double h)
    {
        var x0 = w * 0.52;
        var x1 = w * 0.96;
        var yBase = h * 0.905;
        var amp = h * 0.03;
        var points = 26;
        var geometry = new StreamGeometry();

        using (var ctx = geometry.Open())
        {
            for (var i = 0; i < points; i++)
            {
                var t = i / (double)(points - 1);
                var wave = Math.Sin(t * 7 + _phase * 2.2) * 0.6 + Math.Sin(t * 13.5 - _phase * 1.4) * 0.4;
                var point = new Point(x0 + t * (x1 - x0), yBase - Math.Abs(wave) * amp * 1.8);

                if (i == 0)
                {
                    ctx.BeginFigure(point, false, false);
                }
                else
                {
                    ctx.LineTo(point, true, false);
                }
            }
        }

        geometry.Freeze();
        dc.DrawGeometry(null, CyanPen, geometry);
        DrawText(dc, "LATENCY WAVEFORM (SIM)", x0, yBase + 3, 6.5, Color.FromArgb(0x88, 0xAA, 0xA6, 0xC8));
    }

    private void DrawHud(DrawingContext dc, double w, double h)
    {
        var x = w * 0.04;
        var y = h * 0.075;

        DrawText(dc, "HONEST // NETWORK VISUALIZATION", x, y, 7.5, Color.FromArgb(0xCC, 0xB8, 0xB4, 0xF4), bold: true);
        DrawText(dc, "SECURE TUNNEL · TLS 1.3 · REALITY", x, y + 12, 6.5, Color.FromArgb(0x88, 0x88, 0x73, 0xDA));
        DrawText(dc, _caption.ToUpperInvariant(), x, y + 24, 7, Color.FromArgb(0xEE, 0x00, 0xD9, 0xFF), bold: true);

        var bars = 6;
        var barX = w - 0.10 * w;

        for (var i = 0; i < bars; i++)
        {
            var level = 0.35 + 0.65 * Math.Abs(Math.Sin(_phase * 1.9 + i * 0.8));
            var barH = 14 * level;
            var color = i % 2 == 0 ? CNeonViolet : CNeonCyan;
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x99, color.R, color.G, color.B)), null,
                new Rect(barX + i * 6, h * 0.075 + 16 - barH, 3.5, barH));
        }
    }

    private static void DrawText(DrawingContext dc, string text, double x, double y, double size, Color color, bool bold = false)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            bold ? MonoBold : Mono, size, new SolidColorBrush(color), 1.0);
        dc.DrawText(formatted, new Point(x, y));
    }

    private static Point Quadratic(Point a, Point control, Point b, double t)
    {
        var mt = 1 - t;
        return new Point(
            mt * mt * a.X + 2 * mt * t * control.X + t * t * b.X,
            mt * mt * a.Y + 2 * mt * t * control.Y + t * t * b.Y);
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
