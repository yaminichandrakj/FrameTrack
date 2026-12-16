using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SlimMeter;

public record SensorInfo(string Id, string Name, string HardwareId, string HardwareName, int Type, float Value);

/// <summary>
/// Talks to CleanMeter's HardwareMonitor.exe over its named pipe (\\.\pipe\HardwareMonitor_31337).
/// Server to client: [int16 command][int32 length][payload]. Client to server: [int16 command][payload].
/// </summary>
public sealed class HardwareMonitorClient : IDisposable
{
    private const string PipeName = "HardwareMonitor_31337";
    private const short CmdData = 0, CmdSelectPresentMonApp = 2, CmdSelectPollingRate = 4;

    private readonly CancellationTokenSource _cts = new();
    private readonly object _writeLock = new();
    private NamedPipeClientStream? _pipe;
    private short _pollingRate;
    private string _selectedApp = "Auto";
    private bool _launchAttempted;

    /// <summary>Raised on a background thread with the latest snapshot of every sensor.</summary>
    public event Action<IReadOnlyDictionary<string, SensorInfo>>? DataReceived;
    public event Action<string>? StatusChanged;

    public string Status { get; private set; } = "Starting";
    public bool IsConnected => Status.StartsWith("Connected");
    /// <summary>True when connected without write access (SlimMeter not running as admin).</summary>
    public bool ReadOnly { get; private set; }
    public IReadOnlyDictionary<string, SensorInfo> Latest { get; private set; } = new Dictionary<string, SensorInfo>();

    public HardwareMonitorClient(int pollingRateMs) => _pollingRate = (short)Math.Clamp(pollingRateMs, 33, 5000);

    public void Start(string helperPathSetting) => Task.Run(() => RunAsync(helperPathSetting));

    public void SetPollingRate(int ms)
    {
        _pollingRate = (short)Math.Clamp(ms, 33, 5000);
        Send(CmdSelectPollingRate, BitConverter.GetBytes(_pollingRate));
    }

    /// <summary>Tell PresentMon which exe to measure, or "Auto" for whatever is presenting.</summary>
    public void SelectApp(string exeName)
    {
        if (string.Equals(exeName, _selectedApp, StringComparison.OrdinalIgnoreCase)) return;
        _selectedApp = exeName;
        SendSelectedApp();
    }

    private void SendSelectedApp()
    {
        var name = Encoding.UTF8.GetBytes(_selectedApp);
        var payload = new byte[2 + name.Length];
        BitConverter.GetBytes((short)name.Length).CopyTo(payload, 0);
        name.CopyTo(payload, 2);
        Send(CmdSelectPresentMonApp, payload);
    }

    private void SetStatus(string s)
    {
        if (s == Status) return;
        Status = s;
        Log.Write("Monitor: " + s);
        StatusChanged?.Invoke(s);
    }

    private async Task RunAsync(string helperPathSetting)
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (!IsHelperRunning())
                {
                    if (!_launchAttempted)
                    {
                        _launchAttempted = true;
                        LaunchHelper(helperPathSetting);
                    }
                    else SetStatus("Sensor helper not running");
                }

                NamedPipeClientStream pipe;
                try
                {
                    pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                    await pipe.ConnectAsync(3000, token);
                    ReadOnly = false;
                }
                catch (UnauthorizedAccessException)
                {
                    // The helper runs as admin, so a non-admin client may only read. Readings still flow;
                    // only the polling-rate and PresentMon app selection commands are unavailable.
                    pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.In, PipeOptions.Asynchronous);
                    await pipe.ConnectAsync(3000, token);
                    ReadOnly = true;
                }
                _pipe = pipe;
                SetStatus(ReadOnly ? "Connected (read-only)" : "Connected");
                Send(CmdSelectPollingRate, BitConverter.GetBytes(_pollingRate));
                SendSelectedApp();
                await ReadLoopAsync(pipe, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (TimeoutException) { SetStatus("Waiting for sensor helper"); }
            catch (Exception ex) { SetStatus("Disconnected: " + ex.Message); }
            finally
            {
                try { _pipe?.Dispose(); } catch { }
                _pipe = null;
            }

            try { await Task.Delay(2000, token); } catch { break; }
        }
    }

    private async Task ReadLoopAsync(Stream pipe, CancellationToken token)
    {
        var header = new byte[6];
        while (!token.IsCancellationRequested)
        {
            await ReadExactlyAsync(pipe, header, 6, token);
            var cmd = BitConverter.ToInt16(header, 0);
            var length = BitConverter.ToInt32(header, 2);
            if (length < 0 || length > 64 * 1024 * 1024) throw new InvalidDataException("Bad packet length " + length);
            var payload = new byte[length];
            await ReadExactlyAsync(pipe, payload, length, token);
            if (cmd == CmdData)
            {
                var parsed = ParseData(payload);
                if (parsed != null)
                {
                    Latest = parsed;
                    DataReceived?.Invoke(parsed);
                }
            }
        }
    }

    private static async Task ReadExactlyAsync(Stream s, byte[] buffer, int count, CancellationToken token)
    {
        var read = 0;
        while (read < count)
        {
            var n = await s.ReadAsync(buffer.AsMemory(read, count - read), token);
            if (n == 0) throw new EndOfStreamException("Pipe closed");
            read += n;
        }
    }

    private static Dictionary<string, SensorInfo>? ParseData(byte[] p)
    {
        try
        {
            var r = new BinaryReader(new MemoryStream(p), Encoding.UTF8);
            var hwCount = r.ReadInt32();
            var sensorCount = r.ReadInt32();
            if (hwCount < 0 || sensorCount < 0 || hwCount > 10000 || sensorCount > 100000) return null;

            var hwNames = new Dictionary<string, string>();
            for (var i = 0; i < hwCount; i++)
            {
                int nameLen = r.ReadInt16(), idLen = r.ReadInt16();
                var name = Encoding.UTF8.GetString(r.ReadBytes(nameLen));
                var id = Encoding.UTF8.GetString(r.ReadBytes(idLen));
                r.ReadInt32(); // hardware type
                hwNames[id] = name;
            }

            var result = new Dictionary<string, SensorInfo>(sensorCount);
            for (var i = 0; i < sensorCount; i++)
            {
                int nameLen = r.ReadInt16(), idLen = r.ReadInt16(), hwIdLen = r.ReadInt16();
                var name = Encoding.UTF8.GetString(r.ReadBytes(nameLen));
                var id = Encoding.UTF8.GetString(r.ReadBytes(idLen));
                var hwId = Encoding.UTF8.GetString(r.ReadBytes(hwIdLen));
                var type = r.ReadInt32();
                var value = r.ReadSingle();
                result[id] = new SensorInfo(id, name, hwId, hwNames.GetValueOrDefault(hwId, hwId), type, value);
            }
            return result;
        }
        catch (EndOfStreamException) { return null; }
    }

    private void Send(short command, byte[] payload)
    {
        var pipe = _pipe;
        if (pipe == null || !pipe.IsConnected || ReadOnly) return;
        var packet = new byte[2 + payload.Length];
        BitConverter.GetBytes(command).CopyTo(packet, 0);
        payload.CopyTo(packet, 2);
        try
        {
            lock (_writeLock)
            {
                pipe.Write(packet, 0, packet.Length);
                pipe.Flush();
            }
        }
        catch (Exception ex) { Log.Write("Send failed: " + ex.Message); }
    }

    // ---- helper process ----

    public static bool IsHelperRunning() => Process.GetProcessesByName("HardwareMonitor").Length > 0;

    public static string? FindHelper(string setting)
    {
        var candidates = new[]
        {
            setting,
            Path.Combine(AppContext.BaseDirectory, "HardwareMonitor", "HardwareMonitor.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cleanmeter", "HardwareMonitor.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Cleanmeter", "HardwareMonitor.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CleanMeter", "HardwareMonitor.exe"),
        };
        return candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c) && File.Exists(c));
    }

    private void LaunchHelper(string setting)
    {
        var path = FindHelper(setting);
        if (path == null)
        {
            SetStatus("HardwareMonitor.exe not found (install CleanMeter or set HelperPath)");
            return;
        }
        try
        {
            SetStatus("Starting sensor helper (needs admin)");
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                WorkingDirectory = Path.GetDirectoryName(path)!,
                UseShellExecute = true,
                Verb = "runas", // sensors and PresentMon need admin rights
                WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        catch (Win32Exception) { SetStatus("Admin prompt declined; sensors unavailable"); }
        catch (Exception ex) { SetStatus("Could not start helper: " + ex.Message); }
    }

    /// <summary>Retry the launch, e.g. after the user declined the admin prompt once.</summary>
    public void RetryLaunch(string setting)
    {
        if (IsHelperRunning()) return;
        _launchAttempted = true;
        LaunchHelper(setting);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _pipe?.Dispose(); } catch { }
    }
}
