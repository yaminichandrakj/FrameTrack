using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibreHardwareMonitor.Hardware;

namespace FrameTrack;

public record SensorInfo(string Id, string Name, string HardwareName, string Type, float Value);

/// <summary>
/// Reads hardware sensors in-process with LibreHardwareMonitor (needs admin, and the PawnIO driver for CPU sensors),
/// merges in FPS from PresentMon, and publishes a snapshot on each poll.
/// </summary>
public sealed class SensorService : IDisposable
{
    public const string Fps = "fps", FpsLow = "fps-1low", FpsPointOneLow = "fps-01low", Frametime = "frametime";

    /// <summary>Ids that pick a sensor by role, so the defaults work on any PC.</summary>
    public static readonly (string id, string description)[] AutoIds =
    {
        ("auto:cpu-load", "Auto: CPU total load"),
        ("auto:cpu-temp", "Auto: CPU temperature"),
        ("auto:cpu-power", "Auto: CPU package power"),
        ("auto:gpu-load", "Auto: GPU load"),
        ("auto:gpu-temp", "Auto: GPU temperature"),
        ("auto:gpu-power", "Auto: GPU power"),
        ("auto:vram-used", "Auto: VRAM used (MB)"),
        ("auto:ram-load", "Auto: RAM load"),
        ("auto:ram-used", "Auto: RAM used (GB)"),
        ("auto:net-down", "Auto: network download (busiest adapter)"),
        ("auto:net-up", "Auto: network upload (busiest adapter)"),
    };

    private readonly Computer _computer = new()
    {
        IsCpuEnabled = true,
        IsGpuEnabled = true,
        IsMemoryEnabled = true,
        IsMotherboardEnabled = true,
        IsNetworkEnabled = true,
        IsStorageEnabled = true,
        IsControllerEnabled = true,
    };

    private readonly PresentMonService _presentMon;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, ISensor?> _autoCache = new();
    private volatile int _pollingMs;
    private volatile HashSet<string> _wanted = new();

    public event Action<IReadOnlyDictionary<string, SensorInfo>>? DataReceived;
    public event Action<string>? StatusChanged;

    public string Status { get; private set; } = "Starting";
    public IReadOnlyDictionary<string, SensorInfo> Latest { get; private set; } = new Dictionary<string, SensorInfo>();
    /// <summary>When true every piece of hardware is refreshed (for the settings sensor list), not only the ones shown.</summary>
    public bool UpdateAll { get; set; }

    public SensorService(PresentMonService presentMon, int pollingMs)
    {
        _presentMon = presentMon;
        _pollingMs = Math.Clamp(pollingMs, 50, 5000);
    }

    public void SetPollingRate(int ms) => _pollingMs = Math.Clamp(ms, 50, 5000);

    /// <summary>The sensor ids the overlay shows, so only that hardware gets refreshed.</summary>
    public void SetWantedIds(IEnumerable<string> ids) => _wanted = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);

    public void Start() => Task.Run(Run);

    private void SetStatus(string s)
    {
        if (s == Status) return;
        Status = s;
        Log.Write("Sensors: " + s);
        StatusChanged?.Invoke(s);
    }

    private async Task Run()
    {
        try
        {
            SetStatus("Opening hardware");
            _computer.Open();
            UpdateHardware(all: true);
            SetStatus($"Running ({AllSensors().Count()} sensors)");
        }
        catch (Exception ex)
        {
            SetStatus("Hardware access failed: " + ex.Message);
            Log.Write(ex.ToString());
        }

        while (!_cts.IsCancellationRequested)
        {
            try
            {
                UpdateHardware(UpdateAll);
                var snapshot = BuildSnapshot();
                Latest = snapshot;
                DataReceived?.Invoke(snapshot);
            }
            catch (Exception ex) { Log.Write("Poll failed: " + ex.Message); }

            try { await Task.Delay(_pollingMs, _cts.Token); } catch { break; }
        }
    }

    private IEnumerable<IHardware> AllHardware() =>
        _computer.Hardware.SelectMany(h => new[] { h }.Concat(h.SubHardware));

    private IEnumerable<ISensor> AllSensors() => AllHardware().SelectMany(h => h.Sensors);

    private void UpdateHardware(bool all)
    {
        var wanted = _wanted;
        foreach (var hw in _computer.Hardware)
        {
            if (!all && !NeedsUpdate(hw, wanted)) continue;
            try
            {
                hw.Update();
                foreach (var sub in hw.SubHardware) sub.Update();
            }
            catch (Exception ex) { Log.Write($"Update failed for {hw.Name}: {ex.Message}"); }
        }
    }

    private bool NeedsUpdate(IHardware hw, HashSet<string> wanted)
    {
        var prefix = hw.Identifier.ToString();
        foreach (var id in wanted)
        {
            if (id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            if (id.StartsWith("auto:net-", StringComparison.OrdinalIgnoreCase) && hw.HardwareType == HardwareType.Network) return true;
            if (id.StartsWith("auto:", StringComparison.OrdinalIgnoreCase))
            {
                var s = ResolveAuto(id);
                if (s == null || s.Hardware.Identifier.ToString().StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    private Dictionary<string, SensorInfo> BuildSnapshot()
    {
        var result = new Dictionary<string, SensorInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var hw in AllHardware())
        {
            foreach (var s in hw.Sensors)
            {
                var id = s.Identifier.ToString();
                result[id] = new SensorInfo(id, s.Name, hw.Name, s.SensorType.ToString(), Sane(s.Value));
            }
        }

        foreach (var (autoId, description) in AutoIds)
        {
            var s = ResolveAuto(autoId);
            if (s != null) result[autoId] = new SensorInfo(autoId, $"{description} → {s.Name}", s.Hardware.Name, s.SensorType.ToString(), Sane(s.Value));
        }

        var frames = _presentMon.Current();
        if (frames.HasData)
        {
            result[Fps] = new SensorInfo(Fps, "Frames per second", "PresentMon · " + frames.App, "Fps", (float)frames.Fps);
            result[FpsLow] = new SensorInfo(FpsLow, "1% low FPS (last 10 s)", "PresentMon · " + frames.App, "Fps", (float)frames.OnePercentLow);
            result[FpsPointOneLow] = new SensorInfo(FpsPointOneLow, "0.1% low FPS (last 10 s)", "PresentMon · " + frames.App, "Fps", (float)frames.PointOnePercentLow);
            result[Frametime] = new SensorInfo(Frametime, "Frame time (ms)", "PresentMon · " + frames.App, "Time", (float)frames.FrametimeMs);
        }
        return result;
    }

    private static float Sane(float? v) => v is { } f && !float.IsNaN(f) && !float.IsInfinity(f) ? f : float.NaN;

    // ---------- auto sensor selection ----------

    private ISensor? ResolveAuto(string autoId)
    {
        // Network: follow whichever adapter is busiest right now, so never cache it.
        if (autoId.StartsWith("auto:net-", StringComparison.OrdinalIgnoreCase)) return FindAuto(autoId.ToLowerInvariant());
        if (_autoCache.TryGetValue(autoId, out var cached) && cached != null) return cached;
        var found = FindAuto(autoId.ToLowerInvariant());
        _autoCache[autoId] = found;
        return found;
    }

    private static readonly HardwareType[] GpuOrder = { HardwareType.GpuNvidia, HardwareType.GpuAmd, HardwareType.GpuIntel };

    private ISensor? FindAuto(string id)
    {
        ISensor? Pick(IEnumerable<IHardware> hardware, SensorType type, params string[] preferredNames)
        {
            var sensors = hardware.SelectMany(h => new[] { h }.Concat(h.SubHardware)).SelectMany(h => h.Sensors)
                .Where(s => s.SensorType == type).ToList();
            foreach (var name in preferredNames)
            {
                var match = sensors.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }
            return preferredNames.Length == 0 ? sensors.FirstOrDefault() : null;
        }

        var cpu = _computer.Hardware.Where(h => h.HardwareType == HardwareType.Cpu).ToList();
        // LibreHardwareMonitor lists "Virtual Memory" (/vram: RAM plus page file) before the real RAM (/ram), with the
        // same sensor names, so the RAM has to be asked for by id.
        var mem = _computer.Hardware.Where(h => h.HardwareType == HardwareType.Memory && h.Identifier.ToString() == "/ram").ToList();
        // Prefer a discrete GPU over integrated graphics.
        var gpu = _computer.Hardware.Where(h => GpuOrder.Contains(h.HardwareType))
            .OrderBy(h => Array.IndexOf(GpuOrder, h.HardwareType)).Take(1).ToList();

        return id switch
        {
            "auto:cpu-load" => Pick(cpu, SensorType.Load, "CPU Total"),
            "auto:cpu-temp" => Pick(cpu, SensorType.Temperature, "Core (Tctl/Tdie)", "CPU Package", "Core (Tctl)", "Package", "Core Average", "Tdie", "Tctl")
                               ?? Pick(cpu, SensorType.Temperature),
            "auto:cpu-power" => Pick(cpu, SensorType.Power, "Package", "CPU Package") ?? Pick(cpu, SensorType.Power),
            "auto:gpu-load" => Pick(gpu, SensorType.Load, "GPU Core", "D3D 3D") ?? Pick(gpu, SensorType.Load),
            "auto:gpu-temp" => Pick(gpu, SensorType.Temperature, "GPU Core", "GPU Hot Spot") ?? Pick(gpu, SensorType.Temperature),
            "auto:gpu-power" => Pick(gpu, SensorType.Power, "GPU Package", "GPU Power", "GPU Core") ?? Pick(gpu, SensorType.Power),
            "auto:vram-used" => Pick(gpu, SensorType.SmallData, "GPU Memory Used", "D3D Dedicated Memory Used"),
            "auto:ram-load" => Pick(mem, SensorType.Load, "Memory"),
            "auto:ram-used" => Pick(mem, SensorType.Data, "Memory Used"),
            "auto:net-down" => BusiestNet("Download Speed"),
            "auto:net-up" => BusiestNet("Upload Speed"),
            _ => null,
        };
    }

    private ISensor? BusiestNet(string name) =>
        _computer.Hardware.Where(h => h.HardwareType == HardwareType.Network)
            .SelectMany(h => h.Sensors)
            .Where(s => s.SensorType == SensorType.Throughput && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => s.Value ?? 0)
            .FirstOrDefault();

    public void Dispose()
    {
        _cts.Cancel();
        try { _computer.Close(); } catch { }
    }
}
