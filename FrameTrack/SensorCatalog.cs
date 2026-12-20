using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FrameTrack;

/// <summary>A sensor as the picker shows it: plain name, what it means, where it belongs, and how to display it.</summary>
public sealed record SensorEntry(
    string Id,
    string Category,
    string Title,
    string Description,
    string ShortName,
    bool Recommended,
    string Unit = "",
    int Decimals = 0,
    double Divisor = 1,
    double IndicatorMax = 0,
    ValueFormat Format = ValueFormat.Number);

/// <summary>Turns sensor ids and LibreHardwareMonitor's technical names into something a person can pick from.</summary>
public static class SensorCatalog
{
    public static readonly string[] CategoryOrder = { "FPS", "CPU", "GPU", "Memory", "Network", "Storage", "Motherboard & fans", "Other" };

    /// <summary>The ready-made stats: each follows the right sensor on any PC.</summary>
    public static readonly SensorEntry[] Recommended =
    {
        new(SensorService.Fps, "FPS", "Frame rate", "Frames per second, averaged over the last second.", "Frame rate", true),
        new(SensorService.FpsLow, "FPS", "1% low", "Frame rate of the slowest 1% of frames in the last 10 seconds. Much lower than FPS means stutter.", "1% low", true),
        new(SensorService.FpsPointOneLow, "FPS", "0.1% low", "Like 1% low but only the very worst frames, so it catches rare hitches.", "0.1% low", true),
        new(SensorService.Frametime, "FPS", "Frame time", "How long each frame takes, in milliseconds (1000 \u00f7 FPS). Lower is smoother.", "Frame time", true, "ms", 1),

        new("auto:cpu-load", "CPU", "CPU usage", "How busy the processor is overall, averaged across all cores.", "Usage", true, "%", 0, 1, 100),
        new("auto:cpu-temp", "CPU", "CPU temperature", "The processor's main temperature, the one most tools show.", "Temperature", true, "\u00b0", 0, 1, 100),
        new("auto:cpu-power", "CPU", "CPU power", "How many watts the processor is using right now.", "Power", true, "W"),

        new("auto:gpu-load", "GPU", "GPU usage", "How busy the graphics card is. Near 100% in a game means the GPU is the limit.", "Usage", true, "%", 0, 1, 100),
        new("auto:gpu-temp", "GPU", "GPU temperature", "The graphics chip's main temperature.", "Temperature", true, "\u00b0", 0, 1, 100),
        new("auto:gpu-power", "GPU", "GPU power", "How many watts the graphics card is using right now.", "Power", true, "W"),
        new("auto:vram-used", "GPU", "Video memory used", "Graphics card memory (VRAM) in use by games and apps, in GB.", "Used", true, "G", 1, 1024),

        new("auto:ram-load", "Memory", "RAM usage", "How much of your system memory is in use, as a percentage.", "Usage", true, "%", 0, 1, 100),
        new("auto:ram-used", "Memory", "RAM used", "System memory in use, in GB.", "Used", true, "G", 1),

        new("auto:net-down", "Network", "Download speed", "How fast data is coming in on your busiest network connection.", "Down", true, "", 0, 1, 0, ValueFormat.DataRate),
        new("auto:net-up", "Network", "Upload speed", "How fast data is going out on your busiest network connection.", "Up", true, "", 0, 1, 0, ValueFormat.DataRate),
    };

    private static readonly Dictionary<string, SensorEntry> ById = Recommended.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);

    /// <summary>What each LibreHardwareMonitor sensor type measures, and its unit.</summary>
    private static readonly Dictionary<string, (string what, string unit, int decimals, ValueFormat format)> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Load"] = ("usage", "%", 0, ValueFormat.Number),
        ["Temperature"] = ("temperature", "\u00b0", 0, ValueFormat.Number),
        ["Clock"] = ("speed", "MHz", 0, ValueFormat.Number),
        ["Power"] = ("power", "W", 0, ValueFormat.Number),
        ["Voltage"] = ("voltage", "V", 2, ValueFormat.Number),
        ["Current"] = ("current", "A", 1, ValueFormat.Number),
        ["Fan"] = ("fan speed", "RPM", 0, ValueFormat.Number),
        ["Control"] = ("fan/pump setting", "%", 0, ValueFormat.Number),
        ["Level"] = ("level", "%", 0, ValueFormat.Number),
        ["Data"] = ("amount", "G", 1, ValueFormat.Number),
        ["SmallData"] = ("amount", "M", 0, ValueFormat.Number),
        ["Throughput"] = ("transfer speed", "", 0, ValueFormat.DataRate),
        ["Frequency"] = ("frequency", "Hz", 0, ValueFormat.Number),
        ["Factor"] = ("ratio", "", 2, ValueFormat.Number),
        ["Energy"] = ("energy", "mWh", 0, ValueFormat.Number),
        ["Noise"] = ("noise", "dBA", 0, ValueFormat.Number),
        ["TimeSpan"] = ("time", "s", 0, ValueFormat.Number),
    };

    /// <summary>Plain explanations for the names that confuse people most. Matched on sensor type and name.</summary>
    private static readonly (string type, string name, string explanation)[] Hints =
    {
        ("Temperature", "Tctl/Tdie", "The CPU's main temperature (AMD). This is the one to watch."),
        ("Temperature", "Tctl", "AMD's control temperature; can read a little high on some chips."),
        ("Temperature", "Tdie", "AMD's actual die temperature."),
        ("Temperature", "Core Max", "The hottest CPU core right now."),
        ("Temperature", "Core Average", "Average temperature of all CPU cores."),
        ("Temperature", "CPU Package", "Temperature of the whole processor (Intel's main reading)."),
        ("Temperature", "Package", "Temperature of the whole chip."),
        ("Temperature", "CCD", "Temperature of one group of CPU cores (AMD chiplet)."),
        ("Temperature", "GPU Hot Spot", "Hottest point on the graphics chip; normally 10\u201320\u00b0 above GPU Core."),
        ("Temperature", "GPU Memory Junction", "Video memory temperature."),
        ("Temperature", "GPU Core", "The graphics chip's main temperature."),
        ("Temperature", "Composite", "The drive's overall temperature."),
        ("Load", "CPU Total", "How busy the processor is overall."),
        ("Load", "CPU Core Max", "Usage of the busiest single core; high when a game leans on one thread."),
        ("Load", "GPU Core", "How busy the graphics chip is."),
        ("Load", "GPU Memory Controller", "How busy the video memory bus is."),
        ("Load", "GPU Video Engine", "Video encoding/decoding (recording, streaming, video playback)."),
        ("Load", "GPU Bus", "How busy the PCIe link to the graphics card is."),
        ("Load", "GPU Memory", "How much of the video memory is in use, as a percentage."),
        ("Load", "D3D 3D", "3D rendering usage, as Windows reports it."),
        ("Load", "D3D Copy", "Data-copy engine usage, as Windows reports it."),
        ("Load", "Virtual Memory", "Use of RAM plus the page file on disk."),
        ("Load", "Memory", "How much RAM is in use, as a percentage."),
        ("Load", "Total Activity", "How busy the drive is."),
        ("Load", "Used Space", "How full the drive is."),
        ("Load", "Network Utilization", "How much of the connection's capacity is in use."),
        ("Power", "GPU Package", "Power used by the whole graphics card."),
        ("Power", "Package", "Power used by the whole chip."),
        ("Power", "Cores", "Power used by the CPU cores only."),
        ("Clock", "Bus Speed", "The base clock the others are multiplied from; rarely useful."),
        ("Clock", "GPU Core", "Graphics chip speed."),
        ("Clock", "GPU Memory", "Video memory speed."),
        ("SmallData", "GPU Memory Used", "Video memory in use."),
        ("SmallData", "GPU Memory Free", "Video memory still free."),
        ("SmallData", "GPU Memory Total", "Total video memory on the card."),
        ("SmallData", "D3D Dedicated Memory Used", "Video memory in use, as Windows reports it."),
        ("SmallData", "D3D Shared Memory Used", "System RAM borrowed by the graphics card."),
        ("Data", "Virtual Memory Used", "RAM plus page file in use."),
        ("Data", "Virtual Memory Available", "RAM plus page file still free."),
        ("Data", "Memory Used", "RAM in use."),
        ("Data", "Memory Available", "RAM still free."),
        ("Data", "Data Downloaded", "Total downloaded since Windows started."),
        ("Data", "Data Uploaded", "Total uploaded since Windows started."),
        ("Data", "Data Read", "Total read from the drive."),
        ("Data", "Data Written", "Total written to the drive."),
        ("Throughput", "Download Speed", "How fast data is coming in on this connection."),
        ("Throughput", "Upload Speed", "How fast data is going out on this connection."),
        ("Throughput", "Read Rate", "How fast the drive is reading."),
        ("Throughput", "Write Rate", "How fast the drive is writing."),
    };

    public static SensorEntry? Recommendation(string id) => ById.TryGetValue(id, out var e) ? e : null;

    public static string CategoryOf(string id)
    {
        if (ById.TryGetValue(id, out var e)) return e.Category;
        var root = id.TrimStart('/').Split('/').FirstOrDefault()?.ToLowerInvariant() ?? "";
        if (root.Contains("cpu")) return "CPU";
        if (root.Contains("gpu")) return "GPU";
        if (root is "ram" or "memory" || root.Contains("dimm")) return "Memory";
        if (root.Contains("nic") || root.Contains("network")) return "Network";
        if (root.Contains("nvme") || root.Contains("hdd") || root.Contains("ssd") || root.Contains("storage")) return "Storage";
        if (root.Contains("lpc") || root.Contains("mainboard") || root.Contains("motherboard") || root.Contains("ec") || root.Contains("fan") || root.Contains("psu")) return "Motherboard & fans";
        return "Other";
    }

    /// <summary>Describes any sensor, including LibreHardwareMonitor's raw ones.</summary>
    public static SensorEntry Describe(string id, SensorInfo? info)
    {
        if (ById.TryGetValue(id, out var known)) return known;
        if (info == null) return new SensorEntry(id, "Other", id, "This sensor isn't available right now.", "Value", false);

        var t = Types.TryGetValue(info.Type, out var tt) ? tt : (what: info.Type.ToLowerInvariant(), unit: "", decimals: 1, format: ValueFormat.Number);
        var hint = Hints.FirstOrDefault(h => string.Equals(h.type, info.Type, StringComparison.OrdinalIgnoreCase)
                                             && info.Name.Contains(h.name, StringComparison.OrdinalIgnoreCase)).explanation;
        var description = hint ?? $"{Capitalise(t.what)} reading from {info.HardwareName}.";
        var divisor = 1.0;
        if (info.Type.Equals("SmallData", StringComparison.OrdinalIgnoreCase) && info.Name.Contains("GPU Memory", StringComparison.OrdinalIgnoreCase))
        {
            // VRAM comes in MB; GB reads better on an overlay.
            divisor = 1024;
            t = t with { unit = "G", decimals = 1 };
        }
        return new SensorEntry(id, CategoryOf(id), info.Name, description, Capitalise(t.what), false, t.unit, t.decimals, divisor,
            info.Type is "Load" or "Temperature" or "Control" or "Level" ? 100 : 0, t.format);
    }

    /// <summary>A short type word for a raw sensor ("Temperature", "Usage"), shown next to its name.</summary>
    public static string TypeWord(SensorInfo info) =>
        Types.TryGetValue(info.Type, out var t) ? Capitalise(t.what) : info.Type;

    /// <summary>A reading with its unit, e.g. "56 \u00b0C", "20 %", "2.2 MB/s".</summary>
    public static string FormatValue(SensorInfo? info)
    {
        if (info == null || float.IsNaN(info.Value)) return "\u2013";
        var v = info.Value;
        string N(double x, int d = 0) => x.ToString("N" + d, CultureInfo.InvariantCulture);
        return info.Type switch
        {
            "Load" or "Control" or "Level" => N(v) + " %",
            "Temperature" => N(v) + " \u00b0C",
            "Clock" => N(v) + " MHz",
            "Power" => N(v, v < 10 ? 1 : 0) + " W",
            "Voltage" => N(v, 3) + " V",
            "Current" => N(v, 1) + " A",
            "Fan" => N(v) + " RPM",
            "Data" => N(v, 1) + " GB",
            "SmallData" => v >= 1024 ? N(v / 1024, 1) + " GB" : N(v) + " MB",
            "Throughput" => v >= 1024 * 1024 ? N(v / 1024 / 1024, 1) + " MB/s" : N(v / 1024, v < 10 * 1024 ? 1 : 0) + " KB/s",
            "Fps" => N(v) + " fps",
            "Time" => N(v, 1) + " ms",
            "Frequency" => N(v) + " Hz",
            _ => N(v, 2),
        };
    }

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
