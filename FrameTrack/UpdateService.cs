using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FrameTrack;

public sealed record UpdateInfo(Version Version, string Tag, string PageUrl, string? SetupUrl, long SetupSize, string? Sha256, string Notes);

/// <summary>Checks GitHub releases for a newer FrameTrack, and can download and run its installer.</summary>
public static class UpdateService
{
    public const string Repo = "yaminichandrakj/FrameTrack";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("FrameTrack-updater");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

#if UPDATE_TEST
    private static string LatestUrl => Environment.GetEnvironmentVariable("FRAMETRACK_TEST_FEED") ?? $"https://api.github.com/repos/{Repo}/releases/latest";
#else
    private const string LatestUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";
#endif

    /// <summary>Testing only (--pretend-version in the preview build).</summary>
    public static Version? PretendVersion { get; set; }

    public static Version CurrentVersion
    {
        get
        {
            if (PretendVersion != null) return PretendVersion;
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    /// <summary>The latest release if it is newer than this copy, otherwise null. Throws on network errors.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        using var resp = await Http.GetAsync(LatestUrl, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest)) return null;
        latest = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));
        if (latest <= CurrentVersion) return null;

        string? url = null, sha = null;
        long size = 0;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (!name.StartsWith("FrameTrack-Setup", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            if (a.TryGetProperty("state", out var st) && st.GetString() != "uploaded") continue;
            url = a.GetProperty("browser_download_url").GetString();
            size = a.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
            if (a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String && d.GetString() is { } digest && digest.StartsWith("sha256:"))
                sha = digest["sha256:".Length..];
        }
        if (url == null || sha == null)
        {
            // The release exists but its installer is still being uploaded: offer it at the next check instead.
            Log.Write($"Release {tag} has no verified installer yet");
            return null;
        }
        var page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesPage : ReleasesPage;
        var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        return new UpdateInfo(latest, tag, page, url, size, sha, notes);
    }

    private static string DownloadRoot => Path.Combine(Path.GetTempPath(), "FrameTrack-update");
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Downloads the installer into a new temp folder and checks its size and SHA-256 against GitHub's.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct = default)
    {
        if (info.SetupUrl == null || info.Sha256 == null) throw new InvalidOperationException("this release has no installer to download.");
        // A new folder each time, so a file left locked by an earlier attempt can't get in the way.
        var dir = Path.Combine(DownloadRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"FrameTrack-Setup-{info.Version}.exe");

        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            stall.CancelAfter(StallTimeout);
            using var resp = await Http.GetAsync(info.SetupUrl, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? info.SetupSize;
            await using var src = await resp.Content.ReadAsStreamAsync(stall.Token);
            await using var dst = File.Create(path);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await src.ReadAsync(buffer, stall.Token)) > 0)
            {
                stall.CancelAfter(StallTimeout); // the limit is on silence, not on slow connections
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                if (total > 0) progress?.Report((double)done / total);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("the download stopped responding.");
        }

        var actual = new FileInfo(path).Length;
        if (info.SetupSize > 0 && actual != info.SetupSize)
            throw new IOException($"the download is incomplete ({actual} of {info.SetupSize} bytes).");
        await using (var f = File.OpenRead(path)) await VerifyHashAsync(f, info.Sha256, ct);
        return path;
    }

    private static async Task VerifyHashAsync(Stream f, string sha256, CancellationToken ct = default)
    {
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(f, ct));
        if (!hash.Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("the download doesn't match the release's checksum, so it wasn't run.");
    }

    /// <summary>
    /// Runs the installer. When it is ready to replace files it asks FrameTrack to close, then starts the new version,
    /// or the old one again if anything went wrong. This only returns if the installer ended without closing us.
    /// </summary>
    public static async Task<int> RunInstallerAsync(string path, UpdateInfo info)
    {
        // Held open so nothing can swap the file between this last check and the installer starting as admin.
        await using var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        await VerifyHashAsync(hold, info.Sha256!);
        var log = Path.Combine(AppSettings.Folder, "update-install.log");
        File.WriteAllText(PendingFile, info.Version.ToString(3));
        var start = new ProcessStartInfo(path, $"/SILENT /SUPPRESSMSGBOXES /NORESTART /RESTARTAPP /LOG=\"{log}\"")
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.SystemDirectory,
        };
        // Don't hand this version's runtime settings on to the installer and the version it starts.
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(key);
        try
        {
            using var p = Process.Start(start) ?? throw new IOException("the installer couldn't be started.");
            await p.WaitForExitAsync();
            return p.ExitCode;
        }
        catch
        {
            ClearPending();
            throw;
        }
    }

    private static string PendingFile => Path.Combine(AppSettings.Folder, "update-pending.txt");

    public static void ClearPending()
    {
        try { File.Delete(PendingFile); } catch { }
    }

    /// <summary>After an update attempt restarted FrameTrack: which version was being installed, and whether we are now it.</summary>
    public static (string version, bool ok)? TakePendingResult()
    {
        try
        {
            if (!File.Exists(PendingFile)) return null;
            var text = File.ReadAllText(PendingFile).Trim();
            File.Delete(PendingFile);
            return Version.TryParse(text, out var v) ? (text, CurrentVersion >= v) : null;
        }
        catch { return null; }
    }

    /// <summary>Removes installers left over from earlier updates. One still in use is simply left for next time.</summary>
    public static void CleanUpDownloads()
    {
        Thread.Sleep(15000); // let the installer that just started us finish
        try { if (Directory.Exists(DownloadRoot)) Directory.Delete(DownloadRoot, true); } catch { }
    }
}
