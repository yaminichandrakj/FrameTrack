using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace FrameTrack;

/// <summary>The overlay window: transparent, click-through and always on top. Drawing is done by <see cref="OverlayView"/>.</summary>
public sealed class OverlayWindow : Window
{
    private static readonly (int x, int y)[] ShiftPattern = { (0, 0), (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1) };

    private readonly OverlayView _view = new();
    private readonly Border _editFrame = new()
    {
        BorderBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0x9F, 0xFF)),
        BorderThickness = new Thickness(1),
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };
    private readonly DispatcherTimer _shiftTimer = new();
    private int _shiftStep;
    private AppSettings _s;
    private bool _editMode;
    private IntPtr _hwnd;

    /// <summary>Raised when the user drags or scales the overlay in edit mode.</summary>
    public event Action? LayoutEditedByUser;
    public event Action? EditModeExitRequested;

    public OverlayWindow(AppSettings settings)
    {
        _s = settings;
        Title = "FrameTrack Overlay";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Focusable = false;
        UseLayoutRounding = true;
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

        var root = new Grid();
        root.Children.Add(_view);
        root.Children.Add(_editFrame);
        Content = root;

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

        _shiftTimer.Tick += (_, _) =>
        {
            _shiftStep = (_shiftStep + 1) % ShiftPattern.Length;
            Reposition();
        };

        Rebuild(settings);
    }

    public void Rebuild(AppSettings s)
    {
        _s = s;
        _view.Build(s);
        _editFrame.CornerRadius = new CornerRadius(s.CornerRadius * s.Scale);

        _shiftTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(s.PixelShiftIntervalSec, 5, 3600));
        if (s.PixelShift && !_shiftTimer.IsEnabled) _shiftTimer.Start();
        if (!s.PixelShift) { _shiftTimer.Stop(); _shiftStep = 0; }

        Reposition();
    }

    public void UpdateValues(IReadOnlyDictionary<string, SensorInfo> data) => _view.Update(data);

    // ---------- placement ----------

    public void Reposition()
    {
        if (!IsLoaded && ActualWidth == 0) return;
        var shift = _s.PixelShift && !_editMode ? ShiftPattern[_shiftStep] : (0, 0);
        var dx = shift.Item1 * _s.PixelShiftDistance;
        var dy = shift.Item2 * _s.PixelShiftDistance;

        if (_s.Anchor == Anchor.Custom)
        {
            Left = _s.CustomX + dx;
            Top = _s.CustomY + dy;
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

        Left = Math.Round(x) + dx;
        Top = Math.Round(y) + dy;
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
            _editFrame.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            Cursor = value ? Cursors.SizeAll : null;
            Reposition();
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
