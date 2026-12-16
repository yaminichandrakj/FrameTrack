using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace FrameTrack;

/// <summary>
/// Draws the overlay content from the settings. Used by the overlay window and by the live preview in settings.
/// </summary>
public sealed class OverlayView : ContentControl
{
    private sealed class Cell
    {
        public required MetricValue Cfg;
        public required TextBlock Value;
        public TextBlock? Unit;
        public Path? RingArc;
        public double RingSize;
        public ScaleTransform? BarScale;
        public Border? BarFill;
    }

    private readonly List<Cell> _cells = new();
    private readonly List<Polyline> _graphs = new();
    private readonly Queue<double> _frametimes = new();
    private const int GraphPoints = 40;
    private double _graphWidth, _graphHeight;
    private AppSettings _s = new();
    private IReadOnlyDictionary<string, SensorInfo>? _last;

    public OverlayView()
    {
        Focusable = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
    }

    // ---------- building ----------

    public void Build(AppSettings s)
    {
        _s = s;
        _cells.Clear();
        _graphs.Clear();

        var font = new FontFamily(s.FontFamily);
        var valueBrush = MakeBrush(s.ValueColor, 1);
        var labelBrush = MakeBrush(s.LabelColor, 1);
        var lineHeight = Math.Ceiling(s.ValueFontSize * 1.22);
        var baseline = Math.Round(s.ValueFontSize * 0.96);
        var horizontal = s.Direction == LayoutDirection.Horizontal;
        var pills = s.Style == OverlayStyle.Pills;
        _graphWidth = Math.Round(s.ValueFontSize * 4.5);
        _graphHeight = Math.Round(lineHeight * 0.8);

        TextBlock MakeText(string text, double size, Brush brush, int weight)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontFamily = font,
                FontSize = size,
                Foreground = brush,
                FontWeight = FontWeight.FromOpenTypeWeight(Math.Clamp(weight, 100, 900)),
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                LineHeight = lineHeight,
                VerticalAlignment = VerticalAlignment.Top,
            };
            // Every text block shares one baseline, so a small label sits on the same line as a large number.
            TextBlock.SetBaselineOffset(tb, baseline);
            Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
            return tb;
        }

        double labelColumn = 0;
        if (!horizontal && s.ShowLabels)
            foreach (var g in s.Groups.Where(g => g.Enabled))
                labelColumn = Math.Max(labelColumn, Measure(g.Label, font, s.LabelFontSize, s.LabelFontWeight));

        var groups = s.Groups.Where(g => g.Enabled && g.Values.Any(v => v.Enabled)).ToList();
        var outer = new StackPanel { Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical };

        for (var gi = 0; gi < groups.Count; gi++)
        {
            var g = groups[gi];

            if (gi > 0)
            {
                if (pills)
                {
                    outer.Children.Add(new Border { Width = horizontal ? s.GroupSpacing : 0, Height = horizontal ? 0 : Math.Max(2, s.GroupSpacing / 2) });
                }
                else if (horizontal && s.ShowSeparators)
                {
                    outer.Children.Add(new Border
                    {
                        Width = 1,
                        Height = Math.Round(s.ValueFontSize * 0.8),
                        Background = MakeBrush(s.LabelColor, 0.35),
                        Margin = new Thickness(s.GroupSpacing / 2, 0, s.GroupSpacing / 2, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                }
                else if (horizontal)
                {
                    outer.Children.Add(new Border { Width = s.GroupSpacing });
                }
            }

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = horizontal || gi == 0 || pills ? new Thickness(0) : new Thickness(0, Math.Max(0, s.GroupSpacing / 4), 0, 0),
            };

            if (s.ShowLabels && !string.IsNullOrWhiteSpace(g.Label))
            {
                var label = MakeText(g.Label, s.LabelFontSize, labelBrush, s.LabelFontWeight);
                label.Margin = new Thickness(0, 0, s.LabelSpacing, 0);
                if (labelColumn > 0) label.MinWidth = labelColumn;
                row.Children.Add(label);
            }

            var first = true;
            foreach (var v in g.Values.Where(v => v.Enabled))
            {
                var cellPanel = new StackPanel { Orientation = Orientation.Horizontal };
                var cell = new Cell { Cfg = v, Value = MakeText("–", s.ValueFontSize, valueBrush, s.ValueFontWeight) };

                if (s.Indicator == IndicatorStyle.Ring && v.IndicatorMax > 0)
                {
                    var size = Math.Round(s.ValueFontSize * 0.9);
                    var thickness = Math.Max(1.5, Math.Round(size * 0.16 * 2) / 2);
                    var ring = new Grid
                    {
                        Width = size,
                        Height = size,
                        Margin = new Thickness(0, Math.Max(0, baseline - size + s.ValueFontSize * 0.1), Math.Max(2, s.ValueSpacing * 0.6), 0),
                        VerticalAlignment = VerticalAlignment.Top,
                    };
                    ring.Children.Add(new Ellipse { Stroke = MakeBrush(s.LabelColor, 0.3), StrokeThickness = thickness, Margin = new Thickness(thickness / 2) });
                    var arc = new Path { StrokeThickness = thickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                    ring.Children.Add(arc);
                    cell.RingArc = arc;
                    cell.RingSize = size;
                    cellPanel.Children.Add(ring);
                }

                cell.Value.TextAlignment = TextAlignment.Right;
                cell.Value.MinWidth = Measure(new string('8', Math.Max(1, v.MinChars)), font, s.ValueFontSize, s.ValueFontWeight);
                cellPanel.Children.Add(cell.Value);

                var unitText = v.Format == ValueFormat.DataRate ? "K" : v.Unit;
                if (s.ShowUnits && !string.IsNullOrEmpty(unitText))
                {
                    cell.Unit = MakeText(unitText, s.UnitFontSize, labelBrush, s.LabelFontWeight);
                    cell.Unit.Margin = new Thickness(1, 0, 0, 0);
                    cellPanel.Children.Add(cell.Unit);
                }

                FrameworkElement cellElement = cellPanel;
                if (s.Indicator == IndicatorStyle.Bar && v.IndicatorMax > 0)
                {
                    var stack = new StackPanel();
                    stack.Children.Add(cellPanel);
                    var track = new Grid { Height = Math.Max(2, Math.Round(s.ValueFontSize * 0.16)), Margin = new Thickness(0, 1, 0, 0) };
                    track.Children.Add(new Border { Background = MakeBrush(s.LabelColor, 0.25), CornerRadius = new CornerRadius(2) });
                    var fill = new Border { CornerRadius = new CornerRadius(2), RenderTransformOrigin = new Point(0, 0.5) };
                    cell.BarScale = new ScaleTransform(0, 1);
                    fill.RenderTransform = cell.BarScale;
                    track.Children.Add(fill);
                    cell.BarFill = fill;
                    stack.Children.Add(track);
                    cellElement = stack;
                }

                cellElement.Margin = new Thickness(first ? 0 : s.ValueSpacing, 0, 0, 0);
                row.Children.Add(cellElement);
                _cells.Add(cell);
                first = false;
            }

            var isFpsGroup = g.Values.Any(v => v.Enabled && (v.SensorId is SensorService.Fps or SensorService.Frametime));
            if (s.ShowFrametimeGraph && isFpsGroup)
            {
                var graph = new Polyline
                {
                    Stroke = MakeBrush(s.ValueColor, 0.85),
                    StrokeThickness = 1,
                    StrokeLineJoin = PenLineJoin.Round,
                    Width = _graphWidth,
                    Height = _graphHeight,
                    Margin = new Thickness(s.ValueSpacing, Math.Max(0, (lineHeight - _graphHeight) / 2), 0, 0),
                    VerticalAlignment = VerticalAlignment.Top,
                    // Fade the ends so the line doesn't start and stop abruptly.
                    OpacityMask = new LinearGradientBrush(
                        new GradientStopCollection
                        {
                            new GradientStop(Colors.Transparent, 0), new GradientStop(Colors.Black, 0.2),
                            new GradientStop(Colors.Black, 0.8), new GradientStop(Colors.Transparent, 1),
                        }, 0),
                };
                _graphs.Add(graph);
                row.Children.Add(graph);
            }

            if (pills)
            {
                outer.Children.Add(new Border
                {
                    Child = row,
                    Background = MakeBrush(s.BackgroundColor, s.BackgroundOpacity),
                    CornerRadius = new CornerRadius(s.CornerRadius),
                    Padding = new Thickness(s.PaddingX, s.PaddingY, s.PaddingX, s.PaddingY),
                    HorizontalAlignment = HorizontalAlignment.Left,
                });
            }
            else
            {
                outer.Children.Add(row);
            }
        }

        if (groups.Count == 0)
            outer.Children.Add(MakeText("No stats enabled", s.LabelFontSize, labelBrush, s.LabelFontWeight));

        if (s.TextShadow)
            outer.Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.85, Color = Colors.Black };

        var root = new Border { Child = outer };
        if (!pills)
        {
            root.Background = MakeBrush(s.BackgroundColor, s.BackgroundOpacity);
            root.CornerRadius = new CornerRadius(s.CornerRadius);
            root.Padding = new Thickness(s.PaddingX, s.PaddingY, s.PaddingX, s.PaddingY);
        }
        root.LayoutTransform = Math.Abs(s.Scale - 1) < 0.001 ? Transform.Identity : new ScaleTransform(s.Scale, s.Scale);
        Content = root;
        Opacity = Math.Clamp(s.OverlayOpacity, 0.1, 1);

        if (_last != null) Update(_last);
    }

    private static double Measure(string text, FontFamily font, double size, int weight)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(font, FontStyles.Normal, FontWeight.FromOpenTypeWeight(Math.Clamp(weight, 100, 900)), FontStretches.Normal),
            size, Brushes.White, 1.0);
        return Math.Ceiling(ft.WidthIncludingTrailingWhitespace);
    }

    public static SolidColorBrush MakeBrush(string hex, double opacity)
    {
        Color c;
        try { c = (Color)ColorConverter.ConvertFromString(hex); }
        catch { c = Colors.White; }
        var b = new SolidColorBrush(c) { Opacity = Math.Clamp(opacity, 0, 1) };
        b.Freeze();
        return b;
    }

    // ---------- data ----------

    public void Update(IReadOnlyDictionary<string, SensorInfo> data)
    {
        _last = data;
        var good = MakeBrush(_s.GoodColor, 1);
        var warn = MakeBrush(_s.WarnColor, 1);
        var crit = MakeBrush(_s.CriticalColor, 1);
        var normal = MakeBrush(_s.ValueColor, 1);

        foreach (var c in _cells)
        {
            var cfg = c.Cfg;
            if (!data.TryGetValue(cfg.SensorId, out var sensor) || float.IsNaN(sensor.Value) || float.IsInfinity(sensor.Value))
            {
                c.Value.Text = "–";
                c.Value.Foreground = normal;
                SetIndicator(c, 0, MakeBrush(_s.LabelColor, 0.5));
                continue;
            }

            double v = sensor.Value;
            if (_s.TemperatureUnit == TemperatureUnit.Fahrenheit && sensor.Type == "Temperature") v = v * 9 / 5 + 32;

            if (cfg.Format == ValueFormat.DataRate)
            {
                // Bytes per second to KB/s or MB/s.
                var mb = v >= 1024 * 1024;
                c.Value.Text = mb ? (v / 1048576).ToString("F1", CultureInfo.InvariantCulture) : (v / 1024).ToString("F0", CultureInfo.InvariantCulture);
                if (c.Unit != null) c.Unit.Text = mb ? "M" : "K";
                v /= 1024;
            }
            else
            {
                v /= cfg.Divisor == 0 ? 1 : cfg.Divisor;
                c.Value.Text = v.ToString("F" + Math.Clamp(cfg.Decimals, 0, 3), CultureInfo.InvariantCulture);
            }

            var level = cfg.Critical > 0 && v >= cfg.Critical ? 2 : cfg.Warn > 0 && v >= cfg.Warn ? 1 : 0;
            c.Value.Foreground = _s.ColorValuesByThreshold && level > 0 ? (level == 2 ? crit : warn) : normal;
            var hasThresholds = cfg.Warn > 0 || cfg.Critical > 0;
            SetIndicator(c, cfg.IndicatorMax > 0 ? v / cfg.IndicatorMax : 0,
                level == 2 ? crit : level == 1 ? warn : hasThresholds ? good : normal);
        }

        if (_graphs.Count > 0 && data.TryGetValue(SensorService.Frametime, out var ft) && !float.IsNaN(ft.Value))
        {
            _frametimes.Enqueue(ft.Value);
            while (_frametimes.Count > GraphPoints) _frametimes.Dequeue();
            var max = Math.Max(1, _frametimes.Max() * 1.15);
            var points = new PointCollection();
            var i = GraphPoints - _frametimes.Count;
            foreach (var ms in _frametimes)
            {
                points.Add(new Point(i * _graphWidth / (GraphPoints - 1), _graphHeight - ms / max * _graphHeight));
                i++;
            }
            points.Freeze();
            foreach (var g in _graphs) g.Points = points;
        }
    }

    private static void SetIndicator(Cell c, double fraction, Brush brush)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        if (c.RingArc != null)
        {
            c.RingArc.Stroke = brush;
            c.RingArc.Data = RingGeometry(fraction, c.RingSize, c.RingArc.StrokeThickness);
        }
        if (c.BarScale != null && c.BarFill != null)
        {
            c.BarFill.Background = brush;
            c.BarScale.ScaleX = fraction;
        }
    }

    private static Geometry RingGeometry(double fraction, double size, double thickness)
    {
        if (fraction <= 0.001) return Geometry.Empty;
        var r = (size - thickness) / 2;
        var center = new Point(size / 2, size / 2);
        if (fraction >= 0.999) return new EllipseGeometry(center, r, r);
        var angle = fraction * 2 * Math.PI;
        var start = new Point(center.X, center.Y - r);
        var end = new Point(center.X + r * Math.Sin(angle), center.Y - r * Math.Cos(angle));
        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new ArcSegment(end, new Size(r, r), 0, fraction > 0.5, SweepDirection.Clockwise, true));
        var geo = new PathGeometry(new[] { figure });
        geo.Freeze();
        return geo;
    }
}
