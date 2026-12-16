using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Forms = System.Windows.Forms;

namespace SlimMeter;

/// <summary>The overlay itself: a transparent, click-through, always-on-top strip of readings.</summary>
public sealed class OverlayWindow : Window
{
    private readonly Border _root = new();
    private readonly List<(MetricValue cfg, TextBlock text)> _valueBlocks = new();
    private readonly Queue<(DateTime at, float ms)> _frametimes = new();
    private AppSettings _s;
    private bool _editMode;
    private IntPtr _hwnd;

    /// <summary>Raised when the user drags or scales the overlay in edit mode.</summary>
    public event Action? LayoutEditedByUser;
    public event Action? EditModeExitRequested;

    public OverlayWindow(AppSettings settings)
    {
        _s = settings;
        Title = "SlimMeter Overlay";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Focusable = false;
        Content = _root;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            ApplyClickThrough();
        };
        SizeChanged += (_, _) => Reposition();
        MouseLeftButtonDown += OnMouseDown;
        MouseWheel += OnMouseWheel;
        KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Escape) EditModeExitRequested?.Invoke(); };
        MouseDoubleClick += (_, _) => EditModeExitRequested?.Invoke();

        Rebuild(settings);
    }

    // ---------- building the visual ----------

    public void Rebuild(AppSettings s)
    {
        _s = s;
        _valueBlocks.Clear();

        var font = new FontFamily(s.FontFamily);
        var valueColor = MakeBrush(s.ValueColor, 1);
        var labelColor = MakeBrush(s.LabelColor, 1);
        var lineHeight = Math.Ceiling(s.ValueFontSize * 1.22);
        var baseline = Math.Round(s.ValueFontSize * 0.96);
        var horizontal = s.Direction == LayoutDirection.Horizontal;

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
                SnapsToDevicePixels = true,
            };
            // Every text block shares one baseline, so a small label sits on the same line as a large number.
            TextBlock.SetBaselineOffset(tb, baseline);
            Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
            return tb;
        }

        // In the vertical layout, labels share one column width so the numbers line up.
        double labelColumn = 0;
        if (!horizontal && s.ShowLabels)
        {
            foreach (var g in s.Groups.Where(g => g.Enabled))
                labelColumn = Math.Max(labelColumn, Measure(g.Label, font, s.LabelFontSize, s.LabelFontWeight));
        }

        var groupsPanel = new StackPanel { Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical };
        var enabledGroups = s.Groups.Where(g => g.Enabled && g.Values.Any(v => v.Enabled)).ToList();

        for (var gi = 0; gi < enabledGroups.Count; gi++)
        {
            var g = enabledGroups[gi];
            if (gi > 0)
            {
                if (horizontal && s.ShowSeparators)
                {
                    groupsPanel.Children.Add(new Border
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
                    groupsPanel.Children.Add(new Border { Width = s.GroupSpacing });
                }
            }

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = horizontal || gi == 0 ? new Thickness(0) : new Thickness(0, Math.Max(0, s.GroupSpacing / 4), 0, 0),
            };

            if (s.ShowLabels && !string.IsNullOrWhiteSpace(g.Label))
            {
                var label = MakeText(g.Label, s.LabelFontSize, labelColor, s.LabelFontWeight);
                label.Margin = new Thickness(0, 0, s.LabelSpacing, 0);
                if (labelColumn > 0) label.MinWidth = labelColumn;
                row.Children.Add(label);
            }

            var first = true;
            foreach (var v in g.Values.Where(v => v.Enabled))
            {
                var value = MakeText("\u2013", s.ValueFontSize, valueColor, s.ValueFontWeight);
                value.TextAlignment = TextAlignment.Right;
                value.MinWidth = Measure(new string('8', Math.Max(1, v.MinChars)), font, s.ValueFontSize, s.ValueFontWeight);
                value.Margin = new Thickness(first ? 0 : s.ValueSpacing, 0, 0, 0);
                row.Children.Add(value);
                _valueBlocks.Add((v, value));

                if (s.ShowUnits && !string.IsNullOrEmpty(v.Unit))
                {
                    var unit = MakeText(v.Unit, s.UnitFontSize, labelColor, s.LabelFontWeight);
                    unit.Margin = new Thickness(1, 0, 0, 0);
                    row.Children.Add(unit);
                }
                first = false;
            }
            groupsPanel.Children.Add(row);
        }

        if (enabledGroups.Count == 0)
            groupsPanel.Children.Add(MakeText("No sensors enabled", s.LabelFontSize, labelColor, s.LabelFontWeight));

        if (s.TextShadow)
            groupsPanel.Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.85, Color = Colors.Black };

        _root.Child = groupsPanel;
        _root.Background = MakeBrush(s.BackgroundColor, s.BackgroundOpacity);
        _root.CornerRadius = new CornerRadius(s.CornerRadius);
        _root.Padding = new Thickness(s.PaddingX, s.PaddingY, s.PaddingX, s.PaddingY);
        _root.LayoutTransform = Math.Abs(s.Scale - 1) < 0.001 ? Transform.Identity : new ScaleTransform(s.Scale, s.Scale);
        _root.BorderThickness = new Thickness(_editMode ? 1 : 0);
        _root.BorderBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0x9F, 0xFF));
        Opacity = Math.Clamp(s.OverlayOpacity, 0.1, 1);

        Reposition();
    }

    private static double Measure(string text, FontFamily font, double size, int weight)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(font, FontStyles.Normal, FontWeight.FromOpenTypeWeight(Math.Clamp(weight, 100, 900)), FontStretches.Normal),
            size, Brushes.White, 1.0);
        return Math.Ceiling(ft.WidthIncludingTrailingWhitespace);
    }

    private static SolidColorBrush MakeBrush(string hex, double opacity)
    {
        Color c;
        try { c = (Color)ColorConverter.ConvertFromString(hex); }
        catch { c = Colors.White; }
        var b = new SolidColorBrush(c) { Opacity = Math.Clamp(opacity, 0, 1) };
        b.Freeze();
        return b;
    }

    // ---------- data ----------

    public void UpdateValues(IReadOnlyDictionary<string, SensorInfo> data)
    {
        // FPS comes from PresentMon's per-frame frametime, so average it over about a second to keep it steady.
        if (data.TryGetValue("/presentmon/frametime", out var ft) && ft.Value > 0)
        {
            var now = DateTime.UtcNow;
            _frametimes.Enqueue((now, ft.Value));
            while (_frametimes.Count > 1 && (now - _frametimes.Peek().at).TotalMilliseconds > 1000) _frametimes.Dequeue();
        }

        var warn = MakeBrush(_s.WarnColor, 1);
        var crit = MakeBrush(_s.CriticalColor, 1);
        var normal = MakeBrush(_s.ValueColor, 1);

        foreach (var (cfg, tb) in _valueBlocks)
        {
            double? raw = null;
            if (cfg.SensorId == "fps")
            {
                if (_frametimes.Count > 0) raw = 1000.0 / _frametimes.Average(f => f.ms);
            }
            else if (data.TryGetValue(cfg.SensorId, out var sensor))
            {
                raw = sensor.Value;
            }

            if (raw is not { } r || double.IsNaN(r) || double.IsInfinity(r))
            {
                tb.Text = "\u2013";
                tb.Foreground = normal;
                continue;
            }

            var v = r / (cfg.Divisor == 0 ? 1 : cfg.Divisor);
            tb.Text = v.ToString("F" + Math.Clamp(cfg.Decimals, 0, 3), CultureInfo.InvariantCulture);
            tb.Foreground = cfg.Critical > 0 && v >= cfg.Critical ? crit
                : cfg.Warn > 0 && v >= cfg.Warn ? warn
                : normal;
        }
    }

    public void ResetFps() => _frametimes.Clear();

    // ---------- placement ----------

    public void Reposition()
    {
        if (!IsLoaded && ActualWidth == 0) return;
        if (_s.Anchor == Anchor.Custom)
        {
            Left = _s.CustomX;
            Top = _s.CustomY;
            return;
        }

        var screens = Forms.Screen.AllScreens;
        var screen = _s.MonitorIndex >= 0 && _s.MonitorIndex < screens.Length ? screens[_s.MonitorIndex] : Forms.Screen.PrimaryScreen!;
        var dpi = VisualTreeHelper.GetDpi(this);
        var b = screen.Bounds;
        double left = b.Left / dpi.DpiScaleX, top = b.Top / dpi.DpiScaleY;
        double width = b.Width / dpi.DpiScaleX, height = b.Height / dpi.DpiScaleY;
        double w = ActualWidth, h = ActualHeight;

        double x = _s.Anchor switch
        {
            Anchor.TopCenter or Anchor.BottomCenter => left + (width - w) / 2 + _s.MarginX,
            Anchor.TopRight or Anchor.BottomRight => left + width - w - _s.MarginX,
            _ => left + _s.MarginX,
        };
        double y = _s.Anchor is Anchor.BottomLeft or Anchor.BottomCenter or Anchor.BottomRight
            ? top + height - h - _s.MarginY
            : top + _s.MarginY;

        Left = Math.Round(x);
        Top = Math.Round(y);
    }

    /// <summary>Games sometimes push themselves above other topmost windows; call this periodically.</summary>
    public void KeepOnTop()
    {
        if (_hwnd != IntPtr.Zero && IsVisible)
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    // ---------- edit mode (drag + wheel to scale) ----------

    public bool EditMode
    {
        get => _editMode;
        set
        {
            _editMode = value;
            ApplyClickThrough();
            _root.BorderThickness = new Thickness(value ? 1 : 0);
            Cursor = value ? Cursors.SizeAll : null;
            if (value) Activate();
        }
    }

    private void ApplyClickThrough()
    {
        if (_hwnd == IntPtr.Zero) return;
        var ex = Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE) | Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW;
        ex = _editMode
            ? ex & ~Native.WS_EX_TRANSPARENT & ~Native.WS_EX_NOACTIVATE
            : ex | Native.WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE;
        Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, ex);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_editMode || e.ClickCount > 1) return;
        try { DragMove(); } catch { return; }
        _s.Anchor = Anchor.Custom;
        _s.CustomX = Math.Round(Left);
        _s.CustomY = Math.Round(Top);
        LayoutEditedByUser?.Invoke();
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_editMode) return;
        var step = e.Delta > 0 ? 1 : -1;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            _s.BackgroundOpacity = Math.Round(Math.Clamp(_s.BackgroundOpacity + step * 0.05, 0, 1), 2);
        else
            _s.Scale = Math.Round(Math.Clamp(_s.Scale + step * 0.05, 0.4, 4), 2);
        Rebuild(_s);
        LayoutEditedByUser?.Invoke();
    }
}
