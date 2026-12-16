using System;
using System.Linq;

namespace SlimMeter;

/// <summary>
/// Decides whether a game is in front. A foreground window counts as a game when its exe is in the
/// user's game list, or when it covers its whole monitor (fullscreen or borderless) and its exe isn't ignored.
/// </summary>
public static class GameDetector
{
    private static readonly string[] ShellClasses = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };

    public static (bool isGame, string? exe) Check(AppSettings s, int ownPid)
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero || !Native.IsWindowVisible(hwnd)) return (false, null);

        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid == ownPid) return (false, null);

        var exe = Native.ProcessExeName(pid);
        if (exe == null) return (false, null);

        bool Matches(string entry) => string.Equals(entry.Trim(), exe, StringComparison.OrdinalIgnoreCase);
        if (s.GameProcesses.Any(Matches)) return (true, exe);
        if (s.IgnoredProcesses.Any(Matches)) return (false, exe);
        if (ShellClasses.Contains(Native.ClassName(hwnd))) return (false, exe);

        return (CoversMonitor(hwnd), exe);
    }

    private static bool CoversMonitor(IntPtr hwnd)
    {
        if (!Native.GetWindowRect(hwnd, out var r)) return false;
        var mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(mon, ref info)) return false;
        var m = info.rcMonitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }
}
