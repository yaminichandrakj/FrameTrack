using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace FrameTrack;

public readonly record struct FrameStats(bool HasData, string App, double Fps, double OnePercentLow, double PointOnePercentLow, double FrametimeMs);

/// <summary>
/// Runs Intel PresentMon (bundled as PresentMon.exe next to FrameTrack.exe) and keeps recent frame times per process.
/// FPS is reported for the target process (the game in front); if that process draws nothing, for the busiest one.
/// </summary>
public sealed class PresentMonService : IDisposable
{
    private const string SessionName = "FrameTrack";
    private static readonly TimeSpan ShortWindow = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongWindow = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly Dictionary<int, ProcessFrames> _frames = new();
    private Process? _process;
    private IntPtr _job;
    private int _appCol = -1, _pidCol = -1, _msCol = -1;
    private bool _stopping;

    public int TargetPid { get; set; }
    /// <summary>When set, FPS is always taken from this exe instead of the game in front.</summary>
    public string ForcedApp { get; set; } = "";
    public Func<string, bool>? IsIgnored { get; set; }
    public string Status { get; private set; } = "Not started";

    private sealed class ProcessFrames
    {
        public string App = "";
        public readonly Queue<(DateTime at, double ms)> Samples = new();
    }

    public static string? FindExe(string setting)
    {
        var candidates = new[]
        {
            setting,
            Path.Combine(AppContext.BaseDirectory, "PresentMon.exe"),
            Path.Combine(AppContext.BaseDirectory, "PresentMon", "PresentMon.exe"),
        };
        return candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c) && File.Exists(c));
    }

    public void Start(string exeSetting)
    {
        var exe = FindExe(exeSetting);
        if (exe == null)
        {
            Status = "PresentMon.exe not found next to FrameTrack.exe; FPS unavailable";
            Log.Write(Status);
            return;
        }
        Task.Run(() => RunLoop(exe));
    }

    private async Task RunLoop(string exe)
    {
        while (!_stopping)
        {
            try
            {
                RunOnce(exe, "--terminate_existing_session").WaitForExit(5000);
                _appCol = _pidCol = _msCol = -1;
                var p = RunOnce(exe, "--output_stdout --no_console_stats --stop_existing_session");
                _process = p;
                AttachToJob(p);
                Status = "Running";
                Log.Write("PresentMon started: " + exe);
                p.OutputDataReceived += (_, e) => { if (e.Data != null) OnLine(e.Data); };
                p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Write("PresentMon: " + e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                await p.WaitForExitAsync();
                if (_stopping) break;
                Status = $"PresentMon exited ({p.ExitCode}); restarting";
                Log.Write(Status);
            }
            catch (Exception ex)
            {
                Status = "PresentMon failed: " + ex.Message;
                Log.Write(Status);
            }
            await Task.Delay(5000);
        }
    }

    private static Process RunOnce(string exe, string args)
    {
        var p = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"--session_name {SessionName} {args}",
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
            EnableRaisingEvents = true,
        };
        p.Start();
        return p;
    }

    private void OnLine(string line)
    {
        var parts = line.Split(',');
        if (_msCol < 0)
        {
            // Header row: find columns by name so different PresentMon versions all work.
            int Col(params string[] names)
            {
                foreach (var n in names)
                {
                    var i = Array.FindIndex(parts, x => x.Trim().Equals(n, StringComparison.OrdinalIgnoreCase));
                    if (i >= 0) return i;
                }
                return -1;
            }
            _appCol = Col("Application", "ProcessName");
            _pidCol = Col("ProcessID");
            _msCol = Col("MsBetweenPresents", "FrameTime", "MsBetweenAppStart");
            if (_msCol >= 0) Log.Write($"PresentMon columns: app={_appCol} pid={_pidCol} frametime={parts[_msCol]}");
            return;
        }

        if (parts.Length <= Math.Max(_msCol, _pidCol)) return;
        if (!int.TryParse(parts[_pidCol], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid)) return;
        if (!double.TryParse(parts[_msCol], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) || ms <= 0 || ms > 5000) return;

        var now = DateTime.UtcNow;
        lock (_gate)
        {
            if (!_frames.TryGetValue(pid, out var pf))
            {
                pf = new ProcessFrames { App = _appCol >= 0 && _appCol < parts.Length ? parts[_appCol] : pid.ToString() };
                _frames[pid] = pf;
            }
            pf.Samples.Enqueue((now, ms));
            while (pf.Samples.Count > 0 && now - pf.Samples.Peek().at > LongWindow) pf.Samples.Dequeue();
        }
    }

    public FrameStats Current()
    {
        var now = DateTime.UtcNow;
        lock (_gate)
        {
            // Drop processes that stopped presenting.
            foreach (var dead in _frames.Where(kv => kv.Value.Samples.Count == 0 || now - kv.Value.Samples.Last().at > LongWindow).Select(kv => kv.Key).ToList())
                _frames.Remove(dead);

            var pick = Pick(now);
            if (pick == null) return default;

            var recent = pick.Samples.Where(s => now - s.at < ShortWindow).Select(s => s.ms).ToList();
            if (recent.Count == 0) return default;
            var avg = recent.Average();

            // 1% low: the frame rate at the 99th-percentile frame time over the long window.
            var all = pick.Samples.Select(s => s.ms).OrderBy(x => x).ToList();
            double Percentile(double p) => all[Math.Clamp((int)Math.Ceiling(all.Count * p) - 1, 0, all.Count - 1)];

            return new FrameStats(true, pick.App, 1000.0 / avg, 1000.0 / Percentile(0.99), 1000.0 / Percentile(0.999), avg);
        }
    }

    /// <summary>The process FPS is reported for. Call inside the lock.</summary>
    private ProcessFrames? Pick(DateTime now)
    {
        if (!string.IsNullOrWhiteSpace(ForcedApp))
            return _frames.Values
                .Where(f => f.Samples.Count > 0 && string.Equals(f.App, ForcedApp.Trim(), StringComparison.OrdinalIgnoreCase) && now - f.Samples.Last().at < ShortWindow)
                .OrderByDescending(f => f.Samples.Count)
                .FirstOrDefault();
        if (TargetPid != 0 && _frames.TryGetValue(TargetPid, out var target) && target.Samples.Count > 0 && now - target.Samples.Last().at < ShortWindow)
            return target;
        return _frames.Values
            .Where(f => f.Samples.Count > 0 && now - f.Samples.Last().at < ShortWindow && !(IsIgnored?.Invoke(f.App) ?? false))
            .OrderByDescending(f => f.Samples.Count(s => now - s.at < ShortWindow))
            .FirstOrDefault();
    }

    /// <summary>The last <paramref name="count"/> individual frame times (ms) of the measured app, oldest first, for the graph.</summary>
    public double[] RecentFrames(int count)
    {
        var now = DateTime.UtcNow;
        lock (_gate)
        {
            var pick = Pick(now);
            if (pick == null) return Array.Empty<double>();
            var skip = Math.Max(0, pick.Samples.Count - count);
            return pick.Samples.Skip(skip).Select(s => s.ms).ToArray();
        }
    }

    /// <summary>Apps that presented frames in the last 10 seconds, for the "monitored app" list.</summary>
    public List<string> CurrentApps()
    {
        lock (_gate)
            return _frames.Values.Select(f => f.App).Where(a => a.Length > 0 && a != "<unknown>")
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---------- job object: PresentMon dies with FrameTrack, even after a crash ----------

    private void AttachToJob(Process p)
    {
        try
        {
            if (_job == IntPtr.Zero)
            {
                _job = CreateJobObject(IntPtr.Zero, null);
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                var size = Marshal.SizeOf(info);
                var ptr = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(info, ptr, false);
                    SetInformationJobObject(_job, 9 /* ExtendedLimitInformation */, ptr, (uint)size);
                }
                finally { Marshal.FreeHGlobal(ptr); }
            }
            AssignProcessToJobObject(_job, p.Handle);
        }
        catch (Exception ex) { Log.Write("Job object setup failed: " + ex.Message); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS { public ulong a, b, c, d, e, f; }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attrs, string? name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int type, IntPtr info, uint size);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    public void Dispose()
    {
        _stopping = true;
        try { if (_process is { HasExited: false }) _process.Kill(true); } catch { }
    }
}
