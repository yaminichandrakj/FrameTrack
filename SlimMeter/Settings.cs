using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SlimMeter;

public enum OverlayMode { Auto, Always, Off }
public enum Anchor { TopLeft, TopCenter, TopRight, BottomLeft, BottomCenter, BottomRight, Custom }
public enum LayoutDirection { Horizontal, Vertical }

/// <summary>One value shown inside a group, e.g. the "62°" in "CPU 34% 62°".</summary>
public class MetricValue
{
    public bool Enabled { get; set; } = true;
    /// <summary>LibreHardwareMonitor sensor identifier, or the special id "fps".</summary>
    public string SensorId { get; set; } = "";
    public string Unit { get; set; } = "";
    public int Decimals { get; set; } = 0;
    /// <summary>The raw value is divided by this before display (e.g. 1024 for MB to GB).</summary>
    public double Divisor { get; set; } = 1;
    /// <summary>Values at or above this turn amber. 0 disables.</summary>
    public double Warn { get; set; } = 0;
    /// <summary>Values at or above this turn red. 0 disables.</summary>
    public double Critical { get; set; } = 0;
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
    // Behaviour
    public OverlayMode Mode { get; set; } = OverlayMode.Auto;
    public bool HideWhenGameNotFocused { get; set; } = true;
    public int AutoHideDelayMs { get; set; } = 1500;
    public bool LockPosition { get; set; } = true;
    public int PollingRateMs { get; set; } = 250;
    public bool StartWithWindows { get; set; } = false;
    public string HelperPath { get; set; } = "";

    // Hotkeys
    public string HotkeyToggleOverlay { get; set; } = "Ctrl+Alt+F10";
    public string HotkeyCycleMode { get; set; } = "Ctrl+Alt+F11";
    public string HotkeyEditPosition { get; set; } = "Ctrl+Alt+F9";

    // Placement
    public Anchor Anchor { get; set; } = Anchor.TopLeft;
    public int MonitorIndex { get; set; } = 0;
    public double MarginX { get; set; } = 8;
    public double MarginY { get; set; } = 8;
    public double CustomX { get; set; } = 100;
    public double CustomY { get; set; } = 100;

    // Look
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
        "SlimMeter.exe", "cleanmeter.exe", "dwm.exe"
    };

    public List<MetricGroup> Groups { get; set; } = DefaultGroups();

    public static List<MetricGroup> DefaultGroups() => new()
    {
        new MetricGroup
        {
            Label = "FPS",
            Values = { new MetricValue { SensorId = "fps", MinChars = 3 } }
        },
        new MetricGroup
        {
            Label = "CPU",
            Values =
            {
                new MetricValue { SensorId = "/amdcpu/0/load/0", Unit = "%", Warn = 80, Critical = 95 },
                new MetricValue { SensorId = "/amdcpu/0/temperature/2", Unit = "°", Warn = 80, Critical = 90 },
            }
        },
        new MetricGroup
        {
            Label = "GPU",
            Values =
            {
                new MetricValue { SensorId = "/gpu-nvidia/0/load/0", Unit = "%", Warn = 95, Critical = 101 },
                new MetricValue { SensorId = "/gpu-nvidia/0/temperature/0", Unit = "°", Warn = 80, Critical = 88 },
            }
        },
        new MetricGroup
        {
            Label = "VRAM",
            Values = { new MetricValue { SensorId = "/gpu-nvidia/0/smalldata/1", Unit = "G", Decimals = 1, Divisor = 1024, MinChars = 3 } }
        },
        new MetricGroup
        {
            Label = "RAM",
            Values = { new MetricValue { SensorId = "/ram/load/0", Unit = "%", Warn = 85, Critical = 95 } }
        },
    };

    // ---- persistence ----

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SlimMeter");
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
                if (s != null) return s;
            }
        }
        catch (Exception ex)
        {
            Log.Write("Failed to load settings: " + ex.Message);
            try { File.Copy(FilePath, FilePath + ".broken", true); } catch { }
        }
        var fresh = new AppSettings();
        fresh.ImportFromCleanMeter();
        fresh.Save();
        return fresh;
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

    /// <summary>On first run, pick up the sensor ids CleanMeter already chose for this PC.</summary>
    private void ImportFromCleanMeter()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "com.cleanmeter.desktop", "settings.json");
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("sensors", out var sensors)) return;

            string? Id(string key) =>
                sensors.TryGetProperty(key, out var e) && e.TryGetProperty("customReadingId", out var id) &&
                id.GetString() is { Length: > 0 } s ? s : null;

            void Set(string label, int index, string key)
            {
                var id = Id(key);
                if (id == null) return;
                var g = Groups.Find(x => x.Label == label);
                if (g != null && index < g.Values.Count) g.Values[index].SensorId = id;
            }

            Set("CPU", 0, "cpuUsage");
            Set("CPU", 1, "cpuTemp");
            Set("GPU", 0, "gpuUsage");
            Set("GPU", 1, "gpuTemp");
            Set("VRAM", 0, "totalVramUsed");
            Set("RAM", 0, "ramUsage");
        }
        catch (Exception ex) { Log.Write("CleanMeter import skipped: " + ex.Message); }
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
                var path = Path.Combine(AppSettings.Folder, "slimmeter.log");
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
