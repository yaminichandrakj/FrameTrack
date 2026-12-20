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
        using var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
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
            url = a.GetProperty("browser_download_url").GetString();
            size = a.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
            if (a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String && d.GetString() is { } digest && digest.StartsWith("sha256:"))
                sha = digest["sha256:".Length..];
        }
        var page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesPage : ReleasesPage;
        var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        return new UpdateInfo(latest, tag, page, url, size, sha, notes);
    }

    /// <summary>Downloads the installer to a temp folder and checks its size and SHA-256 against GitHub's.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct = default)
    {
        if (info.SetupUrl == null) throw new InvalidOperationException("This release has no installer to download.");
        var dir = Path.Combine(Path.GetTempPath(), "FrameTrack-update");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"FrameTrack-Setup-{info.Version}.exe");

        using (var resp = await Http.GetAsync(info.SetupUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? info.SetupSize;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(path);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                if (total > 0) progress?.Report((double)done / total);
            }
        }

        var actual = new FileInfo(path).Length;
        if (info.SetupSize > 0 && actual != info.SetupSize)
            throw new IOException($"The download is incomplete ({actual} of {info.SetupSize} bytes).");
        if (info.Sha256 != null)
        {
            await using var f = File.OpenRead(path);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(f, ct));
            if (!hash.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(path);
                throw new IOException("The download doesn't match the release's checksum, so it wasn't run.");
            }
        }
        return path;
    }

    /// <summary>Runs the installer: it shows its progress, closes FrameTrack, installs and starts the new version.</summary>
    public static void RunInstaller(string path) =>
        Process.Start(new ProcessStartInfo(path, "/SILENT /SUPPRESSMSGBOXES /NORESTART /RESTARTAPP") { UseShellExecute = true });
}
