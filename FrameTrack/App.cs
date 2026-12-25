using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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

        // --ui-preview: open only the settings window on a copy of the settings (used to check the UI).
        var preview = args.Contains("--ui-preview", StringComparer.OrdinalIgnoreCase);
        if (args.FirstOrDefault(a => a.StartsWith("--tab=", StringComparison.OrdinalIgnoreCase)) is { } tab) SettingsWindow.StartTab = tab[6..];
        if (args.FirstOrDefault(a => a.StartsWith("--snapshot=", StringComparison.OrdinalIgnoreCase)) is { } snap)
        {
            preview = true;
            Controller.SnapshotDir = snap["--snapshot=".Length..].Trim('"');
            SettingsWindow.SnapshotMode = true;
        }
        // Testing only: act as an older version so the update flow can be tried against real releases.
        if (preview && args.FirstOrDefault(a => a.StartsWith("--pretend-version=", StringComparison.OrdinalIgnoreCase)) is { } pv
            && Version.TryParse(pv["--pretend-version=".Length..], out var pretend))
            UpdateService.PretendVersion = pretend;
        if (preview)
        {
            var real = AppSettings.FilePath;
            AppSettings.FolderOverride = Path.Combine(Path.GetTempPath(), "FrameTrack-preview");
            Directory.CreateDirectory(AppSettings.Folder);
            if (File.Exists(real)) File.Copy(real, AppSettings.FilePath, true);
        }

        var mutexName = preview ? "FrameTrack.Preview" : "FrameTrack.SingleInstance";
        var mutex = new Mutex(true, mutexName, out var isNew);
        // Right after an update the old copy may still be closing: give it a moment before calling it "already running".
        for (var i = 0; !isNew && i < 25; i++)
        {
            mutex.Dispose();
            Thread.Sleep(200);
            mutex = new Mutex(true, mutexName, out isNew);
        }
        using var ownedMutex = mutex;
        if (!isNew)
        {
            System.Windows.MessageBox.Show("FrameTrack is already running. Look for it in the system tray.", "FrameTrack");
            return;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/FrameTrack;component/Theme.xaml") });
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Write("Unhandled: " + e.Exception);
            e.Handled = true;
        };
        var controller = new Controller(app, preview);
        app.Startup += (_, _) => controller.Start();
        app.Exit += (_, _) => controller.Dispose();
        // The installer sets this event to ask FrameTrack to close properly before replacing its files.
        using var quit = preview ? null : new EventWaitHandle(false, EventResetMode.AutoReset, "FrameTrack.Quit");
        if (quit != null)
            ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => app.Dispatcher.BeginInvoke(() =>
            {
                Log.Write("Closing for an update");
                controller.PrepareToClose();
                app.Shutdown();
            }), null, Timeout.Infinite, true);
        app.Run();
    }
}

/// <summary>Owns the overlay, the sensors, PresentMon, game detection, hotkeys and the tray icon.</summary>
public sealed class Controller : IDisposable
{
    private readonly Application _app;
    private readonly bool _previewOnly;
    private readonly int _ownPid = Environment.ProcessId;
    private System.IO.StreamWriter? _recorder;
    private List<(string header, MetricValue value)> _recordColumns = new();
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
    private bool _userHidden, _userForced, _preview, _capturing, _closing;
    private readonly List<string> _recentApps = new();

    /// <summary>The last foreground app seen, offered as "add to games" in settings.</summary>
    public string? LastForegroundExe { get; private set; }
    /// <summary>The app the overlay last appeared for in "Only in games" mode.</summary>
    public string? LastGameExe { get; private set; }
    /// <summary>Apps recently in front, newest first, so any of them can be marked as a game or not.</summary>
    public IReadOnlyList<string> RecentApps => _recentApps;
    public SensorService? Sensors => _sensors;
    public PresentMonService? PresentMon => _presentMon;
    public AppSettings Settings => _s;
    public bool IsEditing => _overlay?.EditMode ?? false;
    public bool IsRecording => _recorder != null;
    public string? RecordingFile { get; private set; }
    public int RecordedRows { get; private set; }
    public static string RecordingsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FrameTrack Recordings");

    /// <summary>Every sensor snapshot, on the UI thread (the settings preview listens to this).</summary>
    public event Action<IReadOnlyDictionary<string, SensorInfo>>? DataUpdated;

    /// <summary>--snapshot=&lt;folder&gt;: render the settings pickers to PNGs and exit (UI checks).</summary>
    public static string? SnapshotDir { get; set; }

    public Controller(Application app, bool previewOnly = false)
    {
        _app = app;
        _previewOnly = previewOnly;
    }

    /// <summary>Call before the app shuts down, so windows closing one after another do not bring the overlay back.</summary>
    public void PrepareToClose() => _closing = true;

    public void Start()
    {
        _overlay = new OverlayWindow(_s);
        _overlay.LayoutEditedByUser += () => { _s.Save(); _settingsWindow?.SyncFromSettings(); };
        _overlay.EditModeExitRequested += () => SetEditMode(false);

        _presentMon = new PresentMonService { IsIgnored = IsIgnoredExe, ForcedApp = _s.FpsApp };
        var pm = _presentMon;
        OverlayView.FrameSource = n => pm.RecentFrames(n);
        if (!_previewOnly) _presentMon.Start(_s.PresentMonPath);
        _sensors = new SensorService(_presentMon, _s.PollingRateMs);
        _sensors.SetWantedIds(WantedIds());
        _sensors.DataReceived += data => _app.Dispatcher.BeginInvoke(() => OnData(data));
        _sensors.StatusChanged += status => _app.Dispatcher.BeginInvoke(() => UpdateTrayText(status));
        _sensors.Start();

        if (_previewOnly)
        {
            // Preview runs without admin, so there is no PresentMon: feed the graph made-up frames (~144 fps with hitches).
            var rnd = new Random(1);
            var fake = new Queue<double>();
            OverlayView.FrameSource = n =>
            {
                for (var i = 0; i < 8; i++)
                {
                    fake.Enqueue(6.9 + rnd.NextDouble() * 0.8 + (rnd.Next(60) == 0 ? 12 + rnd.NextDouble() * 15 : 0));
                    while (fake.Count > n) fake.Dequeue();
                }
                return fake.ToArray();
            };
            if (SnapshotDir != null)
            {
                // Wait for sensors, render the pickers to images off-screen, and quit. Nothing is shown or focused.
                var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
                wait.Tick += async (_, _) =>
                {
                    wait.Stop();
                    try
                    {
                        if (UpdateService.PretendVersion != null)
                        {
                            await CheckForUpdatesAsync(manual: true);
                            Log.Write("Update check: " + UpdateStatus);
                            if (AvailableUpdate != null)
                            {
                                var path = await UpdateService.DownloadAsync(AvailableUpdate, null);
                                Log.Write($"Update download verified: {path} ({new FileInfo(path).Length} bytes, sha256 {(AvailableUpdate.Sha256 != null ? "checked" : "not published")})");
                            }
                        }
                        new SettingsWindow(this).RenderSnapshots(SnapshotDir);
                    }
                    catch (Exception ex) { Log.Write("Snapshot failed: " + ex); }
                    _app.Shutdown();
                };
                wait.Start();
                return;
            }
            OpenSettings();
            _settingsWindow!.Closed += (_, _) => _app.Shutdown();
            StartUpdateChecks();
            return;
        }

        CreateTray();
        RegisterHotkeys();
        ApplyStartup();
        StartUpdateChecks();
#if UPDATE_TEST
        if (Environment.GetEnvironmentVariable("FRAMETRACK_TEST_FEED") != null && Environment.GetEnvironmentVariable("FRAMETRACK_TEST_NOTICE") == null) TestUpdateNow();
#endif

        _detectTimer.Tick += (_, _) => Tick();
        _detectTimer.Start();
        Tick();

        if (_s.Mode == OverlayMode.Auto)
            ShowBalloon("FrameTrack is running", "The overlay appears when a game is in front. Ctrl+Alt+F10 toggles it.");
    }

    private void OnData(IReadOnlyDictionary<string, SensorInfo> data)
    {
        _overlay?.UpdateValues(data);
        DataUpdated?.Invoke(data);
        if (_recorder != null) WriteRecordRow(data);
    }

    // ---------- recording (CSV) ----------

    public void ToggleRecording()
    {
        if (_recorder != null)
        {
            _recorder.Dispose();
            _recorder = null;
            RefreshTrayMenu();
            ShowBalloon("Recording stopped", $"{RecordedRows} rows saved to {Path.GetFileName(RecordingFile)}");
            return;
        }
        try
        {
            Directory.CreateDirectory(RecordingsFolder);
            RecordingFile = Path.Combine(RecordingsFolder, $"FrameTrack {DateTime.Now:yyyy-MM-dd HH-mm-ss}.csv");
            _recorder = new System.IO.StreamWriter(RecordingFile) { AutoFlush = true };
            _recordColumns = _s.Groups.Where(g => g.Enabled)
                .SelectMany(g => g.Values.Where(v => v.Enabled).Select(v => ($"{g.Label} {v.Name}".Trim(), v))).ToList();
            _recorder.WriteLine("Time," + string.Join(",", _recordColumns.Select(c => Csv(c.header))));
            RecordedRows = 0;
            RefreshTrayMenu();
            ShowBalloon("Recording started", "Saving stats to " + Path.GetFileName(RecordingFile));
        }
        catch (Exception ex)
        {
            Log.Write("Recording failed: " + ex.Message);
            _recorder = null;
        }
    }

    private void WriteRecordRow(IReadOnlyDictionary<string, SensorInfo> data)
    {
        var cells = _recordColumns.Select(c =>
            data.TryGetValue(c.value.SensorId, out var s) && !float.IsNaN(s.Value)
                ? (s.Value / (c.value.Divisor == 0 ? 1 : c.value.Divisor)).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                : "");
        _recorder!.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture) + "," + string.Join(",", cells));
        RecordedRows++;
    }

    private static string Csv(string s) => s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    // ---------- visibility logic ----------

    private void Tick()
    {
        // While picking an area for a screenshot, keep everything as it was and just step out of the way.
        var capturing = GameDetector.IsCapturing();
        if (capturing)
        {
            if (_gameActive) _lastGameSeen = DateTime.UtcNow;
            if (!_capturing) { _capturing = true; UpdateVisibility(); }
            return;
        }
        _capturing = false;

        var (isGame, exe, pid) = GameDetector.Check(_s, _ownPid);
        if (exe != null && !string.Equals(exe, "FrameTrack.exe", StringComparison.OrdinalIgnoreCase)
            && !(_recentApps.Count > 0 && string.Equals(_recentApps[0], exe, StringComparison.OrdinalIgnoreCase)))
        {
            _recentApps.RemoveAll(x => string.Equals(x, exe, StringComparison.OrdinalIgnoreCase));
            _recentApps.Insert(0, exe);
            if (_recentApps.Count > 6) _recentApps.RemoveAt(6);
        }
        if (exe != null && !string.Equals(exe, "FrameTrack.exe", StringComparison.OrdinalIgnoreCase)) LastForegroundExe = exe;

        if (isGame)
        {
            if (!_gameActive || !string.Equals(exe, _gameExe, StringComparison.OrdinalIgnoreCase))
            {
                _gameExe = exe;
                Log.Write("Game in front: " + exe);
                if (!string.Equals(LastGameExe, exe, StringComparison.OrdinalIgnoreCase)) { LastGameExe = exe; RefreshTrayMenu(); }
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
        if (_overlay == null || _closing) return; // closing settings during an update would otherwise try to show a closed window
        var visible = (_previewOnly && SnapshotDir == null) || _overlay.EditMode || _preview
            || (!(_capturing && _s.HideFromScreenshots) && (_userForced || (!_userHidden && BaseVisible)));
        if (visible && !_overlay.IsVisible) { _overlay.Show(); _overlay.Reposition(); }
        else if (!visible && _overlay.IsVisible) _overlay.Hide();
    }

    /// <summary>--snapshot only: example apps, since nothing is detected in that mode.</summary>
    internal void SeedForSnapshot()
    {
        _recentApps.AddRange(new[] { "SomeApp.exe", "chrome.exe", "Game-Win64-Shipping.exe" });
        LastGameExe = "SomeApp.exe";
    }

    /// <summary>Always (or never) treat an app as a game.</summary>
    public void SetIsGame(string exe, bool isGame)
    {
        bool Same(string x) => string.Equals(x.Trim(), exe, StringComparison.OrdinalIgnoreCase);
        _s.GameProcesses.RemoveAll(Same);
        _s.IgnoredProcesses.RemoveAll(Same);
        (isGame ? _s.GameProcesses : _s.IgnoredProcesses).Add(exe);
        if (!isGame)
        {
            if (string.Equals(_gameExe, exe, StringComparison.OrdinalIgnoreCase)) { _gameActive = false; _gameExe = null; }
            if (string.Equals(LastGameExe, exe, StringComparison.OrdinalIgnoreCase)) LastGameExe = null;
        }
        _s.Save();
        RefreshTrayMenu();
        UpdateVisibility();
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

    /// <summary>Custom placement: keep the overlay where it is and unlock it for dragging.</summary>
    public void UseCustomPosition()
    {
        _overlay?.MakeCustomHere();
        _s.Save();
        if (!IsEditing) SetEditMode(true);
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
        if (_presentMon != null) _presentMon.ForcedApp = _s.FpsApp;
        if (save && !_previewOnly)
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
        _hotkeys.Register(_s.HotkeyRecord, ToggleRecording);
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
        _tray.BalloonTipClicked += (_, _) => { var a = _balloonAction; _balloonAction = null; a?.Invoke(); };
        RefreshTrayMenu();
    }

    private static string ModeText(OverlayMode m) => m switch
    {
        OverlayMode.Auto => "Only in games",
        OverlayMode.Always => "Always",
        _ => "Off",
    };

    private void RefreshTrayMenu()
    {
        if (_tray == null) return;
        var menu = new Forms.ContextMenuStrip();
        if (AvailableUpdate is { } update)
        {
            menu.Items.Add(new Forms.ToolStripMenuItem($"Update to {update.Version.ToString(3)} (download and install)", null, (_, _) => InstallUpdate())
                { Font = new Font(Forms.Control.DefaultFont, System.Drawing.FontStyle.Bold), Enabled = !UpdateBusy });
            menu.Items.Add(new Forms.ToolStripMenuItem($"What's new in {update.Version.ToString(3)} (GitHub)", null, (_, _) => OpenUrl(update.PageUrl)));
            menu.Items.Add(new Forms.ToolStripSeparator());
        }
        if (LastGameExe is { } lastGame)
        {
            menu.Items.Add(new Forms.ToolStripMenuItem($"Don't show over {lastGame}", null, (_, _) =>
            {
                SetIsGame(lastGame, false);
                _settingsWindow?.SyncFromSettings();
            }));
            menu.Items.Add(new Forms.ToolStripSeparator());
        }
        menu.Items.Add(new Forms.ToolStripMenuItem("Show overlay") { Enabled = false });
        foreach (var mode in new[] { OverlayMode.Auto, OverlayMode.Always, OverlayMode.Off })
        {
            var m = mode;
            menu.Items.Add(new Forms.ToolStripMenuItem(ModeText(m), null, (_, _) => SetMode(m)) { Checked = _s.Mode == m });
        }
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem(_overlay?.EditMode == true ? "Lock position" : "Move / resize overlay", null,
            (_, _) => SetEditMode(!(_overlay?.EditMode ?? false))));
        menu.Items.Add(new Forms.ToolStripMenuItem(IsRecording ? "Stop recording" : "Start recording", null, (_, _) => ToggleRecording()));
        menu.Items.Add(new Forms.ToolStripMenuItem("Settings\u2026", null, (_, _) => OpenSettings()) { Font = new Font(Forms.Control.DefaultFont, System.Drawing.FontStyle.Bold) });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Exit", null, (_, _) => { _closing = true; _app.Shutdown(); }));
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

    private Action? _balloonAction;

    private void ShowBalloon(string title, string text, Action? onClick = null, int ms = 2500)
    {
        _balloonAction = onClick;
        try { _tray?.ShowBalloonTip(ms, title, text, Forms.ToolTipIcon.None); } catch { }
    }

    // ---------- updates ----------

    // Looks at the clock every minute instead of using one long timer, which would stand still while the PC sleeps.
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private DateTime _nextUpdateCheck = DateTime.MinValue, _lastUpdateCheck = DateTime.MinValue, _noticeAfter = DateTime.MinValue;
    private UpdateNotice? _notice;

    public UpdateInfo? AvailableUpdate { get; private set; }
    public string UpdateStatus { get; private set; } = "";
    public bool UpdateBusy { get; private set; }
    /// <summary>Raised when an update is found, checked, or downloading progresses.</summary>
    public event Action? UpdateStateChanged;

    private void StartUpdateChecks()
    {
        if (!_previewOnly)
        {
            var result = UpdateService.TakePendingResult();
            if (result is { } r)
            {
                Log.Write(r.ok ? $"Updated to {r.version}" : $"Update to {r.version} didn't install");
                if (r.ok) ShowBalloon("FrameTrack was updated", $"You now have {r.version}.");
                else ShowBalloon("The update didn't install", $"You still have {UpdateService.CurrentVersion.ToString(3)}. Click to download {r.version} yourself.",
                    () => OpenUrl(UpdateService.ReleasesPage), 8000);
            }
            Task.Run(UpdateService.CleanUpDownloads);
        }
        var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_previewOnly ? 1 : 4) };
        first.Tick += (_, _) => { first.Stop(); CheckIfDue(); };
        first.Start();
        _updateTimer.Tick += (_, _) => { CheckIfDue(); ShowNoticeIfDue(); };
        _updateTimer.Start();
    }

    private void CheckIfDue()
    {
        if (_s.CheckForUpdates && DateTime.UtcNow >= _nextUpdateCheck) _ = CheckForUpdatesAsync(manual: false);
    }

    /// <summary>The card in the corner. Waits while a game is in front, and stays away for a day after "Later".</summary>
    private void ShowNoticeIfDue()
    {
        if (AvailableUpdate == null || _previewOnly || !_s.CheckForUpdates || _notice != null || _gameActive || _capturing
            || UpdateBusy || _settingsWindow?.IsActive == true || DateTime.UtcNow < _noticeAfter) return;
        _notice = new UpdateNotice(this, () => _noticeAfter = DateTime.UtcNow.AddDays(1));
        _notice.Closed += (_, _) => _notice = null;
        _notice.Show();
        Log.Write($"Update notice shown: {AvailableUpdate.Version.ToString(3)}");
    }

    public async Task CheckForUpdatesAsync(bool manual)
    {
        if (UpdateBusy) return;
        UpdateBusy = true;
        UpdateStatus = "Checking for updates\u2026";
        UpdateStateChanged?.Invoke();
        try
        {
            AvailableUpdate = await UpdateService.CheckAsync();
            _lastUpdateCheck = DateTime.UtcNow;
            _nextUpdateCheck = DateTime.UtcNow.AddHours(1);
            UpdateStatus = AvailableUpdate == null
                ? $"You're up to date ({UpdateService.CurrentVersion.ToString(3)})."
                : $"FrameTrack {AvailableUpdate.Version.ToString(3)} is available.";
        }
        catch (Exception ex)
        {
            UpdateStatus = "Couldn't check for updates: " + ex.Message;
            Log.Write(UpdateStatus);
            _nextUpdateCheck = DateTime.UtcNow.AddMinutes(5); // probably offline: try again soon
        }
        finally
        {
            UpdateBusy = false;
            RefreshTrayMenu();
            UpdateStateChanged?.Invoke();
            if (!manual) ShowNoticeIfDue();
        }
    }

    /// <summary>Download the new installer and run it; it closes FrameTrack, installs, and starts the new version.</summary>
    public async void InstallUpdate()
    {
        if (AvailableUpdate is not { } update || UpdateBusy) return;
        UpdateBusy = true;
        try
        {
            var lastPercent = -1;
            var progress = new Progress<double>(p =>
            {
                var percent = (int)(p * 100);
                if (percent == lastPercent) return;
                lastPercent = percent;
                UpdateStatus = $"Downloading FrameTrack {update.Version.ToString(3)}\u2026 {percent}%";
                UpdateStateChanged?.Invoke();
            });
            UpdateStatus = $"Downloading FrameTrack {update.Version.ToString(3)}\u2026";
            UpdateStateChanged?.Invoke();
            var path = await UpdateService.DownloadAsync(update, progress);
            Log.Write("Update downloaded: " + path);
            if (_previewOnly)
            {
                UpdateStatus = "Downloaded and verified (preview: not installing).";
                return;
            }
            UpdateStatus = "Installing\u2026 FrameTrack will restart.";
            UpdateStateChanged?.Invoke();
            // Stay open until the installer asks us to close. If it ends without doing that, it failed and we carry on.
            var code = await UpdateService.RunInstallerAsync(path, update);
            UpdateService.ClearPending();
            throw new IOException($"the installer stopped before it could update (code {code}). Your current version is unchanged.");
        }
        catch (Exception ex)
        {
            UpdateStatus = "Update failed: " + ex.Message;
            Log.Write(UpdateStatus);
            ShowBalloon("The update didn't install", ex.Message + " Click to download it yourself.", () => OpenUrl(update.PageUrl), 8000);
        }
        finally
        {
            UpdateBusy = false;
            UpdateStateChanged?.Invoke();
        }
    }

#if UPDATE_TEST
    /// <summary>Test builds only (never released): check and install straight away, with no clicks.</summary>
    public async void TestUpdateNow()
    {
        await CheckForUpdatesAsync(manual: true);
        Log.Write("Update check: " + UpdateStatus);
        InstallUpdate();
    }
#endif

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    public void OpenSettings(string? tab = null)
    {
        // Opening the window is a good moment to look again; it shows a banner when there is something new.
        if (!_previewOnly && _s.CheckForUpdates && DateTime.UtcNow - _lastUpdateCheck > TimeSpan.FromMinutes(5)) _ = CheckForUpdatesAsync(manual: false);
        if (_settingsWindow != null) { if (tab != null) _settingsWindow.SelectTab(tab); _settingsWindow.Activate(); return; }
        if (tab != null) SettingsWindow.StartTab = tab;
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
            // Usage colours: green when low, yellow, then red at the top. Same drawing as FrameTrack.ico.
            using var bar2 = new System.Drawing.Drawing2D.LinearGradientBrush(new PointF(0, 26), new PointF(0, 12), System.Drawing.Color.Black, System.Drawing.Color.Black)
            {
                InterpolationColors = new ColorBlend
                {
                    Colors = [System.Drawing.Color.FromArgb(23, 178, 106), System.Drawing.Color.FromArgb(23, 178, 106), System.Drawing.Color.FromArgb(245, 184, 65), System.Drawing.Color.FromArgb(255, 90, 95)],
                    Positions = [0f, 0.15f, 0.6f, 1f],
                },
            };
            g.FillRectangle(bar2, 7, 17, 4, 8);
            g.FillRectangle(bar, 14, 9, 4, 16);
            g.FillRectangle(bar2, 21, 13, 4, 12);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    public void Dispose()
    {
        _detectTimer.Stop();
        _recorder?.Dispose();
        _hotkeys?.Dispose();
        _sensors?.Dispose();
        _presentMon?.Dispose();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
    }
}
