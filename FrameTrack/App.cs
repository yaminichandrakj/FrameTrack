using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace FrameTrack;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Used by the installer: FrameTrack.exe --set-startup=1 (or 0) sets "Start with Windows" and exits.
        var startupArg = args.FirstOrDefault(a => a.StartsWith("--set-startup=", StringComparison.OrdinalIgnoreCase));
        if (startupArg != null)
        {
            var enable = startupArg.EndsWith("=1");
            var settings = AppSettings.Load();
            settings.StartWithWindows = enable;
            settings.Save();
            Controller.ApplyStartup(enable);
            return;
        }

        using var mutex = new Mutex(true, "FrameTrack.SingleInstance", out var isNew);
        if (!isNew)
        {
            System.Windows.MessageBox.Show("FrameTrack is already running. Look for it in the system tray.", "FrameTrack");
            return;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Write("Unhandled: " + e.Exception);
            e.Handled = true;
        };
        var controller = new Controller(app);
        app.Startup += (_, _) => controller.Start();
        app.Exit += (_, _) => controller.Dispose();
        app.Run();
    }
}

/// <summary>Owns the overlay, the sensors, PresentMon, game detection, hotkeys and the tray icon.</summary>
public sealed class Controller : IDisposable
{
    private readonly Application _app;
    private readonly int _ownPid = Environment.ProcessId;
    private AppSettings _s = AppSettings.Load();
    private SensorService? _sensors;
    private PresentMonService? _presentMon;
    private OverlayWindow? _overlay;
    private Hotkeys? _hotkeys;
    private Forms.NotifyIcon? _tray;
    private SettingsWindow? _settingsWindow;
    private readonly DispatcherTimer _detectTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    private bool _gameActive;
    private string? _gameExe;
    private DateTime _lastGameSeen = DateTime.MinValue;
    private bool _userHidden, _userForced, _preview;

    /// <summary>The last foreground app seen, offered as "add to games" in settings.</summary>
    public string? LastForegroundExe { get; private set; }
    public SensorService? Sensors => _sensors;
    public PresentMonService? PresentMon => _presentMon;
    public AppSettings Settings => _s;

    public Controller(Application app) => _app = app;

    public void Start()
    {
        _overlay = new OverlayWindow(_s);
        _overlay.LayoutEditedByUser += () => { _s.Save(); _settingsWindow?.SyncFromSettings(); };
        _overlay.EditModeExitRequested += () => SetEditMode(false);

        _presentMon = new PresentMonService { IsIgnored = IsIgnoredExe };
        _presentMon.Start(_s.PresentMonPath);
        _sensors = new SensorService(_presentMon, _s.PollingRateMs);
        _sensors.SetWantedIds(WantedIds());
        _sensors.DataReceived += data => _app.Dispatcher.BeginInvoke(() => _overlay?.UpdateValues(data));
        _sensors.StatusChanged += status => _app.Dispatcher.BeginInvoke(() => UpdateTrayText(status));
        _sensors.Start();

        CreateTray();
        RegisterHotkeys();
        ApplyStartup();

        _detectTimer.Tick += (_, _) => Tick();
        _detectTimer.Start();
        Tick();

        if (_s.Mode == OverlayMode.Auto)
            ShowBalloon("FrameTrack is running", "The overlay appears when a game is in front. Ctrl+Alt+F10 toggles it.");
    }

    // ---------- visibility logic ----------

    private void Tick()
    {
        var (isGame, exe, pid) = GameDetector.Check(_s, _ownPid);
        if (exe != null && !string.Equals(exe, "FrameTrack.exe", StringComparison.OrdinalIgnoreCase)) LastForegroundExe = exe;

        if (isGame)
        {
            if (!_gameActive || !string.Equals(exe, _gameExe, StringComparison.OrdinalIgnoreCase))
            {
                _gameExe = exe;
            }
            if (_presentMon != null) _presentMon.TargetPid = pid;
            _gameActive = true;
            _lastGameSeen = DateTime.UtcNow;
        }
        else if (_gameActive)
        {
            var stillRunning = !_s.HideWhenGameNotFocused && _gameExe != null &&
                               Process.GetProcessesByName(Path.GetFileNameWithoutExtension(_gameExe)).Length > 0;
            if (!stillRunning && (DateTime.UtcNow - _lastGameSeen).TotalMilliseconds > _s.AutoHideDelayMs)
            {
                _gameActive = false;
                _gameExe = null;
            }
        }

        // Outside a game (Always mode), measure whatever is in front.
        if (!_gameActive && _presentMon != null) _presentMon.TargetPid = exe != null && !IsIgnoredExe(exe) ? pid : 0;

        UpdateVisibility();
        _overlay?.KeepOnTop();
    }

    private bool IsIgnoredExe(string exe) =>
        _s.IgnoredProcesses.Any(x => string.Equals(x.Trim(), exe, StringComparison.OrdinalIgnoreCase));

    private IEnumerable<string> WantedIds() =>
        _s.Groups.Where(g => g.Enabled).SelectMany(g => g.Values).Where(v => v.Enabled).Select(v => v.SensorId);

    private bool BaseVisible => _s.Mode == OverlayMode.Always || (_s.Mode == OverlayMode.Auto && _gameActive);

    private void UpdateVisibility()
    {
        if (_overlay == null) return;
        var visible = _overlay.EditMode || _preview || _userForced || (!_userHidden && BaseVisible);
        if (visible && !_overlay.IsVisible) { _overlay.Show(); _overlay.Reposition(); }
        else if (!visible && _overlay.IsVisible) _overlay.Hide();
    }

    private void ToggleOverlay()
    {
        if (_overlay?.IsVisible == true) { _userForced = false; _userHidden = true; }
        else { _userHidden = false; _userForced = !BaseVisible; }
        UpdateVisibility();
    }

    private void CycleMode()
    {
        SetMode(_s.Mode switch { OverlayMode.Auto => OverlayMode.Always, OverlayMode.Always => OverlayMode.Off, _ => OverlayMode.Auto });
        ShowBalloon("FrameTrack", "Mode: " + ModeText(_s.Mode));
    }

    public void SetMode(OverlayMode mode)
    {
        _s.Mode = mode;
        _userHidden = _userForced = false;
        _s.Save();
        RefreshTrayMenu();
        _settingsWindow?.SyncFromSettings();
        UpdateVisibility();
    }

    public void SetEditMode(bool on)
    {
        if (_overlay == null) return;
        _overlay.EditMode = on;
        _s.LockPosition = !on;
        _s.Save();
        RefreshTrayMenu();
        UpdateVisibility();
        if (on) ShowBalloon("Edit overlay", "Drag to move. Scroll to resize, Shift+scroll for background. Double-click or Enter to lock.");
    }

    /// <summary>Settings window open: keep the overlay visible so changes can be seen.</summary>
    public void SetPreview(bool on)
    {
        _preview = on;
        if (_sensors != null) _sensors.UpdateAll = on; // the settings sensor list needs every reading
        UpdateVisibility();
    }

    /// <summary>Apply settings edited in the settings window.</summary>
    public void ApplySettings(AppSettings s, bool save)
    {
        _s = s;
        _overlay?.Rebuild(_s);
        _sensors?.SetPollingRate(_s.PollingRateMs);
        _sensors?.SetWantedIds(WantedIds());
        if (save)
        {
            _s.Save();
            RegisterHotkeys();
            ApplyStartup();
        }
        RefreshTrayMenu();
        UpdateVisibility();
    }

    // ---------- hotkeys / startup ----------

    private void RegisterHotkeys()
    {
        _hotkeys ??= new Hotkeys();
        _hotkeys.UnregisterAll();
        _hotkeys.Register(_s.HotkeyToggleOverlay, ToggleOverlay);
        _hotkeys.Register(_s.HotkeyCycleMode, CycleMode);
        _hotkeys.Register(_s.HotkeyEditPosition, () => SetEditMode(!(_overlay?.EditMode ?? false)));
    }

    private void ApplyStartup() => ApplyStartup(_s.StartWithWindows);

    public static void ApplyStartup(bool enable)
    {
        // FrameTrack runs as admin, and Windows skips admin apps in the Run key, so startup uses a scheduled
        // task with highest privileges instead (which also avoids an admin prompt at every logon).
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                if (key?.GetValue("FrameTrack") != null) key.DeleteValue("FrameTrack", false);

            var exists = RunSchtasks("/Query /TN \"FrameTrack\"") == 0;
            if (enable && Environment.ProcessPath is { } path)
            {
                var xmlPath = Path.Combine(Path.GetTempPath(), "FrameTrack-task.xml");
                File.WriteAllText(xmlPath, StartupTaskXml(path), System.Text.Encoding.Unicode);
                var code = RunSchtasks($"/Create /TN \"FrameTrack\" /XML \"{xmlPath}\" /F");
                File.Delete(xmlPath);
                if (code != 0) Log.Write("Creating startup task failed, exit code " + code);
            }
            else if (exists)
            {
                RunSchtasks("/Delete /TN \"FrameTrack\" /F");
            }
        }
        catch (Exception ex) { Log.Write("Startup registration failed: " + ex.Message); }
    }

    private static int RunSchtasks(string args)
    {
        using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        p.WaitForExit(10000);
        return p.HasExited ? p.ExitCode : -1;
    }

    private static string StartupTaskXml(string exePath)
    {
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        var esc = System.Security.SecurityElement.Escape;
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers>
                <LogonTrigger><Enabled>true</Enabled><UserId>{esc(user)}</UserId><Delay>PT10S</Delay></LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{esc(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec><Command>{esc(exePath)}</Command></Exec>
              </Actions>
            </Task>
            """;
    }

    // ---------- tray ----------

    private void CreateTray()
    {
        _tray = new Forms.NotifyIcon { Icon = MakeIcon(), Visible = true, Text = "FrameTrack" };
        _tray.DoubleClick += (_, _) => OpenSettings();
        RefreshTrayMenu();
    }

    private static string ModeText(OverlayMode m) => m switch
    {
        OverlayMode.Auto => "Auto (games only)",
        OverlayMode.Always => "Always on",
        _ => "Off",
    };

    private void RefreshTrayMenu()
    {
        if (_tray == null) return;
        var menu = new Forms.ContextMenuStrip();
        foreach (var mode in new[] { OverlayMode.Auto, OverlayMode.Always, OverlayMode.Off })
        {
            var m = mode;
            menu.Items.Add(new Forms.ToolStripMenuItem(ModeText(m), null, (_, _) => SetMode(m)) { Checked = _s.Mode == m });
        }
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem(_overlay?.EditMode == true ? "Lock position" : "Move / resize overlay", null,
            (_, _) => SetEditMode(!(_overlay?.EditMode ?? false))));
        menu.Items.Add(new Forms.ToolStripMenuItem("Settings…", null, (_, _) => OpenSettings()));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Exit", null, (_, _) => _app.Shutdown()));
        var old = _tray.ContextMenuStrip;
        _tray.ContextMenuStrip = menu;
        old?.Dispose();
    }

    private void UpdateTrayText(string status)
    {
        if (_tray == null) return;
        var text = "FrameTrack – " + status;
        _tray.Text = text.Length > 63 ? text[..63] : text;
        RefreshTrayMenu();
    }

    private void ShowBalloon(string title, string text)
    {
        try { _tray?.ShowBalloonTip(2500, title, text, Forms.ToolTipIcon.None); } catch { }
    }

    public void OpenSettings()
    {
        if (_settingsWindow != null) { _settingsWindow.Activate(); return; }
        _settingsWindow = new SettingsWindow(this);
        _settingsWindow.Closed += (_, _) => { _settingsWindow = null; SetPreview(false); };
        SetPreview(true);
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private static Icon MakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(System.Drawing.Color.Transparent);
            using var bg = new SolidBrush(System.Drawing.Color.FromArgb(255, 18, 20, 24));
            using var path = new GraphicsPath();
            path.AddArc(1, 1, 10, 10, 180, 90);
            path.AddArc(21, 1, 10, 10, 270, 90);
            path.AddArc(21, 21, 10, 10, 0, 90);
            path.AddArc(1, 21, 10, 10, 90, 90);
            path.CloseFigure();
            g.FillPath(bg, path);
            using var bar = new SolidBrush(System.Drawing.Color.FromArgb(255, 76, 159, 255));
            using var bar2 = new SolidBrush(System.Drawing.Color.FromArgb(255, 242, 244, 247));
            g.FillRectangle(bar2, 7, 17, 4, 8);
            g.FillRectangle(bar, 14, 9, 4, 16);
            g.FillRectangle(bar2, 21, 13, 4, 12);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    public void Dispose()
    {
        _detectTimer.Stop();
        _hotkeys?.Dispose();
        _sensors?.Dispose();
        _presentMon?.Dispose();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
    }
}
