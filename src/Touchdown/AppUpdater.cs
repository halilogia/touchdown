using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace Touchdown;

/// <summary>Checks GitHub Releases for newer versions and downloads Touchdown-Setup.exe to update in place.</summary>
internal static class AppUpdater
{
    public const string RepoUrl = "https://github.com/halilogia/touchdown";
    public const string ReleasesUrl = RepoUrl + "/releases/latest";
    private const string LatestApiUrl = "https://api.github.com/repos/halilogia/touchdown/releases/latest";

    public sealed record UpdateAvailable(string Version, string? SetupUrl = null, string? ReleaseUrl = null);

    public static Version CurrentVersion { get; } = ReadCurrentVersion();

    private static Version ReadCurrentVersion()
    {
        var assembly = typeof(AppUpdater).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return ParseVersion(info) ?? ParseVersion(assembly.GetName().Version?.ToString()) ?? new Version(0, 0, 0);
    }

    internal static Version? ParseVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Trim().TrimStart('v', 'V');
        int cut = clean.IndexOfAny(['+', '-']);
        if (cut >= 0) clean = clean[..cut];
        if (!Version.TryParse(clean, out var parsed)) return null;
        return new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
    }

    private static readonly string[] TrustedHosts =
    [
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com"
    ];

    internal static bool IsTrustedReleaseUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && TrustedHosts.Any(h => uri.Host.Equals(h, StringComparison.OrdinalIgnoreCase));

    internal static bool IsNewer(Version current, Version latest) => latest > current;

    internal static UpdateAvailable? ParseRelease(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        var latest = ParseVersion(tag);
        if (latest is null || !IsNewer(current, latest)) return null;

        var rawReleaseUrl = root.TryGetProperty("html_url", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() : null;
        var releaseUrl = IsTrustedReleaseUrl(rawReleaseUrl) ? rawReleaseUrl! : ReleasesUrl;
        string? setupUrl = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object) continue;
                var name = asset.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : "";
                var url = asset.TryGetProperty("browser_download_url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : "";
                if (name is not null && name.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase) && IsTrustedReleaseUrl(url))
                {
                    setupUrl = url;
                    break;
                }
            }
        }
        return new UpdateAvailable(latest.ToString(), setupUrl, releaseUrl);
    }

    public static async Task<UpdateAvailable?> CheckAsync(HttpClient http, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestApiUrl);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Touchdown", CurrentVersion.ToString()));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await http.SendAsync(request, timeout.Token);
        if (!response.IsSuccessStatusCode) return null;
        return ParseRelease(await response.Content.ReadAsStringAsync(timeout.Token), CurrentVersion);
    }

    /// <summary>
    /// Downloads Touchdown-Setup.exe and starts a silent in-place upgrade (returning true so the caller exits cleanly),
    /// or opens the release page when no Setup asset is attached (returning false).
    /// </summary>
    public static async Task<bool> InstallAndRestartAsync(HttpClient http, UpdateAvailable update, Action<int>? onProgress, CancellationToken ct)
    {
        if (update.SetupUrl is { Length: > 0 } setupUrl)
        {
            if (!IsTrustedReleaseUrl(setupUrl))
                throw new InvalidOperationException(T("Güvenilmeyen güncelleme adresi engellendi.", "Blocked untrusted update URL."));
            var target = Path.Combine(Path.GetTempPath(), $"Touchdown-Setup-{update.Version}.exe");
            var part = target + ".part";
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, setupUrl);
                request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Touchdown", CurrentVersion.ToString()));
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                long? total = response.Content.Headers.ContentLength;
                long downloaded = 0;
                await using (var remote = await response.Content.ReadAsStreamAsync(ct))
                await using (var local = File.Create(part))
                {
                    var buffer = new byte[64 * 1024];
                    int lastPercent = -1, read;
                    while ((read = await remote.ReadAsync(buffer, ct)) > 0)
                    {
                        await local.WriteAsync(buffer.AsMemory(0, read), ct);
                        downloaded += read;
                        if (total is > 0 && onProgress is not null)
                        {
                            int percent = (int)Math.Clamp(downloaded * 100 / total.Value, 0, 100);
                            if (percent != lastPercent) { lastPercent = percent; onProgress(percent); }
                        }
                    }
                }
                if (total is > 0 && downloaded != total.Value)
                    throw new IOException(T("Güncelleme dosyası eksik indi.", "The update file download was incomplete."));
                File.Move(part, target, true);
            }
            catch
            {
                try { if (File.Exists(part)) File.Delete(part); } catch (IOException) { }
                throw;
            }
            Process.Start(new ProcessStartInfo(target, "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS") { UseShellExecute = true })?.Dispose();
            return true;
        }
        var url = IsTrustedReleaseUrl(update.ReleaseUrl) ? update.ReleaseUrl! : ReleasesUrl;
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        return false;
    }
}
