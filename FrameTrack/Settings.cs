using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FrameTrack;

public enum OverlayMode { Auto, Always, Off }
public enum Anchor { TopLeft, TopCenter, TopRight, BottomLeft, BottomCenter, BottomRight, Custom }
public enum LayoutDirection { Horizontal, Vertical }
/// <summary>Compact: one thin bar. Pills: each group in its own rounded pill (the CleanMeter look).</summary>
public enum OverlayStyle { Compact, Pills }
public enum IndicatorStyle { None, Ring, Bar }
public enum TemperatureUnit { Celsius, Fahrenheit }
public enum ValueFormat { Number, DataRate }

/// <summary>One value shown inside a group, e.g. the "62°" in "CPU 34% 62°".</summary>
public class MetricValue
{
    public bool Enabled { get; set; } = true;
    /// <summary>Shown in settings only, e.g. "Usage" or "Temperature".</summary>
    public string Name { get; set; } = "";
    /// <summary>A LibreHardwareMonitor sensor id (e.g. /amdcpu/0/load/0), an auto: id, or fps / fps-1low / fps-01low / frametime.</summary>
    public string SensorId { get; set; } = "";
    public string Unit { get; set; } = "";
    public int Decimals { get; set; } = 0;
    /// <summary>The raw value is divided by this before display (e.g. 1024 for MB to GB).</summary>
    public double Divisor { get; set; } = 1;
    public ValueFormat Format { get; set; } = ValueFormat.Number;
    /// <summary>Values at or above this are amber. 0 disables.</summary>
    public double Warn { get; set; } = 0;
    /// <summary>Values at or above this are red. 0 disables.</summary>
    public double Critical { get; set; } = 0;
    /// <summary>The value at which a ring or bar indicator is full. 0 hides the indicator for this value.</summary>
    public double IndicatorMax { get; set; } = 100;
    /// <summary>Reserve room for this many characters so the overlay doesn't jitter.</summary>
    public int MinChars { get; set; } = 2;
}

public class MetricGroup
{
    public bool Enabled { get; set; } = true;
    public string Label { get; set; } = "";
    public List<MetricValue> Values { get; set; } = new();
}

public class AppSettings
{
    /// <summary>0 when loaded from a file written before versioning; new settings are created as 2.</summary>
    public int SettingsVersion { get; set; }

    // Behaviour
    public OverlayMode Mode { get; set; } = OverlayMode.Auto;
    public bool HideWhenGameNotFocused { get; set; } = true;
    public int AutoHideDelayMs { get; set; } = 1500;
    public bool LockPosition { get; set; } = true;
    /// <summary>Leave the overlay out of screenshots and recordings, and hide it while a snipping tool is open.</summary>
    public bool HideFromScreenshots { get; set; } = true;
    public int PollingRateMs { get; set; } = 250;
    public bool StartWithWindows { get; set; } = false;
    /// <summary>Look for new releases on GitHub at startup and twice a day.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>Path to PresentMon.exe; blank uses the copy next to FrameTrack.exe.</summary>
    public string PresentMonPath { get; set; } = "";
    /// <summary>Exe whose FPS is shown. Blank follows the game in front.</summary>
    public string FpsApp { get; set; } = "";

    // Burn-in protection for OLED screens: nudge the overlay a few pixels now and then.
    public bool PixelShift { get; set; } = false;
    public int PixelShiftDistance { get; set; } = 2;
    public int PixelShiftIntervalSec { get; set; } = 120;

    // Hotkeys
    public string HotkeyToggleOverlay { get; set; } = "Ctrl+Alt+F10";
    public string HotkeyCycleMode { get; set; } = "Ctrl+Alt+F11";
    public string HotkeyEditPosition { get; set; } = "Ctrl+Alt+F9";
    public string HotkeyRecord { get; set; } = "Ctrl+Alt+F12";

    // Placement
    public Anchor Anchor { get; set; } = Anchor.TopLeft;
    public int MonitorIndex { get; set; } = 0;
    /// <summary>Gap from the screen edge for the preset positions (0 = flush against the edge).</summary>
    public double MarginX { get; set; } = 0;
    public double MarginY { get; set; } = 0;
    /// <summary>Custom position: which side of the monitor it is attached to (0 left/top, 1 centre, 2 right/bottom)
    /// and the distance from that side, so it stays put when the numbers change width.</summary>
    public int CustomAlignX { get; set; }
    public int CustomAlignY { get; set; }
    public double CustomX { get; set; } = 100;
    public double CustomY { get; set; } = 100;

    // Look
    public OverlayStyle Style { get; set; } = OverlayStyle.Compact;
    public IndicatorStyle Indicator { get; set; } = IndicatorStyle.None;
    public bool ShowFrametimeGraph { get; set; } = false;
    public bool ColorValuesByThreshold { get; set; } = true;
    public TemperatureUnit TemperatureUnit { get; set; } = TemperatureUnit.Celsius;
    public LayoutDirection Direction { get; set; } = LayoutDirection.Horizontal;
    public double Scale { get; set; } = 1.0;
    public double ValueFontSize { get; set; } = 13;
    public double LabelFontSize { get; set; } = 9;
    public double UnitFontSize { get; set; } = 9;
    public string FontFamily { get; set; } = "Segoe UI Variable Display, Segoe UI";
    public int ValueFontWeight { get; set; } = 600;
    public int LabelFontWeight { get; set; } = 700;
    public double PaddingX { get; set; } = 7;
    public double PaddingY { get; set; } = 3;
    public double GroupSpacing { get; set; } = 10;
    public double ValueSpacing { get; set; } = 5;
    public double LabelSpacing { get; set; } = 4;
    public double CornerRadius { get; set; } = 5;
    public double BackgroundOpacity { get; set; } = 0.45;
    public string BackgroundColor { get; set; } = "#0B0D10";
    public string ValueColor { get; set; } = "#F2F4F7";
    public string LabelColor { get; set; } = "#8A93A0";
    public string GoodColor { get; set; } = "#17B26A";
    public string WarnColor { get; set; } = "#F5B841";
    public string CriticalColor { get; set; } = "#FF5A5F";
    public bool ShowLabels { get; set; } = true;
    public bool ShowUnits { get; set; } = true;
    public bool ShowSeparators { get; set; } = true;
    /// <summary>A soft shadow behind the text, which keeps it readable on bright scenes when the background is faint.</summary>
    public bool TextShadow { get; set; } = true;
    public double OverlayOpacity { get; set; } = 1.0;

    // Processes
    /// <summary>Exe names (without path) that always count as games, even when windowed.</summary>
    public List<string> GameProcesses { get; set; } = new();
    /// <summary>Exe names that never count as games, even fullscreen.</summary>
    public List<string> IgnoredProcesses { get; set; } = new()
    {
        "explorer.exe", "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe",
        "Discord.exe", "steamwebhelper.exe", "steam.exe", "WindowsTerminal.exe", "Code.exe", "vlc.exe",
        "mpv.exe", "mpc-hc64.exe", "PotPlayerMini64.exe", "Video.UI.exe", "Microsoft.Media.Player.exe",
        "obs64.exe", "ApplicationFrameHost.exe", "SearchHost.exe", "StartMenuExperienceHost.exe",
        "ShellExperienceHost.exe", "LockApp.exe", "Spotify.exe", "Claude.exe", "Notepad.exe", "Taskmgr.exe",
        "FrameTrack.exe", "dwm.exe"
    };

    public List<MetricGroup> Groups { get; set; } = DefaultGroups();

    public static List<MetricGroup> DefaultGroups() => new()
    {
        new MetricGroup
        {
            Label = "FPS",
            Values =
            {
                new MetricValue { Name = "Frame rate", SensorId = "fps", MinChars = 3, IndicatorMax = 0 },
                new MetricValue { Name = "Frame time", SensorId = "frametime", Unit = "ms", Decimals = 1, MinChars = 4, IndicatorMax = 0, Enabled = false },
                new MetricValue { Name = "1% low", SensorId = "fps-1low", MinChars = 3, IndicatorMax = 0, Enabled = false },
                new MetricValue { Name = "0.1% low", SensorId = "fps-01low", MinChars = 3, IndicatorMax = 0, Enabled = false },
            }
        },
        new MetricGroup
        {
            Label = "CPU",
            Values =
            {
                new MetricValue { Name = "Usage", SensorId = "auto:cpu-load", Unit = "%", Warn = 80, Critical = 95 },
                new MetricValue { Name = "Temperature", SensorId = "auto:cpu-temp", Unit = "°", Warn = 80, Critical = 90 },
                new MetricValue { Name = "Power", SensorId = "auto:cpu-power", Unit = "W", MinChars = 3, IndicatorMax = 0, Enabled = false },
            }
        },
        new MetricGroup
        {
            Label = "GPU",
            Values =
            {
                new MetricValue { Name = "Usage", SensorId = "auto:gpu-load", Unit = "%", Warn = 95, Critical = 101 },
                new MetricValue { Name = "Temperature", SensorId = "auto:gpu-temp", Unit = "°", Warn = 80, Critical = 88 },
                new MetricValue { Name = "Power", SensorId = "auto:gpu-power", Unit = "W", MinChars = 3, IndicatorMax = 0, Enabled = false },
            }
        },
        new MetricGroup
        {
            Label = "VRAM",
            Values = { new MetricValue { Name = "Used", SensorId = "auto:vram-used", Unit = "G", Decimals = 1, Divisor = 1024, MinChars = 3, IndicatorMax = 0 } }
        },
        new MetricGroup
        {
            Label = "RAM",
            Values =
            {
                new MetricValue { Name = "Usage", SensorId = "auto:ram-load", Unit = "%", Warn = 85, Critical = 95 },
                new MetricValue { Name = "Used", SensorId = "auto:ram-used", Unit = "G", Decimals = 1, MinChars = 3, IndicatorMax = 0, Enabled = false },
            }
        },
        new MetricGroup
        {
            Label = "NET",
            Enabled = false,
            Values =
            {
                new MetricValue { Name = "Download", SensorId = "auto:net-down", Format = ValueFormat.DataRate, MinChars = 4, IndicatorMax = 0 },
                new MetricValue { Name = "Upload", SensorId = "auto:net-up", Format = ValueFormat.DataRate, MinChars = 4, IndicatorMax = 0 },
            }
        },
    };

    // ---- persistence ----

    /// <summary>Set by --ui-preview so a preview run never touches the real settings.</summary>
    public static string? FolderOverride { get; set; }
    public static string Folder => FolderOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FrameTrack");
    public static string FilePath => Path.Combine(Folder, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions);
                if (s != null)
                {
                    s.Migrate();
                    return s;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("Failed to load settings: " + ex.Message);
            try { File.Copy(FilePath, FilePath + ".broken", true); } catch { }
        }
        var fresh = new AppSettings { SettingsVersion = 3 };
        fresh.Save();
        return fresh;
    }

    /// <summary>Bring settings saved by an older version up to date without losing the user's choices.</summary>
    private void Migrate()
    {
        if (SettingsVersion >= 3) return;
        if (SettingsVersion < 2) MigrateTo2();
        // v3: presets sit flush against the screen edge unless the user picked another gap.
        if (MarginX == 8 && MarginY == 8) MarginX = MarginY = 0;
        SettingsVersion = 3;
        Save();
    }

    private void MigrateTo2()
    {
        var defaults = DefaultGroups();
        foreach (var g in Groups)
        {
            foreach (var v in g.Values)
            {
                if (!string.IsNullOrEmpty(v.Name)) continue;
                var match = defaults.SelectManyValues().Find(d => string.Equals(d.SensorId, v.SensorId, StringComparison.OrdinalIgnoreCase));
                v.Name = match?.Name ?? "Value";
                v.IndicatorMax = match?.IndicatorMax ?? (v.Unit is "%" or "°" ? 100 : 0);
            }
        }
        // Add the groups and values that are new in this version, switched off, so nothing changes on screen.
        foreach (var d in defaults)
        {
            var existing = Groups.Find(g => string.Equals(g.Label, d.Label, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                d.Enabled = false;
                Groups.Add(d);
                continue;
            }
            foreach (var dv in d.Values)
            {
                if (existing.Values.Exists(v => string.Equals(v.SensorId, dv.SensorId, StringComparison.OrdinalIgnoreCase))) continue;
                dv.Enabled = false;
                existing.Values.Add(dv);
            }
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex) { Log.Write("Failed to save settings: " + ex.Message); }
    }

    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;
}

internal static class SettingsExtensions
{
    public static List<MetricValue> SelectManyValues(this List<MetricGroup> groups)
    {
        var all = new List<MetricValue>();
        foreach (var g in groups) all.AddRange(g.Values);
        return all;
    }
}

public static class Log
{
    private static readonly object Gate = new();
    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppSettings.Folder);
                var path = Path.Combine(AppSettings.Folder, "frametrack.log");
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
