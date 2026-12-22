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
            ApplyCaptureVisibility();
        };
        SizeChanged += (_, _) => Reposition();
        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        LostMouseCapture += (_, _) => { if (_dragging) OnMouseUp(this, null!); };
        MouseWheel += OnMouseWheel;
        KeyDown += OnKeyDown;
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
        ApplyCaptureVisibility();

        _shiftTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(s.PixelShiftIntervalSec, 5, 3600));
        if (s.PixelShift && !_shiftTimer.IsEnabled) _shiftTimer.Start();
        if (!s.PixelShift) { _shiftTimer.Stop(); _shiftStep = 0; }

        Reposition();
    }

    public void UpdateValues(IReadOnlyDictionary<string, SensorInfo> data) => _view.Update(data);

    // ---------- placement ----------

    private const double SnapDistance = 14;

    private Forms.Screen TargetScreen()
    {
        var screens = Forms.Screen.AllScreens;
        return _s.MonitorIndex >= 0 && _s.MonitorIndex < screens.Length ? screens[_s.MonitorIndex] : Forms.Screen.PrimaryScreen!;
    }

    /// <summary>Monitor bounds in WPF units (DIPs).</summary>
    private Rect ScreenRect(Forms.Screen screen)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var b = screen.Bounds;
        return new Rect(b.Left / dpi.DpiScaleX, b.Top / dpi.DpiScaleY, b.Width / dpi.DpiScaleX, b.Height / dpi.DpiScaleY);
    }

    /// <summary>Position for side 0 (left/top), 1 (centre) or 2 (right/bottom) at a distance from that side.</summary>
    private static double Place(double start, double length, double size, int side, double offset) => side switch
    {
        1 => start + (length - size) / 2 + offset,
        2 => start + length - size - offset,
        _ => start + offset,
    };

    public void Reposition()
    {
        if (_dragging || (!IsLoaded && ActualWidth == 0)) return;
        var r = ScreenRect(TargetScreen());
        double w = ActualWidth, h = ActualHeight;

        double x, y;
        if (_s.Anchor == Anchor.Custom)
        {
            x = Place(r.Left, r.Width, w, _s.CustomAlignX, _s.CustomX);
            y = Place(r.Top, r.Height, h, _s.CustomAlignY, _s.CustomY);
        }
        else
        {
            var sideX = _s.Anchor switch { Anchor.TopCenter or Anchor.BottomCenter => 1, Anchor.TopRight or Anchor.BottomRight => 2, _ => 0 };
            var sideY = _s.Anchor is Anchor.BottomLeft or Anchor.BottomCenter or Anchor.BottomRight ? 2 : 0;
            x = Place(r.Left, r.Width, w, sideX, _s.MarginX);
            y = Place(r.Top, r.Height, h, sideY, _s.MarginY);
        }

        // Never off screen; this also keeps pixel shift from pushing a flush overlay over the edge.
        x = Math.Round(Math.Clamp(x, r.Left, Math.Max(r.Left, r.Right - w)));
        y = Math.Round(Math.Clamp(y, r.Top, Math.Max(r.Top, r.Bottom - h)));
        UpdateFlushEdges(x, y, w, h, r);

        var shift = _s.PixelShift && !_editMode ? ShiftPattern[_shiftStep] : (0, 0);
        x = Math.Clamp(x + shift.Item1 * _s.PixelShiftDistance, r.Left, Math.Max(r.Left, r.Right - w));
        y = Math.Clamp(y + shift.Item2 * _s.PixelShiftDistance, r.Top, Math.Max(r.Top, r.Bottom - h));
        Left = x;
        Top = y;
    }

    private void UpdateFlushEdges(double x, double y, double w, double h, Rect r)
    {
        var edges = (Math.Abs(x - r.Left) < 1, Math.Abs(y - r.Top) < 1, Math.Abs(x + w - r.Right) < 1, Math.Abs(y + h - r.Bottom) < 1);
        if (edges == _view.FlushEdges) return;
        _view.FlushEdges = edges;
        _view.Build(_s);
        _editFrame.CornerRadius = new CornerRadius(0);
    }

    /// <summary>Switch to a custom position, starting from wherever the overlay is now.</summary>
    public void MakeCustomHere()
    {
        if (ActualWidth > 0) SaveCustomPosition();
        else _s.Anchor = Anchor.Custom;
        Reposition();
    }

    /// <summary>Stores where the overlay is now as a custom position, attached to the nearest side of its monitor.</summary>
    private void SaveCustomPosition(bool centredX = false, bool centredY = false)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var centre = new System.Drawing.Point((int)((Left + ActualWidth / 2) * dpi.DpiScaleX), (int)((Top + ActualHeight / 2) * dpi.DpiScaleY));
        var screen = Forms.Screen.FromPoint(centre);
        var r = ScreenRect(screen);
        double w = ActualWidth, h = ActualHeight;

        _s.MonitorIndex = Math.Max(0, Array.IndexOf(Forms.Screen.AllScreens, screen));
        _s.Anchor = Anchor.Custom;
        _s.CustomAlignX = centredX ? 1 : Left + w / 2 < r.Left + r.Width / 2 ? 0 : 2;
        _s.CustomAlignY = centredY ? 1 : Top + h / 2 < r.Top + r.Height / 2 ? 0 : 2;
        _s.CustomX = 0.0 + Math.Round(_s.CustomAlignX switch { 1 => Left - (r.Left + (r.Width - w) / 2), 2 => r.Right - (Left + w), _ => Left - r.Left });
        _s.CustomY = 0.0 + Math.Round(_s.CustomAlignY switch { 1 => Top - (r.Top + (r.Height - h) / 2), 2 => r.Bottom - (Top + h), _ => Top - r.Top });
    }

    /// <summary>Games sometimes push themselves above other topmost windows; call this periodically.</summary>
    private void ApplyCaptureVisibility()
    {
        if (_hwnd == IntPtr.Zero) return;
        var want = _s.HideFromScreenshots ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE;
        if (Native.GetWindowDisplayAffinity(_hwnd, out var now) && now == want) return;
        if (!Native.SetWindowDisplayAffinity(_hwnd, want))
            Log.Write("Couldn't change screenshot visibility, error " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
    }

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

    // Dragging: follows the mouse and snaps to monitor edges and centre lines (hold Alt to place freely).
    private bool _dragging, _snappedCentreX, _snappedCentreY;
    private Point _dragStartMouse;
    private double _dragStartLeft, _dragStartTop;

    private Point MouseOnScreen()
    {
        var p = Forms.Cursor.Position;
        var dpi = VisualTreeHelper.GetDpi(this);
        return new Point(p.X / dpi.DpiScaleX, p.Y / dpi.DpiScaleY);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_editMode || e.ClickCount > 1) return;
        _dragging = true;
        _dragStartMouse = MouseOnScreen();
        _dragStartLeft = Left;
        _dragStartTop = Top;
        CaptureMouse();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var m = MouseOnScreen();
        double w = ActualWidth, h = ActualHeight;
        var x = _dragStartLeft + m.X - _dragStartMouse.X;
        var y = _dragStartTop + m.Y - _dragStartMouse.Y;
        _snappedCentreX = _snappedCentreY = false;

        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var r = ScreenRect(Forms.Screen.FromPoint(new System.Drawing.Point((int)(m.X * dpi.DpiScaleX), (int)(m.Y * dpi.DpiScaleY))));
            if (Math.Abs(x - r.Left) < SnapDistance) x = r.Left;
            else if (Math.Abs(x + w - r.Right) < SnapDistance) x = r.Right - w;
            else if (Math.Abs(x + w / 2 - (r.Left + r.Width / 2)) < SnapDistance) { x = r.Left + (r.Width - w) / 2; _snappedCentreX = true; }
            if (Math.Abs(y - r.Top) < SnapDistance) y = r.Top;
            else if (Math.Abs(y + h - r.Bottom) < SnapDistance) y = r.Bottom - h;
            else if (Math.Abs(y + h / 2 - (r.Top + r.Height / 2)) < SnapDistance) { y = r.Top + (r.Height - h) / 2; _snappedCentreY = true; }
            UpdateFlushEdges(x, y, w, h, r);
        }
        Left = Math.Round(x);
        Top = Math.Round(y);
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        SaveCustomPosition(_snappedCentreX, _snappedCentreY);
        Reposition();
        LayoutEditedByUser?.Invoke();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape) { EditModeExitRequested?.Invoke(); return; }
        if (!_editMode) return;
        var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        var (dx, dy) = e.Key switch { Key.Left => (-step, 0), Key.Right => (step, 0), Key.Up => (0, -step), Key.Down => (0, step), _ => (0, 0) };
        if (dx == 0 && dy == 0) return;
        Left += dx;
        Top += dy;
        SaveCustomPosition();
        Reposition();
        LayoutEditedByUser?.Invoke();
        e.Handled = true;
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
